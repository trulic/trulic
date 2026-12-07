using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal static class ResultFlow
{
    public static bool Branches(AstNode value) => value switch
    {
        ExprStatement statement => Branches(statement.Expression),
        IfExpr or MatchExpr or TableExpr or Block => true,
        _ => false,
    };

    public static IEnumerable<AstNode> Leaves(AstNode value) => Leaves(value, null);

    public static IEnumerable<AstNode> LiveLeaves(AstNode value, ModuleAnalysis analysis) => Leaves(value, analysis);

    private static IEnumerable<AstNode> Leaves(AstNode value, ModuleAnalysis? analysis)
    {
        var children = ResultChildren(value, analysis);
        if (children is null)
        {
            yield return value;
            yield break;
        }

        foreach (var child in children)
            foreach (var leaf in Leaves(child, analysis))
                yield return leaf;
    }

    public static bool Reaches(AstNode value, AstNode node)
    {
        if (ReferenceEquals(value, node))
            return true;
        if (ResultChildren(value) is not { } children)
            return false;

        foreach (var child in children)
            if (Reaches(child, node))
                return true;
        return false;
    }

    internal static IEnumerable<AstNode>? ResultChildren(AstNode value, ModuleAnalysis? analysis = null) => value switch
    {
        ExprStatement statement => [statement.Expression],
        IfExpr conditional => [conditional.ThenBranch, conditional.ElseBranch],
        MatchExpr match => ArmBodies(match, analysis),
        TableExpr table => RowResults(table, analysis),
        Block { TrailingExpr: { } trailing } => [trailing],
        Block => [],
        _ => null,
    };

    private static IEnumerable<AstNode> ArmBodies(MatchExpr match, ModuleAnalysis? analysis)
    {
        if (analysis is not null)
        {
            foreach (var (arm, _) in MatchArmSubsumption.LiveArms(match, analysis))
                yield return arm.Body;
            yield break;
        }
        foreach (var arm in match.Arms)
            yield return arm.Body;
    }

    private static IEnumerable<AstNode> RowResults(TableExpr table, ModuleAnalysis? analysis)
    {
        if (analysis is not null)
        {
            foreach (var (row, _) in MatchArmSubsumption.LiveRows(table, analysis))
                yield return row.Result;
            yield break;
        }
        foreach (var row in table.Rows)
            yield return row.Result;
    }

    internal sealed record Result(AstNode Node, string Containers, AstNode? Branch, string Within)
    {
        public BoundType Whole(BoundType type, ModuleAnalysis analysis) => Wrap(type, Containers, analysis);

        public BoundType InBranch(BoundType type, ModuleAnalysis analysis) => Wrap(type, Within, analysis);

        private static readonly char[] Separator = ['/'];

        private static BoundType Wrap(BoundType type, string containers, ModuleAnalysis analysis)
        {
            var layers = containers.Split(Separator, System.StringSplitOptions.RemoveEmptyEntries);
            for (var i = layers.Length - 1; i >= 0; i--)
                type = analysis.BuiltInType(layers[i], [type], type.Type.Location);
            return type;
        }
    }

    public static IReadOnlyList<Result> Results(AstNode value)
    {
        var results = new List<Result>();
        Gather(value, "", null, "", results);
        return results;
    }

    public static IReadOnlyList<AstNode> OutermostBranches(AstNode value)
    {
        var branches = new List<AstNode>();
        foreach (var result in Results(value))
            if (result.Branch is { } branch && !branches.Any(seen => ReferenceEquals(seen, branch)))
                branches.Add(branch);
        return branches;
    }

    private static void Gather(AstNode value, string containers, AstNode? branch, string within, List<Result> into)
    {
        if (Branches(value))
        {
            var outermost = branch ?? (value is ExprStatement { Expression: var branching } ? branching : value);
            foreach (var leaf in Leaves(value))
                Gather(leaf, containers, outermost, branch is null ? "" : within, into);
            return;
        }
        var node = value is ExprStatement { Expression: var expression } ? expression : value;
        if (BranchesBelow(node))
        {
            if (node is SomeExpr some)
            {
                Gather(some.Value, containers + "Option/", branch, within + "Option/", into);
                return;
            }
            if (node is ListExpr literal)
            {
                foreach (var element in literal.Elements)
                    Gather(element, containers + "List/", branch, within + "List/", into);
                return;
            }
            if (ListBuilders.AddedTo(node) is var (receiver, added))
            {
                Gather(receiver, containers, branch, within, into);
                if (BranchesBelow(receiver))
                    Gather(added, containers + "List/", branch, within + "List/", into);
                return;
            }
            if (node is CallExpr { Arguments: [var repeated, _] } && ListBuilders.IsRepeat(node))
            {
                Gather(repeated, containers + "List/", branch, within + "List/", into);
                return;
            }
            if (ElementCallbackBody(node) is { } body)
            {
                Gather(body, containers + "List/", branch, within + "List/", into);
                return;
            }
        }
        into.Add(new Result(node, containers, branch, within));
    }

    public static bool BranchesBelow(AstNode node) => node switch
    {
        ExprStatement statement => BranchesBelow(statement.Expression),
        _ when Branches(node) => true,
        SomeExpr some => BranchesBelow(some.Value),
        ListExpr list => list.Elements.Any(BranchesBelow),
        _ when ListBuilders.AddedTo(node) is var (receiver, item) => BranchesBelow(receiver) || BranchesBelow(item),
        CallExpr { Arguments: [var repeated, _] } when ListBuilders.IsRepeat(node) => BranchesBelow(repeated),
        _ when ElementCallbackBody(node) is { } body => BranchesBelow(body),
        _ => false,
    };

    public static AstNode? ElementCallbackBody(AstNode node)
    {
        var member = node is CallExpr { Target: var target }
            ? target switch
            {
                MemberAccessExpr access => access.MemberName,
                QualifiedIdentifierExpr { Parts.Count: >= 2 } path => path.Parts[path.Parts.Count - 1],
                _ => null,
            }
            : null;
        return member is not null
            && IntrinsicMemberCalls.IsReserved(member)
            && IntrinsicCallSignatures.CollectionOperation(member) is
                { ResultKind: CollectionResultKind.LambdaList, ResultArgumentIndex: var index }
            && node is CallExpr call
            && index >= 0 && index < call.Arguments.Count
            && call.Arguments[index] is LambdaExpr { Body: var body }
                ? body
                : null;
    }
}
