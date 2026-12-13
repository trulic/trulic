using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Coverage;

internal sealed class DecisionSites
{
    public List<(SourceLocation Location, BranchSiteKind Kind)> Ordered { get; } = new();
    public Dictionary<SourceLocation, AstNode> Checks { get; } = new();
    public Dictionary<SourceLocation, AstNode> Conditions { get; } = new();
    public Dictionary<SourceLocation, AstNode> Ifs { get; } = new();
    public Dictionary<SourceLocation, MatchExpr> Matches { get; } = new();
    public Dictionary<SourceLocation, (MatchExpr Match, int Arm)> Guards { get; } = new();

    public Dictionary<IfStatement, AstNode?> Following { get; } = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<IfStatement, (IfStatement Parent, Block? Sibling)> _parents = new(ReferenceEqualityComparer.Instance);

    public (IfStatement Owner, AstNode? Following) After(IfStatement statement, Func<Block, bool> exits)
    {
        if (exits(statement.ThenBlock))
            while (Following.GetValueOrDefault(statement) is null
                && _parents.TryGetValue(statement, out var edge)
                && edge.Sibling is { } sibling && exits(sibling))
                statement = edge.Parent;
        return (statement, Following.GetValueOrDefault(statement));
    }

    public static DecisionSites Of(FunctionDecl fn) => Of(fn.Checks, fn.Body);

    public static DecisionSites Of(CheckOwner owner) => Of(owner.Checks, owner.Body);

    private static DecisionSites Of(IReadOnlyList<CheckClause> checks, Block? body)
    {
        var sites = new DecisionSites();
        foreach (var check in checks)
        {
            sites.Checks.TryAdd(check.Condition.Location, check.Condition);
            sites.Ordered.Add((check.Condition.Location, BranchSiteKind.Check));
            sites.Visit(check.Condition);
        }
        if (body is not null) sites.Visit(body);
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

    private void Visit(AstNode node)
    {
        switch (node)
        {
            case Block block:
                for (var i = 0; i < block.Statements.Count; i++)
                    if (block.Statements[i] is IfStatement ifs)
                        Following[ifs] = i + 1 < block.Statements.Count
                            ? block.Statements[i + 1]
                            : block.TrailingExpr;
                break;
            case IfStatement or IfExpr:
                if (node is IfStatement parent)
                {
                    if (parent.ThenBlock.Statements.Count > 0 && parent.ThenBlock.Statements[^1] is IfStatement thenLast)
                        _parents[thenLast] = (parent, parent.ElseBlock);
                    if (parent.ElseBlock is { Statements.Count: > 0 } elseBlock && elseBlock.Statements[^1] is IfStatement elseLast)
                        _parents[elseLast] = (parent, parent.ThenBlock);
                }
                if (Ifs.TryAdd(node.Location, node)) Ordered.Add((node.Location, BranchSiteKind.If));
                var condition = node is IfStatement s ? s.Condition : ((IfExpr)node).Condition;
                if (condition is BinaryExpr { Operator: "&&" or "||" } && Conditions.TryAdd(condition.Location, condition))
                    Ordered.Add((condition.Location, BranchSiteKind.Condition));
                break;
            case MatchExpr match:
                if (Matches.TryAdd(match.Location, match)) Ordered.Add((match.Location, BranchSiteKind.Match));
                for (var i = 0; i < match.Arms.Count; i++)
                    if (match.Arms[i].Guard is { } guard && Guards.TryAdd(guard.Location, (match, i)))
                        Ordered.Add((guard.Location, BranchSiteKind.Guard));
                break;
        }
        foreach (var child in AstWalk.EvaluatedChildren(node))
            Visit(child);
    }
}
