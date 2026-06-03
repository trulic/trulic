namespace Trulic.Compiler.Ast;

/// <summary>
/// The shared answer to "which expressions does a block return?" — consumed by
/// both the C# emitter (which emits the <c>return</c> statements) and the taint
/// analyzer (which checks those expressions as declassification return paths,
/// TRULIC2046). Keeping the rule in one place means codegen and analysis cannot
/// drift apart.
/// </summary>
public static class BlockReturnSemantics
{
    /// <summary>
    /// Whether a block's trailing expression is emitted as <c>return ...;</c>.
    /// Every trailing expression returns, except a statement-shaped match —
    /// that lowers to a switch statement whose arms drive control flow
    /// themselves (each arm block's own trailing expression returns instead).
    /// </summary>
    public static bool TrailingExpressionReturns(Block block) =>
        block.TrailingExpr is not null &&
        !(block.TrailingExpr is MatchExpr match && IsStatementShaped(match));

    /// <summary>
    /// A match is statement-shaped when any arm body is a block or a
    /// <c>return</c>/<c>reject</c> statement — such arms cannot appear in a
    /// C# switch expression, so the match lowers to a switch statement and
    /// its arm blocks become independent control flow.
    /// </summary>
    public static bool IsStatementShaped(MatchExpr match) =>
        match.Arms.Any(a => a.Body is Block or ReturnStatement or RejectStatement);
}
