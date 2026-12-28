using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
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
        Rewrite(sources, config, paths, configDirectory, projects, ownSourceCount: null, precomputedAnalysis: null, cancellationToken);

    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Compiler.Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? paths,
        string? configDirectory,
        ProjectBoundaries? projects,
        int? ownSourceCount,
        AnalysisResult? precomputedAnalysis = null,
        CancellationToken cancellationToken = default) =>
        Rewrite(sources, config, paths, configDirectory, cancellationToken, out _, projects, ownSourceCount, precomputedAnalysis);

    internal static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Compiler.Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? paths,
        string? configDirectory,
        CancellationToken cancellationToken,
        out int runs,
        ProjectBoundaries? projects = null,
        int? ownSourceCount = null,
        AnalysisResult? precomputedAnalysis = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        runs = 0;
        if (!Removes(config))
            return [.. sources.Select(source => new RewriteResult(source, 0))];
        var current = sources.ToList();
        var applied = new int[sources.Count];
        var writableCount = ownSourceCount is { } count ? Math.Min(count, sources.Count) : sources.Count;
        // A removal that did not compile is not tried again on a later pass.
        var refused = new HashSet<(int Source, string Text)>();
        var maxParallelSmt = Smt.SmtParallelism.Resolve(config?.Verify?.MaxParallelSmt);
        var initialAnalysis = precomputedAnalysis;
        while (true)
        {
            Analyzed? baseline;
            if (initialAnalysis is not null && initialAnalysis.Modules.Count == current.Count)
            {
                baseline = new Analyzed(initialAnalysis, RejectedFor(initialAnalysis.Diagnostics, config));
                initialAnalysis = null;
            }
            else
            {
                baseline = Analyze(current, config, paths, configDirectory, projects);
            }
            if (baseline is null || baseline.Errors > 0)
                break;
            IReadOnlySet<string>? limitToModules = writableCount < baseline.Analysis.Modules.Count
                ? baseline.Analysis.Modules.Take(writableCount).Select(m => m.Name).ToHashSet(StringComparer.Ordinal)
                : null;
            var findings = DeadOutcomeRule.Run(
                baseline.Analysis.Modules,
                maxParallelSmt: maxParallelSmt,
                limitToModules: limitToModules,
                cancellationToken: cancellationToken).Findings;
            runs++;
            var changed = false;
            foreach (var group in findings.GroupBy(f => f.ModuleIndex))
            {
                var index = group.Key;
                if (index >= writableCount) continue;
                SyntaxTree? tree = null;
                foreach (var finding in group
                    .OrderByDescending(f => f.Key.Line)
                    .ThenByDescending(f => f.Key.Column)
                    .ThenByDescending(f => f.Key.OutcomeId))
                {
                    tree ??= SyntaxTree.Parse(current[index]);
                    if (Plan(tree, finding.Key, finding.IsTransitionOwner) is not { } edit)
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
        var modules = new List<ParsedModule>();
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
        IReadOnlyList<ParsedModule> others,
        Compiler.Config.TrulicProjectConfig? config)
    {
        ArgumentNullException.ThrowIfNull(others);
        int? Errors(string source)
        {
            var (module, diagnostics) = TrulicParser.TryParse(source);
            if (module is null || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                return null;
            var modules = new List<ParsedModule> { module };
            modules.AddRange(others.Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal)));
            return RejectedFor(SemanticAnalyzer.AnalyzeComponent(modules, config).Diagnostics, config);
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
        return Plan(tree, finding.Key, finding.IsTransitionOwner);
    }

    internal static Removal? Plan(SyntaxTree tree, OutcomeKey key, bool isTransitionOwner = false)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (isTransitionOwner) return null;
        var at = new SourceLocation(key.Line, key.Column);
        switch (key.Kind)
        {
            case BranchSiteKind.Check when FindCheckClause(tree, at) is { Condition: { } check } clause:
                if (ConditionLeaf(tree, check, key.OutcomeId) is { } checkLeaf) return checkLeaf;
                if (key.OutcomeId == 0 && CannotFail(check)
                    && GuardLeavesOf(check).Count == 1)
                    return Remove(tree, clause.Node.Span, "");
                return null;
            case BranchSiteKind.Condition when FindConditionRoot(tree, at) is { } condition:
                return ConditionLeaf(tree, condition, key.OutcomeId);
            case BranchSiteKind.If when tree.FindNode(at, kind: SyntaxKind.IfStatement) is { } ifNode
                && SyntaxView.Of(ifNode) is IfStatementSyntax ifs:
            {
                var hasElse = ifs.ElseBlock is not null || ifs.ElseIf is not null;
                if (key.OutcomeId == 0 && !hasElse) return null; // the code after the `if`
                var liveBlock = key.OutcomeId == 1 ? ifs.ElseBlock : ifs.ThenBlock;
                var liveElseIf = key.OutcomeId == 1 ? ifs.ElseIf : null;
                var conditionStays = !CannotFail(ifs.Condition);
                if ((liveBlock is not null || liveElseIf is not null) && EndsItsBlock(ifNode))
                {
                    if (conditionStays) return null;
                    if (liveElseIf is not null)
                        return Remove(tree, ifNode.Span, Dedent(Text(tree, liveElseIf.Node.Span).Trim(), tree, ifNode, liveElseIf.Node));
                    if (liveBlock is not null && Inside(liveBlock) is { } inside)
                        return Remove(tree, ifNode.Span,
                            IsShortLink(ifNode) ? "{" + Text(tree, inside) + "}"
                                : Dedent(Text(tree, inside).Trim(), tree, ifNode, liveBlock));
                    return null;
                }
                if (key.OutcomeId == 0 && ifs.ThenBlock is { } thenBlock)
                    return Remove(tree, new SourceSpan(thenBlock.Node.Span.End, ifNode.Span.End - thenBlock.Node.Span.End), "");
                if (key.OutcomeId == 1 && !hasElse && !conditionStays)
                    return Remove(tree, ifNode.Span, IsShortLink(ifNode) ? "{}" : "");
                return null;
            }
            case BranchSiteKind.Match when tree.FindNode(at, kind: SyntaxKind.MatchExpression) is { } matchNode
                && SyntaxView.Of(matchNode) is MatchExpressionSyntax match
                && key.OutcomeId >= 0 && key.OutcomeId < match.Arms.Count
                && match.Arms[key.OutcomeId] is { } arm
                && (arm.Guard is null || CannotFail(arm.Guard)):
                return Remove(tree, arm.Node.Span, "");
            case BranchSiteKind.Table when tree.FindNode(at, kind: SyntaxKind.TableExpression) is { } tableNode
                && SyntaxView.Of(tableNode) is TableExpressionSyntax table
                && key.OutcomeId >= 0 && key.OutcomeId < table.Rows.Count:
                return Remove(tree, table.Rows[key.OutcomeId].Node.Span, "");
            default:
                return null;
        }
    }

    private static CheckClauseSyntax? FindCheckClause(SyntaxTree tree, SourceLocation conditionLocation)
    {
        for (var node = tree.FindToken(conditionLocation)?.Parent; node is not null; node = node.Parent)
        {
            if (node.Kind == SyntaxKind.CheckClause
                && SyntaxView.Of(node) is CheckClauseSyntax clause
                && clause.Condition?.Location == conditionLocation)
                return clause;
        }
        return null;
    }

    private static SyntaxView? FindConditionRoot(SyntaxTree tree, SourceLocation conditionLocation)
    {
        for (var node = tree.FindToken(conditionLocation)?.Parent; node is not null; node = node.Parent)
        {
            var condition = node.Kind switch
            {
                SyntaxKind.IfStatement when SyntaxView.Of(node) is IfStatementSyntax ifs => ifs.Condition,
                SyntaxKind.TernaryExpression when SyntaxView.Of(node) is TernaryExpressionSyntax ife => ife.Condition,
                _ => null,
            };
            if (condition is not null && condition.Location == conditionLocation)
                return condition;
        }
        return null;
    }

    private static Removal Remove(SyntaxTree tree, SourceSpan span, string text) =>
        new(tree.GetLocation(span.Start), tree.GetLocation(span.End), text);

    private static string Text(SyntaxTree tree, SourceSpan span) => tree.Text.Substring(span.Start, span.Length);

    private static Removal? ConditionLeaf(SyntaxTree tree, SyntaxView root, int outcome)
    {
        var leaves = GuardLeavesOf(root);
        if (outcome / 2 >= leaves.Count) return null;
        var leaf = leaves[outcome / 2];
        if (!CannotFail(leaf)) return null;
        return Parent(UnwrapParens(root));

        Removal? Parent(SyntaxView? view)
        {
            if (view is not BinaryExpressionSyntax { Operator: "&&" or "||" } binary) return null;
            var left = UnwrapParens(binary.Left);
            var right = UnwrapParens(binary.Right);
            if (left is not null && left.Node == leaf.Node || right is not null && right.Node == leaf.Node)
            {
                var value = outcome % 2 == 0;
                if ((binary.Operator == "&&") != value) return null;
                var other = left is not null && left.Node == leaf.Node ? right : left;
                if (other is null) return null;
                var span = Covering(binary.Node);
                var kept = Covering(other.Node);
                return Remove(tree, span.Span, "(" + kept + ")");
            }
            return Parent(left) ?? Parent(right);
        }
    }

    private static List<SyntaxView> GuardLeavesOf(SyntaxView? condition)
    {
        var leaves = new List<SyntaxView>();
        Collect(condition);
        return leaves;

        void Collect(SyntaxView? view)
        {
            view = UnwrapParens(view);
            if (view is null) return;
            if (view is BinaryExpressionSyntax { Operator: "&&" or "||" } binary)
            {
                Collect(binary.Left);
                Collect(binary.Right);
                return;
            }
            leaves.Add(view);
        }
    }

    private static SyntaxView? UnwrapParens(SyntaxView? view)
    {
        while (view is ParenthesizedExpressionSyntax paren)
            view = paren.Expression;
        return view;
    }

    /// <summary>The outermost parenthesized node wrapping <paramref name="node"/>, so the parentheses of
    /// a parenthesized operand stay with it.</summary>
    private static SyntaxNode Covering(SyntaxNode node)
    {
        while (node.Parent is { Kind: SyntaxKind.ParenthesizedExpression } parent)
            node = parent;
        return node;
    }

    private static bool CannotFail(SyntaxView? condition) => UnwrapParens(condition) switch
    {
        LiteralExpressionSyntax or NameExpressionSyntax or QualifiedNameExpressionSyntax => true,
        UnaryExpressionSyntax { Operator: "-" } minus when UnwrapParens(minus.Operand) is LiteralExpressionSyntax => true,
        UnaryExpressionSyntax { Operator: "!" } not => CannotFail(not.Operand),
        BinaryExpressionSyntax { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" } binary =>
            CannotFail(binary.Left) && CannotFail(binary.Right),
        _ => false,
    };

    internal static bool CannotFail(BoundExpr condition) => HirBinder.Unwrap(condition) switch
    {
        BoundLiteral or BoundReference { SelfObject: null } or BoundPath => true,
        BoundUnary { Operator: "-", Operand: var operand } when HirBinder.Unwrap(operand) is BoundLiteral => true,
        BoundUnary { Operator: "!" } not => CannotFail(not.Operand),
        BoundBinary { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" } binary =>
            CannotFail(binary.Left) && CannotFail(binary.Right),
        _ => false,
    };

    /// <summary><paramref name="text"/> with each line after the first moved left by the columns between the
    /// <c>if</c> and the first statement of <paramref name="live"/>, when that statement starts a line.</summary>
    private static string Dedent(string text, SyntaxTree tree, SyntaxNode ifNode, BlockSyntax live)
    {
        var first = live.Statements.Count > 0 ? live.Statements[0].Node : null;
        if (first is null || first.Location.Line == live.Node.Location.Line) return text;
        return Dedent(text, tree, ifNode, first);
    }

    private static string Dedent(string text, SyntaxTree tree, SyntaxNode ifNode, SyntaxNode statement)
    {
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

    /// <summary>The text between the braces of <paramref name="block"/>.</summary>
    private static SourceSpan? Inside(BlockSyntax block)
    {
        if (block.Node.FirstToken() is not { Kind: TokenKind.LBrace } open
            || block.Node.LastToken() is not { Kind: TokenKind.RBrace } close)
            return null;
        return new SourceSpan(open.Span.End, close.Span.Start - open.Span.End);
    }

    private static bool IsShortLink(SyntaxNode ifNode) => ifNode.Parent?.Kind == SyntaxKind.ElseClause;

    private static bool EndsItsBlock(SyntaxNode ifNode) =>
        ifNode.Parent?.Kind == SyntaxKind.ElseClause
        || ifNode.Parent is { Kind: SyntaxKind.Block } parentBlock
            && SyntaxView.Of(parentBlock) is BlockSyntax { Statements: [.., var last] }
            && last.Node == ifNode;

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
