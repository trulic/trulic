using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Coverage;

/// <summary>
/// The decisions of a function body that the proof tier and the sampler
/// report outcomes of (<c>if</c> statements and expressions, matches, match
/// guards), by the position the emitter's branch table keys them on, in a
/// fixed pre-order. <see cref="Ordered"/> names a decision independently of
/// where it sits in the file: the proof cache stores an outcome by its
/// decision's index there, because a cache hit can land on a body whose lines
/// moved (the Logic Hash strips locations).
/// </summary>
internal sealed class DecisionSites
{
    public List<(SourceLocation Location, BranchSiteKind Kind)> Ordered { get; } = new();
    public Dictionary<SourceLocation, AstNode> Checks { get; } = new();
    public Dictionary<SourceLocation, AstNode> Conditions { get; } = new();
    public Dictionary<SourceLocation, AstNode> Ifs { get; } = new();
    public Dictionary<SourceLocation, MatchExpr> Matches { get; } = new();
    public Dictionary<SourceLocation, (MatchExpr Match, int Arm)> Guards { get; } = new();

    /// <summary>The statement after each <c>if</c> statement in its block (its
    /// trailing expression for the last one), or null.</summary>
    public Dictionary<IfStatement, AstNode?> Following { get; } = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<IfStatement, (IfStatement Parent, Block? Sibling)> _parents = new(ReferenceEqualityComparer.Instance);

    /// <summary>The continuation of an if chain. Lift its implicit false path past a
    /// containing branch only when every sibling path exits before shared code.
    /// Whether a block exits is <paramref name="exits"/>'s answer, which the caller
    /// takes from the emitter's arms: an arm it drops never runs, and this
    /// written tree does not tell which those are (§6.6.2).</summary>
    public (IfStatement Owner, AstNode? Following) After(IfStatement statement, Func<Block, bool> exits)
    {
        if (exits(statement.ThenBlock))
            while (Following.GetValueOrDefault(statement) is null
                && _parents.TryGetValue(statement, out var edge)
                && edge.Sibling is { } sibling && exits(sibling))
                statement = edge.Parent;
        return (statement, Following.GetValueOrDefault(statement));
    }

    public static DecisionSites Of(FunctionDecl fn)
    {
        var sites = new DecisionSites();
        foreach (var check in fn.Checks)
        {
            sites.Checks.TryAdd(check.Condition.Location, check.Condition);
            sites.Ordered.Add((check.Condition.Location, BranchSiteKind.Check));
            sites.Visit(check.Condition);
        }
        if (fn.Body is not null) sites.Visit(fn.Body);
        return sites;
    }

    /// <summary>The cache form of <paramref name="key"/>: its decision's index
    /// in <see cref="Ordered"/>, or null when the body has no such decision.</summary>
    public int? IndexOf(OutcomeKey key)
    {
        var index = Ordered.IndexOf((new SourceLocation(key.Line, key.Column), key.Kind));
        return index < 0 ? null : index;
    }

    /// <summary>The live key of outcome <paramref name="outcomeId"/> of the
    /// decision at <paramref name="index"/>, or null past the end.</summary>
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
