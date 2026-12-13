using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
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
            var asked = RowOwners(modules[i])
                .Where(f => f.Body is not null && untaken.ContainsKey(CheckOwners.Target(modules[i], f)))
                .Select(f => CheckOwners.Target(modules[i], f))
                .ToHashSet(StringComparer.Ordinal);
            if (asked.Count == 0) continue;
            var hir = ProofClaimKeys.Normalize(modules, i);
            var normalized = hir.Syntax;
            var analysis = hir.Analysis;
            var functions = RowOwners(normalized)
                .Where(f => f.Body is not null && asked.Contains(CheckOwners.Target(normalized, f)))
                .GroupBy(f => CheckOwners.Target(normalized, f), StringComparer.Ordinal)
                .Where(g => g.Count() == 1)
                .Select(g => g.Single());
            foreach (var fn in functions)
            {
                var target = CheckOwners.Target(normalized, fn);
                if (fn.Capabilities.Count > 0) continue;
                var keys = untaken[target];
                IReadOnlyDictionary<OutcomeKey, IReadOnlyDictionary<string, OutcomeReachability.ModelInput>> found;
                try { found = OutcomeReachability.InputsReaching(fn, hir, externTaint, keys); }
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
        FunctionDecl fn, ModuleAnalysis analysis, OutcomeKey key,
        IReadOnlyDictionary<string, OutcomeReachability.ModelInput> values)
    {
        var literals = new List<string>();
        foreach (var parameter in fn.Params)
        {
            if (!values.TryGetValue(parameter.Name, out var input)) return null;
            var baseType = analysis.BaseTypeName(parameter.Type);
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
        var inputs = string.Join(", ", fn.Params.Select((p, i) => $"{p.Name} = {literals[i]}"));
        var assertion = key is { Kind: BranchSiteKind.Check, OutcomeId: 0 }
            && !fn.IsCheckOwnerProjection && ExternContracts.GetEffectiveRejects(fn) is null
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

    public sealed record Insertion(SourceLocation At, string Text);

    public static Insertion? Plan(
        string source, AstNode function, IReadOnlyList<string> rows,
        Compiler.Formatting.FormattingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0) return null;
        var unit = (options ?? Compiler.Formatting.FormattingOptions.Default).IndentUnit;
        var lines = LinesOf(source);
        var nl = NewlineOf(source);
        if (BlocksOf(function) is { Count: > 0 } blocks && blocks[0] is var block)
        {
            if (block.End is not { } end || !StartsItsLine(lines, end.Line, end.Column - 1)) return null;
            var indent = block.Assertions.Count > 0
                ? LeadingWhitespace(lines, block.Assertions[^1].Location.Line)
                : LeadingWhitespace(lines, block.Location.Line) + unit;
            return new Insertion(new SourceLocation(end.Line, 1), string.Concat(rows.Select(r => $"{indent}{r}{nl}")));
        }
        if (function is TypeAliasDecl alias)
        {
            if (alias.Checks.Count == 0 || alias.Checks[^1].End is not { } aliasEnd || aliasEnd.Line > lines.Length) return null;
            var line = lines[aliasEnd.Line - 1];
            var remainder = line[(aliasEnd.Column - 1)..].TrimStart();
            if (remainder.Length > 0 && !remainder.StartsWith("//", StringComparison.Ordinal)) return null;
            var indent = LeadingWhitespace(lines, alias.Location.Line);
            return new Insertion(new SourceLocation(aliasEnd.Line, line.Length + 1),
                $"{nl}{indent}{unit}verify \"{alias.Name}\" {{{nl}"
                    + string.Concat(rows.Select(row => $"{indent}{unit}{unit}{row}{nl}"))
                    + $"{indent}{unit}}}");
        }
        if (function is not FunctionDecl { Body: { } body } fn
            || !StartsItsLine(lines, body.Location.Line, body.Location.Column)) return null;
        var outer = LeadingWhitespace(lines, function.Location.Line);
        return new Insertion(
            new SourceLocation(body.Location.Line, 1),
            $"{outer}{unit}verify \"{fn.Name}\" {{{nl}"
                + string.Concat(rows.Select(r => $"{outer}{unit}{unit}{r}{nl}"))
                + $"{outer}{unit}}}{nl}");
    }

    public static (string Source, Insertion Insertion, bool Formatted)? PlanOne(
        string source, ModuleDecl module, string function, IReadOnlyList<string> rows,
        Compiler.Formatting.FormattingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(module);
        if (Only(module, function) is not { } fn) return null;
        if (Plan(source, fn, rows, options) is { } insertion) return (source, insertion, false);
        // The caller keeps the text outside the verify block: with a block, format only the block.
        if ((BlocksOf(fn) is { Count: > 0 } blocks ? WithFormattedBlock(source, blocks[0], options)
                : Compiler.Formatting.Formatter.Format(source, options).Output) is { } formatted
            && TrulicParser.TryParse(formatted).Module is { } reformatted
            && Only(reformatted, function) is { } again
            && Plan(formatted, again, rows, options) is { } planned)
            return (formatted, planned, true);
        return null;
    }

    /// <summary><paramref name="source"/> with the text of <paramref name="block"/>, from its <c>verify</c>
    /// keyword on, formatted; null when the formatter cannot write the block with each of its comments.</summary>
    private static string? WithFormattedBlock(string source, VerifyBlock block, Compiler.Formatting.FormattingOptions? options)
    {
        var tree = Compiler.Syntax.Tree.SyntaxTree.Parse(source);
        var node = tree.Root.DescendantNodes().FirstOrDefault(n => n.Kind == Compiler.Syntax.Tree.SyntaxKind.VerifyBlock
            && n.ChildToken(TokenKind.Verify)?.Location == block.Location);
        if (node is null || Compiler.Formatting.Formatter.FormatVerifyBlock(tree, node, options, NewlineOf(source)) is not { } text)
            return null;
        var start = node.ChildToken(TokenKind.Verify)!.Span.Start;
        return source[..start] + text + source[node.Span.End..];
    }

    /// <summary>The lines of <paramref name="text"/>, split at each line break the lexer reads
    /// (<c>\r\n</c>, <c>\r</c> or <c>\n</c>).</summary>
    public static string[] LinesOf(string text) => text.Split(LineBreaks, StringSplitOptions.None);

    /// <summary>The first line break of <paramref name="text"/>, or <c>\n</c> when it has none.</summary>
    public static string NewlineOf(string text)
    {
        var at = text.IndexOfAny(['\r', '\n']);
        if (at < 0 || text[at] == '\n') return "\n";
        return at + 1 < text.Length && text[at + 1] == '\n' ? "\r\n" : "\r";
    }

    private static readonly string[] LineBreaks = ["\r\n", "\r", "\n"];

    private static IEnumerable<FunctionDecl> RowOwners(ModuleDecl module) =>
        CheckOwners.Functions(module).Where(function => module.Declarations.Any(declaration =>
            declaration.Location == function.Location && declaration is FunctionDecl or TypeAliasDecl));

    private static AstNode? Only(ModuleDecl module, string name)
    {
        var named = module.Declarations.Where(declaration => declaration switch {
            FunctionDecl function => function.Name == name,
            TypeAliasDecl alias => "check:" + alias.Name == name,
            _ => false,
        }).Take(2).ToList();
        return named.Count == 1 ? named[0] : null;
    }

    private static IReadOnlyList<VerifyBlock> BlocksOf(AstNode owner) => owner switch {
        FunctionDecl function => function.VerifyBlocks,
        TypeAliasDecl alias => alias.VerifyBlocks,
        _ => [],
    };

    private static bool StartsItsLine(string[] lines, int line, int column) =>
        line >= 1 && line <= lines.Length && column >= 1
        && lines[line - 1].Length >= column
        && lines[line - 1][..(column - 1)].Trim().Length == 0;

    private static string LeadingWhitespace(string[] lines, int line) =>
        line >= 1 && line <= lines.Length
            ? lines[line - 1][..(lines[line - 1].Length - lines[line - 1].TrimStart(' ', '\t').Length)]
            : "";

    public static string Apply(string source, Insertion insertion)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(insertion);
        var offset = OffsetOf(source, insertion.At);
        return source[..offset] + insertion.Text + source[offset..];
    }

    /// <summary>The offset in <paramref name="text"/> of <paramref name="at"/>, with lines split at each line
    /// break the lexer reads (<c>\r\n</c>, <c>\r</c> or <c>\n</c>).</summary>
    public static int OffsetOf(string text, SourceLocation at)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(at);
        var offset = 0;
        for (var line = 1; line < at.Line && offset < text.Length; line++)
        {
            var next = text.IndexOfAny(['\r', '\n'], offset);
            if (next < 0) { offset = text.Length; break; }
            offset = next + (text[next] == '\r' && next + 1 < text.Length && text[next + 1] == '\n' ? 2 : 1);
        }
        return Math.Min(text.Length, offset + at.Column - 1);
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
        for (var i = 0; i < sources.Count; i++)
        {
            var (module, diagnostics) = TrulicParser.TryParse(sources[i]);
            if (module is null || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                return unchanged;
            parsed.Add(new ParsedSource(paths?[i] ?? $"source{i}.trulic", module, diagnostics));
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
            var insertions = Plans(output, parsed[i].Module!, byFunction, options);
            if (insertions.Count < byFunction.Count
                && Compiler.Formatting.Formatter.Format(output, options).Output is { } formatted
                && TrulicParser.TryParse(formatted).Module is { } reformatted)
            {
                var again = Plans(formatted, reformatted, byFunction, options);
                if (again.Count > insertions.Count)
                    (output, insertions) = (formatted, again);
            }
            if (insertions.Count == 0) continue;
            // Bottom up, so an insertion leaves the lines of the ones above it.
            foreach (var insertion in insertions.OrderByDescending(x => x.At.Line))
                output = Apply(output, insertion);
            results[i] = new RewriteResult(output, insertions.Count);
        }
        return results;
    }

    private static List<Insertion> Plans(
        string source, ModuleDecl module,
        IReadOnlyList<(string Function, IReadOnlyList<string> Rows)> byFunction,
        Compiler.Formatting.FormattingOptions options)
    {
        var insertions = new List<Insertion>();
        foreach (var (function, rows) in byFunction)
        {
            if (Only(module, function) is { } owner && Plan(source, owner, rows, options) is { } insertion)
                insertions.Add(insertion);
        }
        return insertions;
    }
}
