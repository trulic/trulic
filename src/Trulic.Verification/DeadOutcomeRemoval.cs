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

namespace Trulic.Verification;

/// <summary>
/// The <c>compile fix</c> rewrite for a dead outcome
/// (<see cref="DiagnosticCodes.UnreachableOutcome"/>, #1276): the outcome
/// <see cref="DeadOutcomeRule"/> reports is removed where the result still
/// compiles.
/// <list type="bullet">
/// <item>An <c>if</c> that ends its block, with one side dead, becomes its
/// live side's statements. Both nested and short <c>else if</c> chains retain
/// their spelling when the live side is another link. A final short link
/// becomes <c>else { … }</c> when its live side is a block.</item>
/// <item>Elsewhere a dead <c>else</c> is dropped, and a dead <c>then</c> of an
/// <c>if</c> without an <c>else</c> takes the whole statement.</item>
/// <item>A dead match arm is dropped.</item>
/// </list>
/// <para>A removal never changes what the function does. A dead outcome is
/// dead for the inputs that get past its condition, so a removal that drops
/// the condition with it (the <c>if</c> that becomes its live side, the
/// statement a dead <c>then</c> takes, a dead arm's guard) is made only when
/// the condition cannot throw or reject (<see cref="CannotFail"/>): a call can
/// reject, and arithmetic can overflow or divide by zero, so dropping either
/// would drop a rejection or a defect. Such an outcome keeps its diagnostic
/// without a fix.</para>
/// <para>A system with an analysis error is left as written. Each removal is
/// checked: the system is analyzed again with it, and a removal that adds an
/// error (a match left without its catch-all, a body
/// left without a return) is not applied, so the diagnostic stays without a
/// fix. Any other dead outcome (a side of an <c>if</c> expression, a guard
/// leaf, the code after an <c>if</c>) is the author's to remove.</para>
/// <para>A project that lowers <see cref="DiagnosticCodes.UnreachableOutcome"/>
/// in <c>trulic.json</c> keeps its dead outcomes on purpose, so nothing is
/// removed (<see cref="Removes"/>).</para>
/// <para><see cref="Plan"/> is the one removal both surfaces apply: this
/// rewrite, and the editor's quick fix, which checks its result with
/// <see cref="KeepsAnalysis"/>.</para>
/// </summary>
public static class DeadOutcomeRemoval
{
    /// <summary>The outcome of one source: the rewritten text, or the input
    /// unchanged when nothing applied.</summary>
    public sealed record RewriteResult(string Output, int Applied);

    /// <summary>
    /// The rewrite over a whole system, one result per source in order.
    /// <paramref name="config"/>, <paramref name="paths"/> and
    /// <paramref name="configDirectory"/> are the analysis inputs a system
    /// build passes.
    /// </summary>
    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Compiler.Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null,
        CancellationToken cancellationToken = default) =>
        Rewrite(sources, config, paths, configDirectory, cancellationToken, out _);

    /// <summary>
    /// <see cref="Rewrite(IReadOnlyList{string}, Compiler.Config.TrulicProjectConfig?, IReadOnlyList{string}?, string?, CancellationToken)"/>,
    /// also saying how many times it ran <see cref="DeadOutcomeRule"/>, the
    /// rewrite's cost: one run for each pass, the last finding nothing left
    /// to remove.
    /// </summary>
    internal static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Compiler.Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? paths,
        string? configDirectory,
        CancellationToken cancellationToken,
        out int runs)
    {
        ArgumentNullException.ThrowIfNull(sources);
        runs = 0;
        if (!Removes(config))
            return [.. sources.Select(source => new RewriteResult(source, 0))];
        var current = sources.ToList();
        var applied = new int[sources.Count];
        // A removal that did not compile is not tried again on a later pass.
        var refused = new HashSet<(int Source, string Text)>();
        // One run of the rule answers for every outcome of the system, and a
        // removal never makes a dead outcome live, so a pass removes all it
        // can before it asks again: asking after each removal made a file of
        // n dead outcomes n runs of the rule. A pass takes a source's
        // outcomes from the last decision site to the first, and plans each
        // over the source as the removals before it left it: a removal
        // starts at or after its own site, so every site still to come keeps
        // its line and column, and an outcome that holds an earlier removal
        // (a dead else around a lifted inner one) is planned over what that
        // removal left. The rewrite runs passes until none applies. Every
        // applied removal makes its source shorter, so the passes end: a cap
        // left the outcomes past it in a file `compile fix` reported fixed,
        // and the next `fix --check` failed (Copilot r4441173374).
        while (true)
        {
            // A system that does not analyze is not rewritten: the rule's
            // answer can rest on a declaration the author has not settled (a
            // name declared twice), and the editor asks only a clean stage.
            if (Analyze(current, config, paths, configDirectory) is not { } baseline
                || baseline.Errors > 0)
                break;
            var findings = DeadOutcomeRule.Run(baseline.Analysis.Modules, cancellationToken: cancellationToken).Findings;
            runs++;
            var changed = false;
            foreach (var group in findings.GroupBy(f => f.ModuleIndex))
            {
                var index = group.Key;
                if (index >= current.Count) continue;
                // The module as the last removal applied left it; null while
                // the pass's own analysis still holds.
                ModuleDecl? module = null;
                foreach (var finding in group
                    .OrderByDescending(f => f.Key.Line)
                    .ThenByDescending(f => f.Key.Column)
                    .ThenByDescending(f => f.Key.OutcomeId))
                {
                    // The rule names a function only when its module declares
                    // it once, and a removal edits inside a body, so the name
                    // still finds it.
                    var function = module is null
                        ? finding.Function
                        : CheckOwners.Functions(module)
                            .FirstOrDefault(f => string.Equals(CheckOwners.Target(module, f), CheckOwners.Target(baseline.Analysis.Modules[index], finding.Function), StringComparison.Ordinal));
                    if (function is null) continue;
                    if (Plan(current[index], finding with { Function = function }) is not { } edit)
                        continue;
                    var output = Apply(current[index], edit);
                    if (output.Length >= current[index].Length || !refused.Add((index, output))) continue;
                    var trial = current.ToList();
                    trial[index] = output;
                    if (Analyze(trial, config, paths, configDirectory) is not { } after
                        || after.Errors > 0)
                        continue;
                    current[index] = output;
                    module = after.Analysis.Modules[index];
                    applied[index]++;
                    changed = true;
                }
            }
            if (!changed) break;
        }
        return [.. current.Select((output, i) => new RewriteResult(applied[i] == 0 ? sources[i] : output, applied[i]))];
    }

    /// <summary>
    /// Whether a dead outcome is removed under <paramref name="config"/>: only
    /// while <see cref="DiagnosticCodes.UnreachableOutcome"/> stays an error.
    /// A project that lowers it or turns it off keeps the outcome, so
    /// <c>compile fix</c> and the editor's quick fix leave it alone and
    /// <c>compile fix --check</c> passes on what <c>compile</c> passes.
    /// </summary>
    public static bool Removes(Compiler.Config.TrulicProjectConfig? config)
    {
        if (config is null) return true;
        var probe = new Diagnostic(DiagnosticCodes.UnreachableOutcome, "", DiagnosticSeverity.Error, new SourceLocation(1, 1));
        return Compiler.Config.TrulicProjectConfigLoader.TryApplyOverride(probe, config, out var configured)
            && configured.Severity == DiagnosticSeverity.Error;
    }

    private sealed record Analyzed(AnalysisResult Analysis, int Errors);

    private static Analyzed? Analyze(
        List<string> sources,
        Compiler.Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? paths,
        string? configDirectory)
    {
        var modules = new List<ModuleDecl>();
        foreach (var source in sources)
        {
            var (module, diagnostics) = TrulicParser.TryParse(source);
            if (module is null || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                return null;
            modules.Add(module);
        }
        var analysis = SemanticAnalyzer.AnalyzeForBuildErrors(modules, config, paths, configDirectory);
        if (analysis.Modules.Count != sources.Count)
            return null;
        return new Analyzed(analysis, RejectedFor(analysis.Diagnostics, config));
    }

    /// <summary>
    /// The diagnostics of <paramref name="diagnostics"/> the build rejects a
    /// program for, as <c>trulic compile</c> counts them
    /// (<see cref="Internal.VerificationPipeline.TheBuildRejects(Diagnostic, Compiler.Config.TrulicProjectConfig?)"/>):
    /// an error the system lowers does not leave the system "with an analysis
    /// error" (#1276), and a warning it raises to an error does (pass 8, N17).
    /// Read raw, a lowered TRULIC3001 kept every dead outcome, so
    /// <c>compile fix --check</c> passed where <c>compile</c> failed.
    /// </summary>
    private static int RejectedFor(
        IReadOnlyList<Diagnostic> diagnostics, Compiler.Config.TrulicProjectConfig? config) =>
        diagnostics.Count(d => Internal.VerificationPipeline.TheBuildRejects(d, config));

    /// <summary>
    /// Whether <paramref name="after"/>, in place of <paramref name="before"/>
    /// among <paramref name="others"/>, analyzes with no error where
    /// <paramref name="before"/> did: the check a removal passes before it is
    /// applied. A system that does not analyze is not rewritten, as
    /// <see cref="Rewrite"/> leaves it.
    /// </summary>
    public static bool KeepsAnalysis(
        string before,
        string after,
        IReadOnlyList<ModuleDecl> others,
        Compiler.Config.TrulicProjectConfig? config)
    {
        ArgumentNullException.ThrowIfNull(others);
        int? Errors(string source)
        {
            var (module, diagnostics) = TrulicParser.TryParse(source);
            if (module is null || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                return null;
            var modules = new List<ModuleDecl> { module };
            modules.AddRange(others.Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal)));
            return RejectedFor(SemanticAnalyzer.AnalyzeForBuildErrors(modules, config).Diagnostics, config);
        }
        return Errors(before) == 0 && Errors(after) == 0;
    }

    /// <summary>A replacement of the text from <c>Start</c> to <c>End</c>
    /// (exclusive) with <c>Text</c>: one removal of a dead outcome.</summary>
    public sealed record Removal(SourceLocation Start, SourceLocation End, string Text);

    /// <summary>The removal of <paramref name="finding"/>'s outcome from
    /// <paramref name="source"/>, the text its function was parsed from, or
    /// null when it has none.</summary>
    public static Removal? Plan(string source, DeadOutcomeRule.Finding finding)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(finding);
        if (finding.IsTransitionOwner) return null;
        var fn = finding.Function;
        var key = finding.Key;
        var sites = DecisionSites.Of(fn);
        var at = new SourceLocation(key.Line, key.Column);
        switch (key.Kind)
        {
            case BranchSiteKind.Check when sites.Checks.TryGetValue(at, out var check):
                if (ConditionLeaf(source, check, key.OutcomeId) is { } checkLeaf) return checkLeaf;
                if (key.OutcomeId == 0 && CannotFail(check)
                    && ExpressionEmitter.GuardLeaves(check).Count == 1
                    && fn.Checks.FirstOrDefault(c => c.Condition.Location == at) is { End: { } checkEnd } clause)
                    return new Removal(clause.Location, checkEnd, "");
                return null;
            case BranchSiteKind.Condition when sites.Conditions.TryGetValue(at, out var condition):
                return ConditionLeaf(source, condition, key.OutcomeId);
            case BranchSiteKind.If when sites.Ifs.TryGetValue(at, out var node) && node is IfStatement ifs:
            {
                var live = key.OutcomeId == 1 ? ifs.ElseBlock : ifs.ThenBlock;
                if (key.OutcomeId == 0 && ifs.ElseBlock is null) return null; // the code after the `if`
                if (ifs.End is not { } ifEnd) return null;
                // An `if` that ends its block is replaced by its live side's
                // statements: `else { if (c) { A } else { B } }` with B dead
                // reads `else { A }`, so the last `else if` becomes `else`. A
                // dropped `else` there would leave the block's end reachable
                // where it was not, and a body that must return would not.
                // Both of these drop the condition, so they need one that
                // cannot fail; an `if` that ends its block and has a condition
                // that can is left whole, since dropping its `else` alone
                // would leave the block's end reachable.
                var conditionStays = !CannotFail(ifs.Condition);
                if (live is not null && EndsItsBlock(fn.Body!, ifs))
                    return !conditionStays && Inside(live) is var (from, to)
                        ? new Removal(ifs.Location, ifEnd,
                            IsShortLink(fn.Body!, ifs) && !live.IsElseIf ? "{" + Slice(source, from, to) + "}"
                                : Dedent(Slice(source, from, to).Trim(), live, ifs))
                        : null;
                if (key.OutcomeId == 0 && ifs.ThenBlock.End is { } thenEnd)
                    return new Removal(thenEnd, ifEnd, "");
                if (key.OutcomeId == 1 && ifs.ElseBlock is null && !conditionStays)
                    return new Removal(ifs.Location, ifEnd, IsShortLink(fn.Body!, ifs) ? "{}" : "");
                return null;
            }
            case BranchSiteKind.Match when sites.Matches.TryGetValue(at, out var match)
                && key.OutcomeId < match.Arms.Count
                && match.Arms[key.OutcomeId] is { End: { } armEnd } arm
                && (arm.Guard is null || CannotFail(arm.Guard)):
                return new Removal(arm.Location, armEnd, "");
            default:
                return null;
        }
    }

    private static Removal? ConditionLeaf(string source, AstNode root, int outcome)
    {
        var leaves = ExpressionEmitter.GuardLeaves(root);
        if (outcome / 2 >= leaves.Count) return null;
        var leaf = leaves[outcome / 2];
        if (!CannotFail(leaf)) return null;
        return Parent(root);

        Removal? Parent(AstNode node)
        {
            if (node is not BinaryExpr { Operator: "&&" or "||" } binary) return null;
            if (ReferenceEquals(binary.Left, leaf) || ReferenceEquals(binary.Right, leaf))
            {
                var value = outcome % 2 == 0;
                if ((binary.Operator == "&&") != value) return null;
                var other = ReferenceEquals(binary.Left, leaf) ? binary.Right : binary.Left;
                return BalancedExpressionSpan(source, binary) is { } span && BalancedExpressionSpan(source, other) is { } kept
                    ? new Removal(span.From, span.To, "(" + Slice(source, kept.From, kept.To) + ")") : null;
            }
            return Parent(binary.Left) ?? Parent(binary.Right);
        }
    }

    private static (SourceLocation From, SourceLocation To)? BalancedExpressionSpan(string source, AstNode node)
    {
        if (node.End is not { } end) return null;
        var tokens = Lexer.Tokenize(source).Tokens.Where(t => t.Kind is not (TokenKind.Newline or TokenKind.Eof)).ToArray();
        var pairs = new Dictionary<int, int>();
        var opened = new Stack<int>();
        for (var i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].Kind == TokenKind.LParen) opened.Push(i);
            else if (tokens[i].Kind == TokenKind.RParen)
            {
                if (opened.Count == 0) return null;
                var from = opened.Pop();
                pairs[from] = i;
                pairs[i] = from;
            }
        }
        if (opened.Count != 0) return null;
        var first = Array.FindIndex(tokens, t => t.Line == node.Location.Line && t.Column == node.Location.Column);
        var after = Array.FindIndex(tokens, t => t.Line > end.Line || t.Line == end.Line && t.Column >= end.Column);
        var last = after < 0 ? tokens.Length - 1 : after - 1;
        if (first < 0 || last < first) return null;
        for (var i = first; i <= last; i++)
        {
            if (!pairs.TryGetValue(i, out var matching)) continue;
            if (matching < first) { first = matching; i = first - 1; }
            else if (matching > last) last = matching;
        }
        return (new SourceLocation(tokens[first].Line, tokens[first].Column), new SourceLocation(tokens[last].EndLine, tokens[last].EndColumn));
    }

    /// <summary>
    /// Whether evaluating <paramref name="condition"/> can neither throw nor
    /// reject: comparisons and Boolean operators over names, literals and
    /// negated literals. A call can reject (a callee's <c>check</c>), and
    /// arithmetic can overflow or divide by zero, so a condition that holds
    /// either is not one a removal may drop.
    /// </summary>
    internal static bool CannotFail(AstNode condition) => condition switch
    {
        LiteralExpr or IdentifierExpr or QualifiedIdentifierExpr => true,
        UnaryExpr { Operator: "-", Operand: LiteralExpr } => true,
        UnaryExpr { Operator: "!" } not => CannotFail(not.Operand),
        BinaryExpr { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" or "and" or "or" } binary =>
            CannotFail(binary.Left) && CannotFail(binary.Right),
        _ => false,
    };

    /// <summary>
    /// The live side's statements, moved out to the <c>if</c>'s own indent:
    /// every line after the first loses the columns its block indented it by,
    /// so the editor's edit reads as <c>trulic compile fix</c> formats it.
    /// </summary>
    private static string Dedent(string text, Block live, IfStatement ifs)
    {
        var first = live.Statements.Count > 0 ? live.Statements[0].Location
            : live.TrailingExpr?.Location;
        if (first is not { } at || at.Line == live.Location.Line) return text;
        var shift = at.Column - ifs.Location.Column;
        if (shift <= 0) return text;
        var pad = new string(' ', shift);
        var lines = text.Split('\n');
        for (var i = 1; i < lines.Length; i++)
            if (lines[i].StartsWith(pad, StringComparison.Ordinal))
                lines[i] = lines[i][shift..];
        return string.Join('\n', lines);
    }

    /// <summary>The block's contents, excluding any written braces, as a span.</summary>
    private static (SourceLocation From, SourceLocation To)? Inside(Block block) =>
        block.IsElseIf ? (block.Location, block.End!)
        : block.End is { } end && end.Column > 1
            ? (new SourceLocation(block.Location.Line, block.Location.Column + 1), new SourceLocation(end.Line, end.Column - 1))
            : null;

    private static bool IsShortLink(AstNode node, IfStatement ifs) =>
        node is Block { IsElseIf: true, Statements: [var inner] } && ReferenceEquals(inner, ifs)
        || AstWalk.Children(node).Any(child => IsShortLink(child, ifs));

    /// <summary>Whether <paramref name="ifs"/> is the last statement of the
    /// block that holds it, with no trailing expression after it.</summary>
    private static bool EndsItsBlock(AstNode node, IfStatement ifs)
    {
        if (node is Block { TrailingExpr: null, Statements: [.., var last] } && ReferenceEquals(last, ifs))
            return true;
        return AstWalk.Children(node).Any(child => EndsItsBlock(child, ifs));
    }

    private static int Offset(string source, SourceLocation at)
    {
        var line = 1;
        var i = 0;
        while (line < at.Line && i < source.Length)
        {
            if (source[i] == '\n') line++;
            i++;
        }
        return Math.Min(source.Length, i + at.Column - 1);
    }

    private static string Slice(string source, SourceLocation from, SourceLocation to)
    {
        var start = Offset(source, from);
        var end = Offset(source, to);
        return end > start ? source[start..end] : "";
    }

    /// <summary><paramref name="source"/> with <paramref name="edit"/> applied.</summary>
    public static string Apply(string source, Removal edit)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(edit);
        var start = Offset(source, edit.Start);
        var end = Offset(source, edit.End);
        return source[..start] + edit.Text + source[end..];
    }
}
