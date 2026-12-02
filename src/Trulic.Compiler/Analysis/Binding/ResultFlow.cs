using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The result-flow walk: the expressions a value's result is one of. A value
/// that branches — an <c>if</c>, a <c>match</c>, a <c>table</c>, a block with
/// a trailing expression — produces whichever of its results the path takes,
/// and the emitter lowers each result where the value stands, so a consumer
/// that types a value by the slot it fills types each result by that slot.
/// One shared walk, so a node kind that gains a result position reaches every
/// slot consumer at once (docs/agents/compiler.md, "Expression binder").
/// </summary>
internal static class ResultFlow
{
    /// <summary>Whether a value branches: its result is one of several
    /// leaves rather than the value itself, through the <c>ExprStatement</c>
    /// an arm body is stored in. A consumer that types a value by its slot
    /// asks this and then types each of <see cref="Leaves"/>.</summary>
    public static bool Branches(AstNode value) => value switch
    {
        ExprStatement statement => Branches(statement.Expression),
        IfExpr or MatchExpr or TableExpr or Block => true,
        _ => false,
    };

    /// <summary>
    /// Every leaf a value's result flows from: each branch of an <c>if</c>,
    /// each arm body of a <c>match</c>, each row result of a <c>table</c>, the
    /// trailing expression of a block, through the <c>ExprStatement</c> an
    /// arm body is stored in, so no leaf is an <c>ExprStatement</c>. A value
    /// that does not branch is its own leaf; a block with no trailing
    /// expression has none.
    /// </summary>
    public static IEnumerable<AstNode> Leaves(AstNode value) => Leaves(value, null);

    /// <summary>Result leaves of arms and rows the emitter can reach.</summary>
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

    /// <summary>Whether <paramref name="node"/> lies on the walk from
    /// <paramref name="value"/> to its result leaves.</summary>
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

    /// <summary>A result of a value read through its branches and the
    /// builders that hold them: the node, the containers it sits in from the
    /// value, outermost first (<c>Option/List/</c>), the outermost branch it
    /// is one of (null for a value with no branch above it), and the
    /// containers it sits in below that branch.</summary>
    internal sealed record Result(AstNode Node, string Containers, AstNode? Branch, string Within)
    {
        /// <summary>A type of the result inside the containers it sits in
        /// from the value (<see cref="Containers"/>), so two results at
        /// different depths compare as the values they are: <c>a</c> inside a
        /// <c>Some</c> is an <c>Option&lt;A&gt;</c> beside an
        /// <c>Option&lt;B&gt;</c> variable.</summary>
        public BoundType Whole(BoundType type, ModuleAnalysis analysis) => Wrap(type, Containers, analysis);

        /// <summary>A type of the result inside the containers it sits in
        /// below its branch (<see cref="Within"/>).</summary>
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

    /// <summary>
    /// The results of <paramref name="value"/>: through each branch, and
    /// through a <c>Some</c>, a list builder (<see cref="ListBuilders"/>) or a
    /// <c>map</c> callback by their syntax, wherever a branch lies below. A
    /// value with no branch below it is its own result. A reader types each
    /// from the table.
    /// </summary>
    public static IReadOnlyList<Result> Results(AstNode value)
    {
        var results = new List<Result>();
        Gather(value, "", null, "", results);
        return results;
    }

    /// <summary>The outermost branches below <paramref name="value"/>, as
    /// <see cref="Results"/> reaches them: the value itself when it branches,
    /// else the branches a <c>Some</c>, a list builder or a <c>map</c>
    /// callback holds.</summary>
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
            // An added item is the receiver's element, which types it,
            // unless the receiver itself branches below.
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

    /// <summary>Whether a result of the value branches beneath a <c>Some</c>
    /// or a list builder, where the value as a whole types as nothing.</summary>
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

    /// <summary>The body of the callback that gives every element of the
    /// list a call returns, as the intrinsic contract states it
    /// (<see cref="CollectionResultKind.LambdaList"/>: <c>map</c>), so the
    /// emitter lands each of its results at the element; else null.</summary>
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
