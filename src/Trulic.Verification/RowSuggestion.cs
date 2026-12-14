using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Verification.Coverage;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Trulic.Compiler.Lowering;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification;

public static class RowSuggestion
{
    public sealed record Suggested(string Target, OutcomeKey Key, string Inputs, string Row, int ModuleIndex);

    public sealed class RowBatch : System.Collections.ObjectModel.ReadOnlyDictionary<(string Target, OutcomeKey Key), Suggested>
    {
        public RowBatch(Dictionary<(string Target, OutcomeKey Key), Suggested> rows, IReadOnlyDictionary<string, string>? operationalLosses = null) : base(rows)
        { OperationalLosses = operationalLosses ?? new Dictionary<string, string>(); }
        public IReadOnlyDictionary<string, string> OperationalLosses { get; }
    }

    public static RowBatch Rows(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyDictionary<string, IReadOnlyList<OutcomeKey>> untaken,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(untaken);
        var rows = new Dictionary<(string, OutcomeKey), Suggested>();
        var losses = new Dictionary<string, string>(StringComparer.Ordinal);
        if (untaken.Count == 0) return new RowBatch(rows);
        var externTaint = ExternTaintAnalyzer.Analyze(modules);
        for (var i = 0; i < modules.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = modules[i].Name;
            var functionPrefix = name + ".";
            var aliasPrefix = "check:" + name + ".";
            if (!untaken.Keys.Any(key => key.StartsWith(functionPrefix, StringComparison.Ordinal)
                || key.StartsWith(aliasPrefix, StringComparison.Ordinal)))
                continue;
            var hir = ProofClaimKeys.Bind(modules, i);
            var analysis = hir.Analysis;
            var functions = RowOwners(hir)
                .Where(owner => owner.Evaluates && untaken.ContainsKey(owner.Target))
                .GroupBy(owner => owner.Target, StringComparer.Ordinal)
                .Where(g => g.Count() == 1)
                .Select(g => g.Single());
            foreach (var fn in functions)
            {
                var target = fn.Target;
                if (fn.Function is { Capabilities.Length: > 0 }) continue;
                var keys = untaken[target];
                IReadOnlyDictionary<OutcomeKey, IReadOnlyDictionary<string, OutcomeReachability.ModelInput>> found;
                try { found = OutcomeReachability.InputsReaching(fn.AsBoundFunction(), hir, externTaint, keys); }
                catch (EncoderResourceException exception)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    losses[target] = exception.Message;
                    continue;
                }
                foreach (var (key, values) in found)
                    if (Spell(fn, analysis, key, values) is var (inputs, row))
                        rows[(target, key)] = new Suggested(target, key, inputs, row, i);
            }
        }
        return new RowBatch(rows, losses);
    }

    private static (string Inputs, string Row)? Spell(
        BoundCheckOwner fn, ModuleAnalysis analysis, OutcomeKey key,
        IReadOnlyDictionary<string, OutcomeReachability.ModelInput> values)
    {
        var literals = new List<string>();
        foreach (var parameter in fn.Inputs)
        {
            if (!values.TryGetValue(parameter.Name, out var input)) return null;
            var baseType = parameter.Type.Type is { } boundType
                ? analysis.BaseTypeName(boundType)
                : analysis.BaseTypeName(parameter.Type.Spelling);
            if (input.Variant is { } variant)
            {
                literals.Add($"{baseType}.{variant}");
                continue;
            }
            var text = input.Text;
            if (text.StartsWith(SmtTypeMapping.OpaqueSortPrefix, StringComparison.Ordinal)
                && !(input.ByEqualityOnly && baseType == "String"))
                return null;
            if (EquivalenceWitness.Read(text, baseType) is not { } value
                || EquivalenceWitness.Literal(value, baseType) is not { } literal)
                return null;
            literals.Add(literal);
        }
        var inputs = string.Join(", ", fn.Inputs.Select((p, i) => $"{p.Name} = {literals[i]}"));
        var assertion = key is { Kind: BranchSiteKind.Check, OutcomeId: 0 }
            && fn.Function is { EffectiveRejects: null }
            && fn.Checks.Any(check => check.Condition.Location == new SourceLocation(key.Line, key.Column)
                && GuardLeaves.Of(check.Condition).Count == 1)
            ? "rejects"
            : "==";
        return (inputs, $"({string.Join(", ", literals)}) {assertion} {TrulicIdentifier.RowBlank}");
    }

    internal static string Sentence(Suggested? suggested) => suggested is null
        ? "The verifier could not name inputs a row can write that reach it, so no row is suggested"
        : $"The inputs ({suggested.Inputs}) reach it: `trulic compile fix` adds the row `{suggested.Row}`, "
            + "and the expected value is yours to state";

    public static bool Inserts(Compiler.Config.TrulicProjectConfig? config)
    {
        if (config is null) return true;
        var probe = new CompilerDiagnostic(DiagnosticCodes.UntakenOutcome, "", DiagnosticSeverity.Error, new SourceLocation(1, 1));
        return Compiler.Config.TrulicProjectConfigLoader.TryApplyOverride(probe, config, out var configured)
            && configured.Severity == DiagnosticSeverity.Error;
    }

    /// <summary>The insertion that adds <paramref name="rows"/> to the first verify block of
    /// <paramref name="function"/>, or a new verify block with them; null when the block's <c>}</c>, or the
    /// body's <c>{</c>, shares its line with code. <paramref name="tree"/> is the parsed source that
    /// <paramref name="function"/> comes from: a caller parses each source version once and plans each of its
    /// functions on the same tree.</summary>
    public static TextChange? Plan(
        SyntaxTree tree, AstNode function, IReadOnlyList<string> rows,
        Compiler.Formatting.FormattingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(rows);
        var node = tree.FindNode(function.Location, kind: SyntaxKind.FunctionDeclaration)
            ?? tree.FindNode(function.Location, kind: SyntaxKind.TypeAliasDeclaration);
        return node is not null && SyntaxView.Of(node) is DeclarationSyntax declaration
            ? Plan(tree, declaration, rows, options)
            : null;
    }

    internal static TextChange? Plan(
        SyntaxTree tree, DeclarationSyntax declaration, IReadOnlyList<string> rows,
        Compiler.Formatting.FormattingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0) return null;
        var unit = (options ?? Compiler.Formatting.FormattingOptions.Default).IndentUnit;
        var nl = tree.Lines.LineBreak;
        if (BlocksOf(declaration) is { Count: > 0 } blocks && blocks[0] is var block)
        {
            var node = block.Node;
            if (node.LastToken() is not { Kind: TokenKind.RBrace } close
                || !SyntaxEdits.StartsLine(close)) return null;
            var indent = block.Assertions.Count > 0 && block.Assertions[^1].Node.FirstToken() is { } lastRow
                ? SyntaxEdits.Indentation(lastRow)
                : SyntaxEdits.Indentation(node.ChildToken(TokenKind.Verify)!) + unit;
            return TextChange.Insert(SyntaxEdits.LineStart(close), string.Concat(rows.Select(r => $"{indent}{r}{nl}")));
        }
        if (declaration is TypeAliasDeclarationSyntax alias)
        {
            if (alias.Checks.Count == 0
                || alias.Checks[^1].Node.LastToken() is not { } last
                || !SyntaxEdits.EndsLine(last)
                || last.TrailingTrivia.Any(t => t.Kind is SyntaxTriviaKind.BlockComment or SyntaxTriviaKind.SkippedText)
                || (alias.Node.ChildToken(TokenKind.Type) ?? alias.Node.FirstToken()) is not { } aliasToken) return null;
            var indent = SyntaxEdits.Indentation(aliasToken);
            return TextChange.Insert(last.FullSpan.End,
                $"{nl}{indent}{unit}verify \"{alias.Name}\" {{{nl}"
                    + string.Concat(rows.Select(row => $"{indent}{unit}{unit}{row}{nl}"))
                    + $"{indent}{unit}}}");
        }
        if (declaration is not FunctionDeclarationSyntax { Body: { } body } fn
            || !SyntaxEdits.StartsLine(body.Node)
            || (fn.Node.ChildToken(TokenKind.Pure)
                ?? fn.Node.ChildToken(TokenKind.Contextual)
                ?? fn.Node.ChildToken(TokenKind.Extern)
                ?? fn.Node.FirstToken()) is not { } functionToken) return null;
        var outer = SyntaxEdits.Indentation(functionToken);
        return TextChange.Insert(
            SyntaxEdits.LineStart(body.Node),
            $"{outer}{unit}verify \"{fn.Name}\" {{{nl}"
                + string.Concat(rows.Select(r => $"{outer}{unit}{unit}{r}{nl}"))
                + $"{outer}{unit}}}{nl}");
    }

    /// <summary>The insertion for <paramref name="rows"/> in <paramref name="function"/>, planned on
    /// <paramref name="tree"/>, the parsed source of <paramref name="module"/>. When the source cannot take
    /// the rows as written, the plan is on a formatted copy: <c>Source</c> is the text the insertion applies
    /// to.</summary>
    public static (string Source, TextChange Insertion, bool Formatted)? PlanOne(
        SyntaxTree tree, ModuleDecl module, string function, IReadOnlyList<string> rows,
        Compiler.Formatting.FormattingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(module);
        if (Only(tree, function) is not { } fn) return null;
        if (Plan(tree, fn, rows, options) is { } insertion) return (tree.Text, insertion, false);
        // The caller keeps the text outside the verify block: with a block, format only the block.
        if ((BlocksOf(fn) is { Count: > 0 } blocks ? WithFormattedBlock(tree, blocks[0], options)
                : Compiler.Formatting.Formatter.Format(tree, options).Output) is { } formatted
            && TrulicParser.TryParseWithTree(formatted) is ({ }, _, var formattedTree)
            && Only(formattedTree, function) is { } again
            && Plan(formattedTree, again, rows, options) is { } planned)
            return (formatted, planned, true);
        return null;
    }

    /// <summary>The text of <paramref name="tree"/> with the text of <paramref name="block"/>, from its <c>verify</c>
    /// keyword on, formatted; null when the formatter cannot write the block with each of its comments.</summary>
    private static string? WithFormattedBlock(SyntaxTree tree, VerifyBlockSyntax block, Compiler.Formatting.FormattingOptions? options)
    {
        var source = tree.Text;
        var node = block.Node;
        if (Compiler.Formatting.Formatter.FormatVerifyBlock(tree, node, options, tree.Lines.LineBreak) is not { } text)
            return null;
        var start = node.ChildToken(TokenKind.Verify)!.Span.Start;
        return source[..start] + text + source[node.Span.End..];
    }

    private static IEnumerable<BoundCheckOwner> RowOwners(BoundModule hir) =>
        BoundCheckOwner.Of(hir).Where(owner => owner.Declaration is BoundFunctionDecl or BoundTypeAliasDecl);

    private static DeclarationSyntax? Only(SyntaxTree tree, string name)
    {
        if (ModuleSyntax.Of(tree) is not { } module)
            return null;
        var named = module.Declarations.Where(declaration => declaration switch {
            FunctionDeclarationSyntax function => function.Name == name,
            TypeAliasDeclarationSyntax alias => "check:" + alias.Name == name,
            _ => false,
        }).Take(2).ToList();
        return named.Count == 1 ? named[0] : null;
    }

    private static IReadOnlyList<VerifyBlockSyntax> BlocksOf(DeclarationSyntax owner) => owner switch {
        FunctionDeclarationSyntax function => function.VerifyBlocks,
        TypeAliasDeclarationSyntax alias => alias.VerifyBlocks,
        _ => [],
    };

    public static string Apply(string source, TextChange insertion)
    {
        ArgumentNullException.ThrowIfNull(source);
        return TextChange.Apply(source, [insertion]);
    }

    public sealed record RewriteResult(string Output, int Applied);

    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Compiler.Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null,
        string? cacheRoot = null,
        ProjectBoundaries? projects = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var unchanged = sources.Select(source => new RewriteResult(source, 0)).ToList();
        if (!Inserts(config)) return unchanged;
        var parsed = new List<ParsedSource>();
        var trees = new List<SyntaxTree>();
        for (var i = 0; i < sources.Count; i++)
        {
            var path = paths?[i] ?? $"source{i}.trulic";
            var (module, diagnostics, tree) = SourceModule.TryParseWithTree(sources[i], path);
            if (module is null || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                return unchanged;
            parsed.Add(new ParsedSource(path, module, diagnostics));
            trees.Add(tree);
        }
        var run = VerifyRunner.RunParsed(parsed, cacheRoot, config, configDirectory, null, cancellationToken, projects: projects);
        if (run.Diagnostics.Any(d => d.Code != DiagnosticCodes.UntakenOutcome
                && Internal.VerificationPipeline.TheBuildRejects(d, config))
            || run.Results.Any(r => r.State is VerificationState.Failed or VerificationState.Unverified)
            || run.SuggestedRows.Count == 0)
            return unchanged;

        var options = config?.Formatting ?? Compiler.Formatting.FormattingOptions.Default;
        var results = new List<RewriteResult>(unchanged);
        for (var i = 0; i < parsed.Count; i++)
        {
            var byFunction = run.SuggestedRows
                .Where(s => s.ModuleIndex == i)
                .GroupBy(s => CheckOwners.LocalTarget(s.Target), StringComparer.Ordinal)
                .Select(g => (Function: g.Key, Rows: (IReadOnlyList<string>)[.. g
                    .OrderBy(s => s.Key.Line).ThenBy(s => s.Key.Column).ThenBy(s => s.Key.OutcomeId)
                    .Select(s => s.Row)
                    .Distinct(StringComparer.Ordinal)]))
                .ToList();
            if (byFunction.Count == 0) continue;
            var output = sources[i];
            var insertions = Plans(trees[i], byFunction, options);
            if (insertions.Count < byFunction.Count
                && Compiler.Formatting.Formatter.Format(trees[i], options).Output is { } formatted
                && TrulicParser.TryParseWithTree(formatted) is ({ }, _, var formattedTree))
            {
                var again = Plans(formattedTree, byFunction, options);
                if (again.Count > insertions.Count)
                    (output, insertions) = (formatted, again);
            }
            if (insertions.Count == 0) continue;
            results[i] = new RewriteResult(TextChange.Apply(output, insertions), insertions.Count);
        }
        return results;
    }

    private static List<TextChange> Plans(
        SyntaxTree tree,
        IReadOnlyList<(string Function, IReadOnlyList<string> Rows)> byFunction,
        Compiler.Formatting.FormattingOptions options)
    {
        var insertions = new List<TextChange>();
        foreach (var (function, rows) in byFunction)
        {
            if (Only(tree, function) is { } owner && Plan(tree, owner, rows, options) is { } insertion)
                insertions.Add(insertion);
        }
        return insertions;
    }
}
