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
    /// whose ordered arm tests drive control flow
    /// themselves (each arm block's own trailing expression returns instead).
    /// </summary>
    public static bool TrailingExpressionReturns(Block block) =>
        block.TrailingExpr is not null &&
        !(block.TrailingExpr is MatchExpr match && IsStatementShaped(match));

    /// <summary>
    /// A match is statement-shaped when any arm body is a STATEMENT — such
    /// arms cannot produce one expression value, so the match lowers to
    /// ordered statement tests and its arm bodies become independent control flow.
    /// <para>
    /// The set is the complete statement enumeration of the AST
    /// (<c>Statements.cs</c>) minus <see cref="ExprStatement"/>, which is
    /// transparent — it wraps an expression and stays expression-emittable.
    /// A list short of a statement kind classifies a
    /// TRAILING match whose arms are all that kind as
    /// expression-shaped, and <c>EmitBlock</c> emits an expression over them —
    /// at which point <c>ExpressionEmitter.Emit</c> throws
    /// "cannot lower IfStatement as a C# expression" and codegen dies on a
    /// program that passed analysis. A mid-block statement match is
    /// unaffected, because <c>EmitStatement</c> routes an
    /// <c>ExprStatement(MatchExpr)</c> to the statement lowering regardless of
    /// this predicate — which is why the defect only surfaces in trailing
    /// position.
    /// </para>
    /// <para>
    /// <see cref="ReturnedExpressions"/> agrees with this classification by
    /// construction: it descends the same arm-body kinds and yields nothing
    /// for a <c>let</c> / <c>emit</c> / <c>return</c> / <c>reject</c> arm,
    /// none of which produces a value for the enclosing position.
    /// </para>
    /// <para>
    /// An arm that is itself a bare statement-shaped <c>match</c> counts as a
    /// statement arm (#1355): the statement lowering takes it as a statement,
    /// so a trailing match whose arms are all such matches is a statement too,
    /// not a value the expression lowering cannot spell.
    /// </para>
    /// </summary>
    public static bool IsStatementShaped(MatchExpr match) =>
        match.Arms.Any(a => a.Body is Block
            or ReturnStatement or RejectStatement or IfStatement or LetStatement or EmitStatement
            || a.Body is ExprStatement { Expression: MatchExpr nested } && IsStatementShaped(nested));

    /// <summary>One expression a block RETURNS, with the path crossed to reach
    /// it: the match arms whose bodies were descended through, each with its
    /// match (their binders rebind names, and over the handling form a bare
    /// binding is the match's to decide), and the <c>let</c> names of the
    /// blocks crossed. Consumers that resolve names must treat the crossed
    /// names as rebound.</summary>
    public readonly record struct ReturnedExpression(
        AstNode Expr,
        IReadOnlyList<CrossedArm> ArmsCrossed,
        IReadOnlyList<string> LetsCrossed);

    /// <summary>A match arm a returned expression sits under, with its match.</summary>
    public readonly record struct CrossedArm(MatchExpr Match, MatchArm Arm);

    /// <summary>
    /// Every EXPRESSION this block returns — the full enumeration behind
    /// <see cref="TrailingExpressionReturns"/>, in exact parity with the
    /// emitter's block lowering:
    /// <list type="bullet">
    ///   <item>the block's own trailing expression, when it returns
    ///   (<c>EmitBlock</c> wraps it in <c>return …;</c>);</item>
    ///   <item>a statement-shaped trailing match's arm bodies — its arms drive
    ///   control flow themselves, so each arm BLOCK returns through this same
    ///   enumeration (<c>EmitMatchStatement</c> → <c>EmitArmBody</c> →
    ///   <c>EmitBlock</c>);</item>
    ///   <item>an <c>if</c> STATEMENT's branch blocks — <c>EmitStatement</c>
    ///   lowers each via <c>EmitBlock</c>, so a branch's trailing expression is
    ///   an early <c>return</c>;</item>
    ///   <item>any statement-position match (bare or
    ///   <c>ExprStatement</c>-wrapped, trailing or mid-block) — routed through
    ///   the switch-statement lowering, whose Block / if-statement / nested
    ///   match arm bodies recurse. A bare-EXPRESSION arm body in statement
    ///   position is emitted as an expression statement (no <c>return</c>) and
    ///   is deliberately NOT yielded.</item>
    /// </list>
    /// Explicit <c>return</c> / <c>reject</c> statements are not part of this
    /// enumeration — they are ordinary statements every consumer already walks.
    /// The single owner of "which expressions does a block return"; extending
    /// the emitter's block lowering means extending this enumeration in the
    /// same change.
    /// </summary>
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
            // Let names accumulate in order, so a branch BEFORE a `let` does
            // not see it as rebound while everything after it does.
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
                    // ReturnStatement / RejectStatement arm bodies are ordinary
                    // statements consumers already walk; a bare-expression arm
                    // body in statement position does not return.
            }
            arms.RemoveAt(arms.Count - 1);
        }
    }
}
