using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.Syntax.Views;

/// <summary>Return-value semantics of a <see cref="BlockSyntax"/>: which expressions are returned through
/// explicit <c>return</c> statements, including inside <c>if</c> branches and statement-shaped <c>match</c> arms.</summary>
public static class SyntaxBlockReturn
{
    /// <summary>Whether <paramref name="node"/> is the statement block of a lambda, <c>x =&gt; { … }</c>, whose value
    /// is what its <c>return</c> statements give.</summary>
    public static bool IsLambdaBody(SyntaxView? node) =>
        node is BlockSyntax { Node.Parent.Kind: Tree.SyntaxKind.LambdaExpression };

    /// <summary>The values a lambda body gives: the expression itself, or the returned values of a block body.</summary>
    public static IEnumerable<SyntaxView> LambdaResults(SyntaxView body) =>
        body is BlockSyntax block && IsLambdaBody(block)
            ? ReturnedExpressions(block).Select(returned => returned.Expr)
            : [body];

    public static bool IsStatementShaped(MatchExpressionSyntax match) =>
        match.Arms.Any(a => a.Body is BlockSyntax
            or ReturnStatementSyntax or RejectStatementSyntax or IfStatementSyntax or LetStatementSyntax or EmitStatementSyntax
            || a.Body is ExpressionStatementSyntax { Expression: MatchExpressionSyntax nested } && IsStatementShaped(nested));

    public readonly record struct ReturnedExpression(
        SyntaxView Expr,
        IReadOnlyList<CrossedArm> ArmsCrossed,
        IReadOnlyList<string> LetsCrossed);

    public readonly record struct CrossedArm(MatchExpressionSyntax Match, MatchArmSyntax Arm);

    public static IEnumerable<ReturnedExpression> ReturnedExpressions(BlockSyntax block)
    {
        var results = new List<ReturnedExpression>();
        CollectFromBlock(block, [], [], results);
        return results;
    }

    private static void CollectFromBlock(
        BlockSyntax block, List<CrossedArm> arms, List<string> lets, List<ReturnedExpression> results)
    {
        var letCountBefore = lets.Count;
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case LetStatementSyntax { Name: { } name }:
                    lets.Add(name);
                    break;
                case ReturnStatementSyntax { Value: { } value }:
                    results.Add(new ReturnedExpression(value, [.. arms], [.. lets]));
                    break;
                case IfStatementSyntax ifStatement:
                    CollectFromIf(ifStatement, arms, lets, results);
                    break;
                case ExpressionStatementSyntax { Expression: MatchExpressionSyntax wrappedMatch }:
                    CollectFromStatementMatch(wrappedMatch, arms, lets, results);
                    break;
            }
        }

        lets.RemoveRange(letCountBefore, lets.Count - letCountBefore);
    }

    private static void CollectFromIf(
        IfStatementSyntax ifStatement, List<CrossedArm> arms, List<string> lets, List<ReturnedExpression> results)
    {
        if (ifStatement.ThenBlock is { } thenBlock)
            CollectFromBlock(thenBlock, arms, lets, results);
        if (ifStatement.ElseBlock is { } elseBlock)
            CollectFromBlock(elseBlock, arms, lets, results);
        else if (ifStatement.ElseIf is { } elseIf)
            CollectFromIf(elseIf, arms, lets, results);
    }

    private static void CollectFromStatementMatch(
        MatchExpressionSyntax match, List<CrossedArm> arms, List<string> lets, List<ReturnedExpression> results)
    {
        foreach (var arm in match.Arms)
        {
            arms.Add(new CrossedArm(match, arm));
            switch (arm.Body)
            {
                case BlockSyntax armBlock:
                    CollectFromBlock(armBlock, arms, lets, results);
                    break;
                case ReturnStatementSyntax { Value: { } value }:
                    results.Add(new ReturnedExpression(value, [.. arms], [.. lets]));
                    break;
                case IfStatementSyntax armIf:
                    CollectFromIf(armIf, arms, lets, results);
                    break;
                case ExpressionStatementSyntax { Expression: MatchExpressionSyntax nestedWrapped }:
                    CollectFromStatementMatch(nestedWrapped, arms, lets, results);
                    break;
            }
            arms.RemoveAt(arms.Count - 1);
        }
    }
}
