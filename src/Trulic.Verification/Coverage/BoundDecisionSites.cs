using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Coverage;

/// <summary>The decision sites of an owner's checks and body, read from the typed IR in source order:
/// each check, each <c>if</c> and its compound condition, each <c>match</c> and each arm
/// guard, and each decision table, with the bound node at each.</summary>
internal sealed class BoundDecisionSites
{
    public List<(SourceLocation Location, BranchSiteKind Kind)> Ordered { get; } = new();
    public Dictionary<SourceLocation, BoundExpr> Checks { get; } = new();
    public Dictionary<SourceLocation, BoundExpr> Conditions { get; } = new();
    public Dictionary<SourceLocation, BoundNode> Ifs { get; } = new();
    public Dictionary<SourceLocation, BoundMatch> Matches { get; } = new();
    public Dictionary<SourceLocation, (BoundMatch Match, int Arm)> Guards { get; } = new();
    public Dictionary<SourceLocation, BoundTable> Tables { get; } = new();

    /// <summary>For each <c>if</c> statement of a block, the statement or value after it, or null when it ends the block.</summary>
    public Dictionary<BoundIf, BoundNode?> Following { get; } = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<BoundIf, (BoundIf Parent, BoundExpr? Sibling)> _parents = new(ReferenceEqualityComparer.Instance);

    /// <summary>The <c>if</c> whose follower a statement that exits its branch
    /// falls through to, with that follower.</summary>
    public (BoundIf Owner, BoundNode? Following) After(BoundIf statement, System.Func<BoundExpr, bool> exits)
    {
        if (exits(statement.Then))
            while (Following.GetValueOrDefault(statement) is null
                && _parents.TryGetValue(statement, out var edge)
                && edge.Sibling is { } sibling && exits(sibling))
                statement = edge.Parent;
        return (statement, Following.GetValueOrDefault(statement));
    }

    public static BoundDecisionSites Of(BoundFunctionDecl function) => Of(function.Checks, function.Body);

    public static BoundDecisionSites Of(BoundCheckOwner owner) => Of(owner.Checks, owner.Body);

    private static BoundDecisionSites Of(IReadOnlyList<BoundCheck> checks, BoundBlock? body)
    {
        var sites = new BoundDecisionSites();
        var scratch = new List<BoundNode>(32);
        foreach (var check in checks)
        {
            sites.Checks.TryAdd(check.Condition.Location, check.Condition);
            sites.Ordered.Add((check.Condition.Location, BranchSiteKind.Check));
            sites.Visit(check.Condition, scratch);
        }
        if (body is not null) sites.Visit(body, scratch);
        return sites;
    }

    public int? IndexOf(OutcomeKey key)
    {
        var index = Ordered.IndexOf((new SourceLocation(key.Line, key.Column), key.Kind));
        return index < 0 ? null : index;
    }

    public OutcomeKey? KeyAt(int index, int outcomeId) =>
        index >= 0 && index < Ordered.Count
            ? OutcomeKey.At(Ordered[index].Location, Ordered[index].Kind, outcomeId)
            : null;

    private void Visit(BoundNode node, List<BoundNode> scratch)
    {
        if (node is BoundExpr value)
            node = HirBinder.Unwrap(value);
        switch (node)
        {
            case BoundBlock { Form: BoundBlockForm.Block } block:
                for (var i = 0; i < block.Statements.Length; i++)
                    if (block.Statements[i] is BoundIf ifs)
                        Following[ifs] = i + 1 < block.Statements.Length
                            ? block.Statements[i + 1]
                            : block.Result;
                break;
            case BoundIf or BoundConditional:
                if (node is BoundIf parent)
                {
                    if (parent.Then is BoundBlock { Statements: [.., BoundIf thenLast] })
                        _parents[thenLast] = (parent, parent.Else);
                    if (parent.Else is BoundBlock { Form: BoundBlockForm.Block, Statements: [.., BoundIf elseLast] })
                        _parents[elseLast] = (parent, parent.Then);
                }
                var site = node is BoundConditional cond ? cond.DecisionLocation : node.Location;
                if (Ifs.TryAdd(site, node)) Ordered.Add((site, BranchSiteKind.If));
                var condition = node is BoundIf statement ? statement.Condition : ((BoundConditional)node).Condition;
                if (HirBinder.Unwrap(condition) is BoundBinary { Operator: "&&" or "||" }
                    && Conditions.TryAdd(condition.Location, condition))
                    Ordered.Add((condition.Location, BranchSiteKind.Condition));
                break;
            case BoundMatch match:
                if (Matches.TryAdd(match.Location, match)) Ordered.Add((match.Location, BranchSiteKind.Match));
                for (var i = 0; i < match.Arms.Length; i++)
                    if (match.Arms[i].Guard is { } guard && Guards.TryAdd(guard.Location, (match, i)))
                        Ordered.Add((guard.Location, BranchSiteKind.Guard));
                break;
            case BoundTable table:
                if (Tables.TryAdd(table.Location, table)) Ordered.Add((table.Location, BranchSiteKind.Table));
                break;
        }
        var start = scratch.Count;
        AppendEvaluatedChildren(node, scratch);
        var end = scratch.Count;
        for (var i = start; i < end; i++)
            Visit(scratch[i], scratch);
        scratch.RemoveRange(start, end - start);
    }

    internal static void AppendEvaluatedChildren(BoundNode node, List<BoundNode> destination)
    {
        switch (node)
        {
            case BoundMatch match:
                destination.Add(match.Subject);
                for (var i = 0; i < match.Arms.Length; i++)
                {
                    var arm = match.Arms[i];
                    if (arm.Guard is not null) destination.Add(arm.Guard);
                    destination.Add(arm.Body);
                }
                break;
            case BoundTable table:
                for (var i = 0; i < table.Inputs.Length; i++) destination.Add(table.Inputs[i]);
                for (var i = 0; i < table.Rows.Length; i++) destination.Add(table.Rows[i].Result);
                break;
            default:
                HirWalk.AppendChildren(node, destination);
                break;
        }
    }

    /// <summary>The children of <paramref name="node"/> a run evaluates, as <c>SyntaxWalk.EvaluatedChildren</c> lists
    /// them: a <c>match</c> without its patterns and a table without its cells.</summary>
    internal static IEnumerable<BoundNode> EvaluatedChildren(BoundNode node)
    {
        switch (node)
        {
            case BoundMatch match:
                yield return match.Subject;
                foreach (var arm in match.Arms)
                {
                    if (arm.Guard is not null) yield return arm.Guard;
                    yield return arm.Body;
                }
                break;
            case BoundTable table:
                foreach (var input in table.Inputs) yield return input;
                foreach (var row in table.Rows) yield return row.Result;
                break;
            default:
                foreach (var child in HirWalk.Children(node)) yield return child;
                break;
        }
    }
}
