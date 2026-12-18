using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal static class ResultFlow
{
    public static bool Branches(SyntaxView value) => value switch
    {
        ParenthesizedExpressionSyntax { Expression: { } expr } => Branches(expr),
        ExpressionStatementSyntax { Expression: { } expr } => Branches(expr),
        TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax or BlockSyntax => true,
        _ => false,
    };

    internal static IEnumerable<BoundExpr> Leaves(BoundExpr value)
    {
        var unwrapped = HirBinder.Unwrap(value);
        switch (unwrapped)
        {
            case BoundConditional conditional:
                foreach (var leaf in Leaves(conditional.Then)) yield return leaf;
                foreach (var leaf in Leaves(conditional.Else)) yield return leaf;
                yield break;
            case BoundMatch match:
                foreach (var arm in match.Arms)
                    foreach (var leaf in Leaves(arm.Body))
                        yield return leaf;
                yield break;
            case BoundTable table:
                foreach (var row in table.Rows)
                    foreach (var leaf in Leaves(row.Result))
                        yield return leaf;
                yield break;
            case BoundBlock { Form: BoundBlockForm.Statement }:
                yield return unwrapped;
                yield break;
            case BoundBlock block:
                if (block.Result is { } result)
                    foreach (var leaf in Leaves(result))
                        yield return leaf;
                yield break;
            default:
                yield return unwrapped;
                yield break;
        }
    }

    public static IEnumerable<SyntaxView> Leaves(SyntaxView value) => Leaves(value, null);

    public static IEnumerable<SyntaxView> LiveLeaves(SyntaxView value, ModuleAnalysis analysis) => Leaves(value, analysis);

    private static IEnumerable<SyntaxView> Leaves(SyntaxView value, ModuleAnalysis? analysis)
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

    public static bool Reaches(SyntaxView value, SyntaxView node)
    {
        if (value.Equals(node))
            return true;
        if (ResultChildren(value) is not { } children)
            return false;

        foreach (var child in children)
            if (Reaches(child, node))
                return true;
        return false;
    }

    internal static IEnumerable<SyntaxView>? ResultChildren(SyntaxView value, ModuleAnalysis? analysis = null) => value switch
    {
        ParenthesizedExpressionSyntax { Expression: { } expr } => [expr],
        ExpressionStatementSyntax { Expression: { } expr } => [expr],
        TernaryExpressionSyntax conditional => IfBranches(conditional),
        MatchExpressionSyntax match => ArmBodies(match, analysis),
        TableExpressionSyntax table => RowResults(table, analysis),
        BlockSyntax block when SyntaxBlockReturn.IsLambdaBody(block) => SyntaxBlockReturn.LambdaResults(block),
        BlockSyntax => [],
        _ => null,
    };

    private static IEnumerable<SyntaxView> IfBranches(TernaryExpressionSyntax conditional)
    {
        if (conditional.ThenBranch is { } thenBranch)
            yield return thenBranch;
        if (conditional.ElseBranch is { } elseBranch)
            yield return elseBranch;
    }

    private static IEnumerable<SyntaxView> ArmBodies(MatchExpressionSyntax match, ModuleAnalysis? analysis)
    {
        if (analysis is not null)
        {
            foreach (var (arm, _) in MatchArmSubsumption.LiveArms(match, analysis))
                if (arm.Body is { } liveBody)
                    yield return liveBody;
            yield break;
        }
        foreach (var arm in match.Arms)
            if (arm.Body is { } body)
                yield return body;
    }

    private static IEnumerable<SyntaxView> RowResults(TableExpressionSyntax table, ModuleAnalysis? analysis)
    {
        if (analysis is not null)
        {
            foreach (var (row, _) in MatchArmSubsumption.LiveRows(table, analysis))
                if (row.Result is { } liveResult)
                    yield return liveResult;
            yield break;
        }
        foreach (var row in table.Rows)
            if (row.Result is { } result)
                yield return result;
    }

    internal sealed record Result(SyntaxView Node, string Containers, SyntaxView? Branch, string Within)
    {
        public BoundType Whole(BoundType type, ModuleAnalysis analysis) => Wrap(type, Containers, analysis);

        public BoundType InBranch(BoundType type, ModuleAnalysis analysis) => Wrap(type, Within, analysis);

        private static readonly char[] Separator = ['/'];

        private static BoundType Wrap(BoundType type, string containers, ModuleAnalysis analysis)
        {
            var layers = containers.Split(Separator, System.StringSplitOptions.RemoveEmptyEntries);
            for (var i = layers.Length - 1; i >= 0; i--)
                type = analysis.BuiltInType(layers[i], [type], type.Location);
            return type;
        }
    }

    public static IReadOnlyList<Result> Results(SyntaxView value)
    {
        var results = new List<Result>();
        Gather(value, "", null, "", results);
        return results;
    }

    public static IReadOnlyList<SyntaxView> OutermostBranches(SyntaxView value)
    {
        var branches = new List<SyntaxView>();
        foreach (var result in Results(value))
            if (result.Branch is { } branch && !branches.Any(seen => seen.Equals(branch)))
                branches.Add(branch);
        return branches;
    }

    private static void Gather(SyntaxView value, string containers, SyntaxView? branch, string within, List<Result> into)
    {
        var unwrapped = Unwrap(value);
        if (Branches(unwrapped))
        {
            var outermost = branch ?? unwrapped;
            foreach (var leaf in Leaves(unwrapped))
                Gather(leaf, containers, outermost, branch is null ? "" : within, into);
            return;
        }
        var node = unwrapped;
        if (BranchesBelow(node))
        {
            if (node is SomeExpressionSyntax { Value: { } someVal })
            {
                Gather(someVal, containers + "Option/", branch, within + "Option/", into);
                return;
            }
            if (node is ListExpressionSyntax literal)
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
            if (node is CallExpressionSyntax { Arguments: [var repeated, _] } && ListBuilders.IsRepeat(node))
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

    public static bool BranchesBelow(SyntaxView node) => node switch
    {
        ParenthesizedExpressionSyntax { Expression: { } expr } => BranchesBelow(expr),
        ExpressionStatementSyntax { Expression: { } expr } => BranchesBelow(expr),
        _ when Branches(node) => true,
        SomeExpressionSyntax { Value: { } val } => BranchesBelow(val),
        ListExpressionSyntax list => list.Elements.Any(BranchesBelow),
        _ when ListBuilders.AddedTo(node) is var (receiver, item) => BranchesBelow(receiver) || BranchesBelow(item),
        CallExpressionSyntax { Arguments: [var repeated, _] } when ListBuilders.IsRepeat(node) => BranchesBelow(repeated),
        _ when ElementCallbackBody(node) is { } body => BranchesBelow(body),
        _ => false,
    };

    public static SyntaxView? ElementCallbackBody(SyntaxView node)
    {
        var member = node is CallExpressionSyntax { Target: var target }
            ? target switch
            {
                MemberAccessExpressionSyntax access => access.MemberName,
                QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path => path.Parts[path.Parts.Count - 1],
                _ => null,
            }
            : null;
        return member is not null
            && IntrinsicMemberCalls.IsReserved(member)
            && IntrinsicCallSignatures.CollectionOperation(member) is
                { ResultKind: CollectionResultKind.LambdaList, ResultArgumentIndex: var index }
            && node is CallExpressionSyntax call
            && index >= 0 && index < call.Arguments.Count
            && call.Arguments[index] is LambdaExpressionSyntax { Body: { } body }
                ? body
                : null;
    }

    private static SyntaxView Unwrap(SyntaxView value)
    {
        while (true)
        {
            if (value is ExpressionStatementSyntax { Expression: { } expr })
                value = expr;
            else if (value is ParenthesizedExpressionSyntax { Expression: { } paren })
                value = paren;
            else
                return value;
        }
    }
}
