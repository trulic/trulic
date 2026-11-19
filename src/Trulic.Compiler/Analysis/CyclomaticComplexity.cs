using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Cyclomatic complexity (CC), strict McCabe over Trulic source: a property
/// of the text, which no obligation scales with (#302: every outcome is owed
/// a row instead).
/// </summary>
public static class CyclomaticComplexity
{
    /// <summary>
    /// The cyclomatic complexity of a function, including its checks: 1, plus 1 for each
    /// <c>if</c> / <c>else if</c> (statement or expression form), each
    /// <c>when</c> guard and each <c>&amp;&amp;</c> / <c>||</c> in a condition
    /// or guard, plus (arms − 1) for each <c>match</c> and (rows − 1) for each
    /// <c>table</c> (language reference §6.6.2). An extern is 1.
    /// <para>
    /// The walk descends through <see cref="AstWalk.EvaluatedChildren"/>, so
    /// every evaluated position counts, including a <c>LambdaExpr</c> body
    /// (#659), and no pattern position does. An arm or a row the emitter
    /// drops does not count, which only the rewritten tree tells for an arm
    /// after a Boolean pair or a numeric cover
    /// (<see cref="DocOutcomeOwners.Complexities"/>). A dead outcome still counts:
    /// CC is the text's, and TRULIC3022 is that outcome's diagnostic. Its body contribution is
    /// kept in lockstep with <see cref="BranchSites"/> (invariant test
    /// <c>Site_Count_Aligns_With_CyclomaticComplexity</c>:
    /// <c>cc == 1 + nonTableSites + tableRowSites − tables</c>).
    /// </para>
    /// </summary>
    internal static int Of(FunctionDecl func, ModuleAnalysis analysis)
    {
        if (func.Body is null) return 1;
        return 1 + ComputeNodeComplexity(func.Body, analysis)
            + func.Checks.Sum(check => OfCheck(check, analysis));
    }

    internal static int OfCheck(CheckClause check, ModuleAnalysis analysis) =>
        OfCondition(check.Condition, analysis) + ComputeNodeComplexity(check.RejectsExpr, analysis);

    internal static int OfCondition(AstNode condition, ModuleAnalysis analysis) =>
        1 + CountBranchingInCondition(condition, analysis);

    /// <summary>
    /// The counting walk. It classifies the decision points and leaves every
    /// other node to <see cref="AstWalk.EvaluatedChildren"/>.
    /// </summary>
    internal static int ComputeNodeComplexity(AstNode node, ModuleAnalysis analysis)
    {
        switch (node)
        {
            case IfStatement ifStmt:
                return 1
                    + CountBranchingInCondition(ifStmt.Condition, analysis)
                    + ComputeNodeComplexity(ifStmt.ThenBlock, analysis)
                    + (ifStmt.ElseBlock is null ? 0 : ComputeNodeComplexity(ifStmt.ElseBlock, analysis));

            case IfExpr ifExpr:
                return 1
                    + CountBranchingInCondition(ifExpr.Condition, analysis)
                    + ComputeNodeComplexity(ifExpr.ThenBranch, analysis)
                    + ComputeNodeComplexity(ifExpr.ElseBranch, analysis);

            case MatchExpr matchExpr:
                // Count only the arms codegen emits (#377): a statically-dead arm
                // is dropped by the emitter, so it is no path of the program.
                var liveArms = MatchArmSubsumption.LiveArms(matchExpr, analysis);
                int mc = liveArms.Count > 0 ? liveArms.Count - 1 : 0;
                mc += ComputeNodeComplexity(matchExpr.Subject, analysis);
                foreach (var (arm, _) in liveArms)
                {
                    if (arm.Guard is not null)
                        mc += 1 + CountBranchingInCondition(arm.Guard, analysis);
                    mc += ComputeNodeComplexity(arm.Body, analysis);
                }
                return mc;

            case TableExpr table:
                // A table of n live rows is an n-way decision, like a match of
                // n live arms: n − 1 beyond the first row. A row after the
                // closing row is dropped by the emitter (#377), so it is no
                // path of the program.
                var liveRows = MatchArmSubsumption.LiveRows(table, analysis);
                int tc = liveRows.Count > 0 ? liveRows.Count - 1 : 0;
                foreach (var input in table.InputVars)
                    tc += ComputeNodeComplexity(input, analysis);
                foreach (var (row, _) in liveRows)
                    tc += ComputeNodeComplexity(row.Result, analysis);
                return tc;

            default:
                // A bare `&&` / `||` outside a condition adds nothing; a call's
                // arguments count, its callee's body does not (#42 grilling Q5).
                int c = 0;
                foreach (var child in AstWalk.EvaluatedChildren(node))
                    c += ComputeNodeComplexity(child, analysis);
                return c;
        }
    }

    /// <summary>
    /// Counts branching constructs reachable from an <c>if</c> condition
    /// or match arm guard: each <c>&amp;&amp;</c>/<c>||</c> adds 1, and any
    /// nested branching expressions (match, if-expression, table) inside
    /// non-boolean operands contribute via <see cref="ComputeNodeComplexity"/>.
    /// </summary>
    private static int CountBranchingInCondition(AstNode condition, ModuleAnalysis analysis)
    {
        if (condition is BinaryExpr bin
            && (bin.Operator == "&&" || bin.Operator == "||"))
        {
            return 1
                + CountBranchingInCondition(bin.Left, analysis)
                + CountBranchingInCondition(bin.Right, analysis);
        }
        // Non-logical condition: walk it with the general node walker so a
        // nested match / if-expression / table inside `if (f(match x …))`
        // still counts.
        return ComputeNodeComplexity(condition, analysis);
    }
}
