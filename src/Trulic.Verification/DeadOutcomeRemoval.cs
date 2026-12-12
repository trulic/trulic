using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Coverage;
using Trulic.Compiler.Lowering;

namespace Trulic.Verification;

public static class DeadOutcomeRemoval
{
    public sealed record RewriteResult(string Output, int Applied);

    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Compiler.Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null,
        ProjectBoundaries? projects = null,
        CancellationToken cancellationToken = default) =>
        Rewrite(sources, config, paths, configDirectory, cancellationToken, out _, projects);

    internal static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Compiler.Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? paths,
        string? configDirectory,
        CancellationToken cancellationToken,
        out int runs,
        ProjectBoundaries? projects = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        runs = 0;
        if (!Removes(config))
            return [.. sources.Select(source => new RewriteResult(source, 0))];
        var current = sources.ToList();
        var applied = new int[sources.Count];
        // A removal that did not compile is not tried again on a later pass.
        var refused = new HashSet<(int Source, string Text)>();
        while (true)
        {
            if (Analyze(current, config, paths, configDirectory, projects) is not { } baseline
                || baseline.Errors > 0)
                break;
            var findings = DeadOutcomeRule.Run(baseline.Analysis.Modules, cancellationToken: cancellationToken).Findings;
            runs++;
            var changed = false;
            foreach (var group in findings.GroupBy(f => f.ModuleIndex))
            {
                var index = group.Key;
                if (index >= current.Count) continue;
                ModuleDecl? module = null;
                foreach (var finding in group
                    .OrderByDescending(f => f.Key.Line)
                    .ThenByDescending(f => f.Key.Column)
                    .ThenByDescending(f => f.Key.OutcomeId))
                {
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
                    if (Analyze(trial, config, paths, configDirectory, projects) is not { } after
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
        string? configDirectory,
        ProjectBoundaries? projects)
    {
        var modules = new List<ModuleDecl>();
        foreach (var source in sources)
        {
            var (module, diagnostics) = TrulicParser.TryParse(source);
            if (module is null || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                return null;
            modules.Add(module);
        }
        var analysis = SemanticAnalyzer.Analyze(modules, config, paths, configDirectory, projects);
        if (analysis.Modules.Count != sources.Count)
            return null;
        return new Analyzed(analysis, RejectedFor(analysis.Diagnostics, config));
    }

    private static int RejectedFor(
        IReadOnlyList<Diagnostic> diagnostics, Compiler.Config.TrulicProjectConfig? config) =>
        diagnostics.Count(d => Internal.VerificationPipeline.TheBuildRejects(d, config));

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
            return RejectedFor(SemanticAnalyzer.Analyze(modules, config).Diagnostics, config);
        }
        return Errors(before) == 0 && Errors(after) == 0;
    }

    public sealed record Removal(SourceLocation Start, SourceLocation End, string Text);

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
                    && GuardLeaves.Of(check).Count == 1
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
        var leaves = GuardLeaves.Of(root);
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

    internal static bool CannotFail(AstNode condition) => condition switch
    {
        LiteralExpr or IdentifierExpr or QualifiedIdentifierExpr => true,
        UnaryExpr { Operator: "-", Operand: LiteralExpr } => true,
        UnaryExpr { Operator: "!" } not => CannotFail(not.Operand),
        BinaryExpr { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" } binary =>
            CannotFail(binary.Left) && CannotFail(binary.Right),
        _ => false,
    };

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

    private static (SourceLocation From, SourceLocation To)? Inside(Block block) =>
        block.IsElseIf ? (block.Location, block.End!)
        : block.End is { } end && end.Column > 1
            ? (new SourceLocation(block.Location.Line, block.Location.Column + 1), new SourceLocation(end.Line, end.Column - 1))
            : null;

    private static bool IsShortLink(AstNode node, IfStatement ifs) =>
        node is Block { IsElseIf: true, Statements: [var inner] } && ReferenceEquals(inner, ifs)
        || AstWalk.Children(node).Any(child => IsShortLink(child, ifs));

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

    public static string Apply(string source, Removal edit)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(edit);
        var start = Offset(source, edit.Start);
        var end = Offset(source, edit.End);
        return source[..start] + edit.Text + source[end..];
    }
}
