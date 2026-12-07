namespace Trulic.Compiler.Ast;

public static class BlockReturnSemantics
{
    public static bool TrailingExpressionReturns(Block block) =>
        block.TrailingExpr is not null &&
        !(block.TrailingExpr is MatchExpr match && IsStatementShaped(match));

    public static bool IsStatementShaped(MatchExpr match) =>
        match.Arms.Any(a => a.Body is Block
            or ReturnStatement or RejectStatement or IfStatement or LetStatement or EmitStatement
            || a.Body is ExprStatement { Expression: MatchExpr nested } && IsStatementShaped(nested));

    public readonly record struct ReturnedExpression(
        AstNode Expr,
        IReadOnlyList<CrossedArm> ArmsCrossed,
        IReadOnlyList<string> LetsCrossed);

    public readonly record struct CrossedArm(MatchExpr Match, MatchArm Arm);

    public static IEnumerable<ReturnedExpression> ReturnedExpressions(Block block)
    {
        var results = new List<ReturnedExpression>();
        CollectFromBlock(block, [], [], results);
        return results;
    }

    private static void CollectFromBlock(
        Block block, List<CrossedArm> arms, List<string> lets, List<ReturnedExpression> results)
    {
        var letCountBefore = lets.Count;
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case LetStatement let:
                    lets.Add(let.Name);
                    break;
                case IfStatement ifStatement:
                    CollectFromBlock(ifStatement.ThenBlock, arms, lets, results);
                    if (ifStatement.ElseBlock is not null)
                        CollectFromBlock(ifStatement.ElseBlock, arms, lets, results);
                    break;
                case MatchExpr statementMatch:
                    CollectFromStatementMatch(statementMatch, arms, lets, results);
                    break;
                case ExprStatement { Expression: MatchExpr wrappedMatch }:
                    CollectFromStatementMatch(wrappedMatch, arms, lets, results);
                    break;
            }
        }

        if (TrailingExpressionReturns(block))
            results.Add(new ReturnedExpression(block.TrailingExpr!, [.. arms], [.. lets]));
        else if (block.TrailingExpr is MatchExpr trailingMatch)
            CollectFromStatementMatch(trailingMatch, arms, lets, results);

        lets.RemoveRange(letCountBefore, lets.Count - letCountBefore);
    }

    private static void CollectFromStatementMatch(
        MatchExpr match, List<CrossedArm> arms, List<string> lets, List<ReturnedExpression> results)
    {
        foreach (var arm in match.Arms)
        {
            arms.Add(new CrossedArm(match, arm));
            switch (arm.Body)
            {
                case Block armBlock:
                    CollectFromBlock(armBlock, arms, lets, results);
                    break;
                case IfStatement armIf:
                    CollectFromBlock(armIf.ThenBlock, arms, lets, results);
                    if (armIf.ElseBlock is not null)
                        CollectFromBlock(armIf.ElseBlock, arms, lets, results);
                    break;
                case MatchExpr nested:
                    CollectFromStatementMatch(nested, arms, lets, results);
                    break;
                case ExprStatement { Expression: MatchExpr nestedWrapped }:
                    CollectFromStatementMatch(nestedWrapped, arms, lets, results);
                    break;
            }
            arms.RemoveAt(arms.Count - 1);
        }
    }
}
