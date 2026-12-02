using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Coverage;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification;

/// <summary>
/// The row suggestion for an untaken outcome (#1276 Q2 = A,
/// <see cref="DiagnosticCodes.UntakenOutcome"/>): Z3 finds inputs that reach
/// the outcome, over the path conditions the dead-outcome rule asks
/// (<see cref="OutcomeReachability"/>), and <c>trulic compile fix</c> adds a
/// verify row with those inputs and <see cref="TrulicIdentifier.RowBlank"/>
/// as its expected value, on the function or alias that owns the outcome. The
/// expected value is never read from the code: a row that states what the
/// code does is a snapshot of it, not a claim about what it should do, and
/// mutation could not tell the two apart. The blank keeps the build red
/// (TRULIC2002) until the author states the value.
/// <para>A row is suggested only when every input has a literal form a row
/// can write and the function takes no capability: a whole number, a
/// <c>Decimal</c> or a <c>Boolean</c> as Z3 gives it; a union input as the
/// payload-free variant whose recogniser holds (<c>Light.Green</c>); and a
/// <c>String</c> the question reads only by equality with other String
/// inputs, or not at all, as letters that keep the model's equalities
/// (<see cref="OutcomeReachability.ModelInput"/>). When no such input is
/// found, no row is suggested and TRULIC3005 says so. Unsupported expressions
/// can prevent an outcome from encoding: a
/// <c>String</c> literal, which it refuses (ADR-0028), or a
/// <c>table</c>.</para>
/// <para><see cref="Plan"/> is the one insertion both surfaces apply:
/// <c>trulic compile fix</c> (<see cref="Rewrite"/>) and the editor's quick
/// fix.</para>
/// </summary>
public static class RowSuggestion
{
    /// <summary>The row Z3's inputs make for one untaken outcome.</summary>
    /// <param name="Target"><c>Module.Owner</c>.</param>
    /// <param name="Key">The untaken outcome.</param>
    /// <param name="Inputs">The inputs as the message names them: <c>n = -1</c>.</param>
    /// <param name="Row">The row: <c>(-1) == ___</c>.</param>
    /// <param name="ModuleIndex">Index of the owner's module in the list
    /// <see cref="Rows"/> was given.</param>
    public sealed record Suggested(string Target, OutcomeKey Key, string Inputs, string Row, int ModuleIndex);

    /// <summary>Measured suggestions and operational losses, which supply no negative reachability evidence.</summary>
    public sealed class RowBatch : System.Collections.ObjectModel.ReadOnlyDictionary<(string Target, OutcomeKey Key), Suggested>
    {
        public RowBatch(Dictionary<(string Target, OutcomeKey Key), Suggested> rows, IReadOnlyDictionary<string, string>? operationalLosses = null) : base(rows)
        { OperationalLosses = operationalLosses ?? new Dictionary<string, string>(); }
        public IReadOnlyDictionary<string, string> OperationalLosses { get; }
    }

    /// <summary>
    /// The rows for the outcomes <paramref name="untaken"/> names, by target
    /// (<c>Module.Function</c>) over <paramref name="modules"/>. An outcome
    /// with no row is left out.
    /// </summary>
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
        var calleeEmits = UfcsRewriter.BuildCalleeEmits(modules);
        for (var i = 0; i < modules.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = modules[i].Name;
            var asked = RowOwners(modules[i])
                .Where(f => f.Body is not null && untaken.ContainsKey(CheckOwners.Target(modules[i], f)))
                .Select(f => CheckOwners.Target(modules[i], f))
                .ToHashSet(StringComparer.Ordinal);
            if (asked.Count == 0) continue;
            var normalized = ProofClaimKeys.Normalize(modules, i, calleeEmits);
            var analysis = ModuleAnalysis.Build(normalized, modules);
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
                try { found = OutcomeReachability.InputsReaching(fn, normalized, analysis, externTaint, keys); }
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

    /// <summary>The inputs and the row, or null when an input has no literal.</summary>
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
                // The union as this module names it, and the variant the
                // model's recogniser picks.
                literals.Add($"{baseType}.{variant}");
                continue;
            }
            var text = input.Text;
            // An element of an opaque sort names no value a row could write,
            // except a String the question reads only by equality with other
            // String inputs: a letter per element keeps every equality.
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
                && ExpressionEmitter.GuardLeaves(check.Condition).Count == 1)
            ? "rejects"
            : "==";
        return (inputs, $"({string.Join(", ", literals)}) {assertion} {TrulicIdentifier.RowBlank}");
    }

    /// <summary>The message's second sentence for an untaken outcome:
    /// the suggested row, or that there is none.</summary>
    internal static string Sentence(Suggested? suggested) => suggested is null
        ? "The verifier could not name inputs a row can write that reach it, so no row is suggested"
        : $"The inputs ({suggested.Inputs}) reach it: `trulic compile fix` adds the row `{suggested.Row}`, "
            + "and the expected value is yours to state";

    /// <summary>
    /// Whether a row is inserted under <paramref name="config"/>: only while
    /// <see cref="DiagnosticCodes.UntakenOutcome"/> stays an error, so
    /// <c>compile fix --check</c> passes on what <c>compile</c> passes.
    /// </summary>
    public static bool Inserts(Compiler.Config.TrulicProjectConfig? config)
    {
        if (config is null) return true;
        var probe = new CompilerDiagnostic(DiagnosticCodes.UntakenOutcome, "", DiagnosticSeverity.Error, new SourceLocation(1, 1));
        return Compiler.Config.TrulicProjectConfigLoader.TryApplyOverride(probe, config, out var configured)
            && configured.Severity == DiagnosticSeverity.Error;
    }

    /// <summary>An insertion of <c>Text</c> at <c>At</c>.</summary>
    public sealed record Insertion(SourceLocation At, string Text);

    /// <summary>
    /// The insertion of <paramref name="rows"/> into <paramref name="function"/>,
    /// as parsed from <paramref name="source"/>: after the last row of its
    /// first verify block, or, for an owner with none, in a new block
    /// named for the owner, before a function body or after an alias. Null when there is no row,
    /// or the block's closing brace (the body's opening brace) does not
    /// start its own line. A new block, or a row of an empty one, steps in by
    /// <paramref name="options"/>' indent (trulic.json <c>formatting</c>,
    /// review N10), as the formatter writes it.
    /// </summary>
    public static Insertion? Plan(
        string source, AstNode function, IReadOnlyList<string> rows,
        Compiler.Formatting.FormattingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0) return null;
        var unit = (options ?? Compiler.Formatting.FormattingOptions.Default).IndentUnit;
        var lines = source.Split('\n');
        if (BlocksOf(function) is { Count: > 0 } blocks && blocks[0] is var block)
        {
            if (block.End is not { } end || !StartsItsLine(lines, end.Line, end.Column - 1)) return null;
            var indent = block.Assertions.Count > 0
                ? LeadingWhitespace(lines, block.Assertions[^1].Location.Line)
                : LeadingWhitespace(lines, block.Location.Line) + unit;
            return new Insertion(new SourceLocation(end.Line, 1), string.Concat(rows.Select(r => $"{indent}{r}\n")));
        }
        if (function is TypeAliasDecl alias)
        {
            if (alias.Checks.Count == 0 || alias.Checks[^1].End is not { } aliasEnd || aliasEnd.Line > lines.Length) return null;
            var line = lines[aliasEnd.Line - 1].TrimEnd('\r');
            var remainder = line[(aliasEnd.Column - 1)..].TrimStart();
            if (remainder.Length > 0 && !remainder.StartsWith("//", StringComparison.Ordinal)) return null;
            var indent = LeadingWhitespace(lines, alias.Location.Line);
            return new Insertion(new SourceLocation(aliasEnd.Line, line.Length + 1),
                $"\n{indent}{unit}verify \"{alias.Name}\" {{\n"
                    + string.Concat(rows.Select(row => $"{indent}{unit}{unit}{row}\n"))
                    + $"{indent}{unit}}}");
        }
        if (function is not FunctionDecl { Body: { } body } fn
            || !StartsItsLine(lines, body.Location.Line, body.Location.Column)) return null;
        var outer = LeadingWhitespace(lines, function.Location.Line);
        return new Insertion(
            new SourceLocation(body.Location.Line, 1),
            $"{outer}{unit}verify \"{fn.Name}\" {{\n"
                + string.Concat(rows.Select(r => $"{outer}{unit}{unit}{r}\n"))
                + $"{outer}{unit}}}\n");
    }

    /// <summary>
    /// The editor's insertion plan: <see cref="Plan"/> on the source, or
    /// on canonical text whose trivia is limited to the target verify block.
    /// Null when neither plans or the function name is ambiguous.
    /// <c>Formatted</c> means the insertion applies to the returned planning
    /// document. The caller replaces only the original verify span, or inserts
    /// the new block at its declaration when no block exists.
    /// </summary>
    public static (string Source, Insertion Insertion, bool Formatted)? PlanOne(
        string source, ModuleDecl module, string function, IReadOnlyList<string> rows,
        Compiler.Formatting.FormattingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(module);
        if (Only(module, function) is not { } fn) return null;
        if (Plan(source, fn, rows, options) is { } insertion) return (source, insertion, false);
        var lex = Lexer.Tokenize(source);
        var (parsedModule, diagnostics) = Compiler.Syntax.Parsing.Parser.ParseModule(lex.Tokens);
        if (parsedModule is null || lex.Diagnostics.Count > 0 || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)) return null;
        // A local block replacement must not import trivia from outside its source span.
        var block = BlocksOf(fn) is { Count: > 0 } blocks ? blocks[0] : null;
        lex = lex with { Trivia = block?.End is { } end
            ? lex.Trivia.Where(t => (t.Line > block.Location.Line || t.Line == block.Location.Line && t.Column >= block.Location.Column)
                && (t.Line < end.Line || t.Line == end.Line && t.Column < end.Column)).ToArray()
            : [] };
        if (Compiler.Formatting.Formatter.FormatParsed(source, lex, parsedModule, options).Output is { } formatted
            && TrulicParser.TryParse(formatted).Module is { } reformatted
            && Only(reformatted, function) is { } again
            && Plan(formatted, again, rows, options) is { } planned)
            return (formatted, planned, true);
        return null;
    }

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

    /// <summary>The spaces and tabs a line starts with.</summary>
    private static string LeadingWhitespace(string[] lines, int line) =>
        line >= 1 && line <= lines.Length
            ? lines[line - 1][..(lines[line - 1].Length - lines[line - 1].TrimStart(' ', '\t').Length)]
            : "";

    /// <summary><paramref name="source"/> with <paramref name="insertion"/> applied.</summary>
    public static string Apply(string source, Insertion insertion)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(insertion);
        var offset = 0;
        for (var line = 1; line < insertion.At.Line && offset < source.Length; line++)
        {
            var next = source.IndexOf('\n', offset);
            if (next < 0) { offset = source.Length; break; }
            offset = next + 1;
        }
        offset = Math.Min(source.Length, offset + insertion.At.Column - 1);
        return source[..offset] + insertion.Text + source[offset..];
    }

    /// <summary>The outcome of one source: the rewritten text, or the input
    /// unchanged when nothing applied.</summary>
    public sealed record RewriteResult(string Output, int Applied);

    /// <summary>
    /// The <c>compile fix</c> rewrite over a whole system: the rows run, and
    /// each TRULIC3005 with a suggested row gets it, one row per outcome on
    /// the owner. A system with an error other than
    /// TRULIC3005, or an incomplete verification result, is left as written:
    /// its untaken outcomes are not yet the ones a passing set of rows
    /// leaves, so a row for them could be one the author never needs.
    /// <paramref name="cacheRoot"/> is the proof cache's root, as
    /// <c>trulic compile</c> passes it.
    /// </summary>
    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Compiler.Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null,
        string? cacheRoot = null,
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
        var run = VerifyRunner.RunParsed(parsed, cacheRoot, config, configDirectory, null, cancellationToken);
        // Whether the build accepts the program, at the severities trulic.json
        // gives (review B1, #1276): an error the project lowered, such as a
        // dead outcome it keeps, does not stop the row, and a warning it
        // raises to an error does.
        if (run.Diagnostics.Any(d => d.Code != DiagnosticCodes.UntakenOutcome
                && Internal.VerificationPipeline.TheBuildRejects(d, config))
            || run.Results.Any(r => r.State is VerificationState.Failed or VerificationState.Unverified)
            || run.SuggestedRows.Count == 0)
            return unchanged;

        var options = config?.Formatting ?? Compiler.Formatting.FormattingOptions.Default;
        var results = new List<RewriteResult>(unchanged);
        for (var i = 0; i < parsed.Count; i++)
        {
            // By the module's index in the run, not its name (review N14).
            // One insertion per function: its rows in outcome order, each
            // written once.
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
            // A block the plan cannot insert into (its closing brace shares
            // a line, `verify "x" { (3) == 1 }`) is planned on the formatted
            // text, which `compile fix` writes anyway (review N1), so one run
            // adds every row.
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

    /// <summary>The insertion for each row owner of <paramref name="module"/>
    /// the plan can insert into.</summary>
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
