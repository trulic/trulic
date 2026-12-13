using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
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
                SyntaxTree? tree = null;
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
                    tree ??= SyntaxTree.Parse(current[index]);
                    if (Plan(tree, finding with { Function = function }) is not { } edit)
                        continue;
                    var output = Apply(current[index], edit);
                    if (output.Length >= current[index].Length || !refused.Add((index, output))) continue;
                    var trial = current.ToList();
                    trial[index] = output;
                    if (Analyze(trial, config, paths, configDirectory, projects) is not { } after
                        || after.Errors > 0)
                        continue;
                    current[index] = output;
                    tree = null;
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

    /// <summary>The removal of the dead outcome of <paramref name="finding"/>, planned on
    /// <paramref name="tree"/>, the parsed source of the finding's function. A caller parses each source
    /// version once and plans each of its findings on the same tree.</summary>
    public static Removal? Plan(SyntaxTree tree, DeadOutcomeRule.Finding finding)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(finding);
        if (finding.IsTransitionOwner) return null;
        var fn = finding.Function;
        var key = finding.Key;
        var sites = DecisionSites.Of(fn);
        var at = new SourceLocation(key.Line, key.Column);
        switch (key.Kind)
        {
            case BranchSiteKind.Check when sites.Checks.TryGetValue(at, out var check):
                if (ConditionLeaf(tree, check, key.OutcomeId) is { } checkLeaf) return checkLeaf;
                if (key.OutcomeId == 0 && CannotFail(check)
                    && GuardLeaves.Of(check).Count == 1
                    && fn.Checks.FirstOrDefault(c => c.Condition.Location == at) is { } clause
                    && tree.FindNode(clause.Location, kind: SyntaxKind.CheckClause) is { } clauseNode)
                    return Remove(tree, clauseNode.Span, "");
                return null;
            case BranchSiteKind.Condition when sites.Conditions.TryGetValue(at, out var condition):
                return ConditionLeaf(tree, condition, key.OutcomeId);
            case BranchSiteKind.If when sites.Ifs.TryGetValue(at, out var node) && node is IfStatement ifs:
            {
                var live = key.OutcomeId == 1 ? ifs.ElseBlock : ifs.ThenBlock;
                if (key.OutcomeId == 0 && ifs.ElseBlock is null) return null; // the code after the `if`
                if (tree.FindNode(ifs.Location, kind: SyntaxKind.IfStatement) is not { } ifNode) return null;
                var conditionStays = !CannotFail(ifs.Condition);
                if (live is not null && EndsItsBlock(fn.Body!, ifs))
                    return !conditionStays && Inside(tree, ifNode, live) is { } inside
                        ? Remove(tree, ifNode.Span,
                            IsShortLink(fn.Body!, ifs) && !live.IsElseIf ? "{" + Text(tree, inside) + "}"
                                : Dedent(Text(tree, inside).Trim(), tree, ifNode, live))
                        : null;
                if (key.OutcomeId == 0 && ifNode.ChildNode(SyntaxKind.Block) is { } thenBlock)
                    return Remove(tree, new SourceSpan(thenBlock.Span.End, ifNode.Span.End - thenBlock.Span.End), "");
                if (key.OutcomeId == 1 && ifs.ElseBlock is null && !conditionStays)
                    return Remove(tree, ifNode.Span, IsShortLink(fn.Body!, ifs) ? "{}" : "");
                return null;
            }
            case BranchSiteKind.Match when sites.Matches.TryGetValue(at, out var match)
                && key.OutcomeId < match.Arms.Count
                && match.Arms[key.OutcomeId] is { } arm
                && (arm.Guard is null || CannotFail(arm.Guard))
                && tree.FindNode(arm.Location, kind: SyntaxKind.MatchArm) is { } armNode:
                return Remove(tree, armNode.Span, "");
            default:
                return null;
        }
    }

    private static Removal Remove(SyntaxTree tree, SourceSpan span, string text) =>
        new(tree.GetLocation(span.Start), tree.GetLocation(span.End), text);

    private static string Text(SyntaxTree tree, SourceSpan span) => tree.Text.Substring(span.Start, span.Length);

    private static Removal? ConditionLeaf(SyntaxTree tree, AstNode root, int outcome)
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
                return Covering(tree, binary) is { } span && Covering(tree, other) is { } kept
                    ? Remove(tree, span.Span, "(" + kept + ")") : null;
            }
            return Parent(binary.Left) ?? Parent(binary.Right);
        }
    }

    /// <summary>The innermost node whose text holds the text of <paramref name="node"/>, so the parentheses of
    /// a parenthesized operand stay with it.</summary>
    private static SyntaxNode? Covering(SyntaxTree tree, AstNode node)
    {
        if (node.End is not { } end) return null;
        var start = tree.GetOffset(node.Location);
        var stop = tree.GetOffset(end);
        return start < 0 || stop < start ? null : tree.FindCoveringNode(new SourceSpan(start, stop - start));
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

    /// <summary><paramref name="text"/> with each line after the first moved left by the columns between the
    /// <c>if</c> and the first statement of <paramref name="live"/>, when that statement starts a line.</summary>
    private static string Dedent(string text, SyntaxTree tree, SyntaxNode ifNode, Block live)
    {
        var first = live.Statements.Count > 0 ? live.Statements[0].Location : live.TrailingExpr?.Location;
        if (first is not { } at || tree.FindNode(at) is not { } statement
            || tree.FindNode(live.Location) is not { } block
            || statement.Location.Line == block.Location.Line) return text;
        var shift = statement.Location.Column - ifNode.Location.Column;
        if (shift <= 0) return text;
        var pad = new string(' ', shift);
        var lines = new LineMap(text);
        var changes = new List<TextChange>();
        for (var line = 2; line <= lines.LineCount; line++)
        {
            var start = lines.LineStart(line);
            if (string.CompareOrdinal(text, start, pad, 0, shift) == 0)
                changes.Add(new TextChange(new SourceSpan(start, shift), ""));
        }
        return TextChange.Apply(text, changes);
    }

    /// <summary>The text between the braces of the live block, or the whole <c>else if</c> statement.</summary>
    private static SourceSpan? Inside(SyntaxTree tree, SyntaxNode ifNode, Block block)
    {
        if (block.IsElseIf)
            return ifNode.ChildNode(SyntaxKind.ElseClause)?.ChildNode(SyntaxKind.IfStatement)?.Span;
        if (tree.FindNode(block.Location, kind: SyntaxKind.Block) is not { } node
            || node.FirstToken() is not { Kind: TokenKind.LBrace } open
            || node.LastToken() is not { Kind: TokenKind.RBrace } close)
            return null;
        return new SourceSpan(open.Span.End, close.Span.Start - open.Span.End);
    }

    private static bool IsShortLink(AstNode node, IfStatement ifs) =>
        node is Block { IsElseIf: true, Statements: [var inner] } && ReferenceEquals(inner, ifs)
        || AstWalk.Children(node).Any(child => IsShortLink(child, ifs));

    private static bool EndsItsBlock(AstNode node, IfStatement ifs)
    {
        if (node is Block { TrailingExpr: null, Statements: [.., var last] } && ReferenceEquals(last, ifs))
            return true;
        return AstWalk.Children(node).Any(child => EndsItsBlock(child, ifs));
    }

    public static string Apply(string source, Removal edit)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(edit);
        var lines = new LineMap(source);
        var start = lines.GetOffset(edit.Start);
        var end = lines.GetOffset(edit.End);
        return TextChange.Apply(source, [new TextChange(new SourceSpan(start, end - start), edit.Text)]);
    }
}
