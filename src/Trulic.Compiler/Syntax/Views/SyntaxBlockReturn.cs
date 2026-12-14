using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.Syntax.Views;

/// <summary>Return-value semantics of a <see cref="BlockSyntax"/>: which trailing expressions return a value
/// and which statement-shaped matches forward return values through their arms.</summary>
public static class SyntaxBlockReturn
{
    public static bool TrailingExpressionReturns(BlockSyntax block) =>
        block.TrailingExpr is not null &&
        !(block.TrailingExpr is MatchExpressionSyntax match && IsStatementShaped(match));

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
                case IfStatementSyntax ifStatement:
                    CollectFromIf(ifStatement, arms, lets, results);
                    break;
                case ExpressionStatementSyntax { Expression: MatchExpressionSyntax wrappedMatch }:
                    CollectFromStatementMatch(wrappedMatch, arms, lets, results);
                    break;
            }
        }

        if (TrailingExpressionReturns(block))
            results.Add(new ReturnedExpression(block.TrailingExpr!, [.. arms], [.. lets]));
        else if (block.TrailingExpr is MatchExpressionSyntax trailingMatch)
            CollectFromStatementMatch(trailingMatch, arms, lets, results);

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
