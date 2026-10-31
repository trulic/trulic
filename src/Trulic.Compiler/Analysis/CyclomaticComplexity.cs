using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Computes Trulic Cyclomatic Complexity (TCC), a reported figure.
/// </summary>
public static class CyclomaticComplexity
{
    /// <summary>
    /// Computes TCC for a function body.
    /// Start TCC = 1, +1 for each if/else-if (statement or expression form),
    /// +1 for each &amp;&amp;/|| in conditions, +(arms-1) for match expressions.
    /// Table expressions do NOT add to TCC.
    /// <para>
    /// The walk descends through <see cref="AstWalk.EvaluatedChildren"/>, so
    /// every evaluated position counts, including a <c>LambdaExpr</c> body
    /// (#659), and no pattern position does. It is kept in lockstep with
    /// <see cref="BranchSites"/> (invariant test
    /// <c>Site_Count_Aligns_With_ComputeTCC</c>).
    /// </para>
    /// </summary>
    public static int ComputeTCC(FunctionDecl func)
    {
        if (func.Body is null) return 1;
        return 1 + ComputeNodeComplexity(func.Body);
    }

    /// <summary>
    /// The counting walk. It classifies the decision points and leaves every
    /// other node, <c>table</c> included, to <see cref="AstWalk.EvaluatedChildren"/>.
    /// </summary>
    private static int ComputeNodeComplexity(AstNode node)
    {
        switch (node)
        {
            case IfStatement ifStmt:
                return 1
                    + CountBranchingInCondition(ifStmt.Condition)
                    + ComputeNodeComplexity(ifStmt.ThenBlock)
                    + (ifStmt.ElseBlock is null ? 0 : ComputeNodeComplexity(ifStmt.ElseBlock));

            case IfExpr ifExpr:
                return 1
                    + CountBranchingInCondition(ifExpr.Condition)
                    + ComputeNodeComplexity(ifExpr.ThenBranch)
                    + ComputeNodeComplexity(ifExpr.ElseBranch);

            case MatchExpr matchExpr:
                // Count only the arms codegen emits (#377): a statically-dead arm
                // is dropped by the emitter, so it is no path of the program.
                var liveArms = MatchArmSubsumption.LiveArms(matchExpr);
                int mc = liveArms.Count > 0 ? liveArms.Count - 1 : 0;
                mc += ComputeNodeComplexity(matchExpr.Subject);
                foreach (var (arm, _) in liveArms)
                {
                    if (arm.Guard is not null)
                        mc += 1 + CountBranchingInCondition(arm.Guard);
                    mc += ComputeNodeComplexity(arm.Body);
                }
                return mc;

            default:
                // A bare `&&` / `||` outside a condition adds nothing; a call's
                // arguments count, its callee's body does not (#42 grilling Q5).
                int c = 0;
                foreach (var child in AstWalk.EvaluatedChildren(node))
                    c += ComputeNodeComplexity(child);
                return c;
        }
    }

    /// <summary>
    /// Counts branching constructs reachable from an <c>if</c> condition
    /// or match arm guard: each <c>&amp;&amp;</c>/<c>||</c> adds 1, and any
    /// nested branching expressions (match, if-expression, etc.) inside
    /// non-boolean operands contribute via <see cref="ComputeNodeComplexity"/>.
    /// </summary>
    private static int CountBranchingInCondition(AstNode condition)
    {
        if (condition is BinaryExpr bin
            && (bin.Operator == "&&" || bin.Operator == "||"))
        {
            return 1
                + CountBranchingInCondition(bin.Left)
                + CountBranchingInCondition(bin.Right);
        }
        // Non-logical condition — walk it with the general node walker so
        // nested match / if-expression / table inside `if (f(match x …))`
        // still contributes to TCC.
        return ComputeNodeComplexity(condition);
    }
}
