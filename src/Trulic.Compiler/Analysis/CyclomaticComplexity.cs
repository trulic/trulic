using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

public static class CyclomaticComplexity
{
    internal static int Of(CheckOwner owner, ModuleAnalysis analysis)
    {
        if (!owner.Evaluates) return 1;
        return 1 + (owner.Body is null ? 0 : ComputeNodeComplexity(owner.Body, analysis))
            + owner.Checks.Sum(check => OfCheck(check, analysis));
    }

    internal static int Of(Hir.BoundCheckOwner owner, ModuleAnalysis analysis)
    {
        if (!owner.Evaluates) return 1;
        return 1 + (owner.Body is null ? 0 : ComputeNodeComplexity(owner.Body.Syntax, analysis))
            + owner.Checks.Sum(check => OfCheck((CheckClause)check.Syntax, analysis));
    }

    internal static int OfCheck(CheckClause check, ModuleAnalysis analysis) =>
        OfCondition(check.Condition, analysis) + ComputeNodeComplexity(check.RejectsExpr, analysis);

    internal static int OfCondition(AstNode condition, ModuleAnalysis analysis) =>
        1 + CountBranchingInCondition(condition, analysis);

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
                var liveRows = MatchArmSubsumption.LiveRows(table, analysis);
                int tc = liveRows.Count > 0 ? liveRows.Count - 1 : 0;
                foreach (var input in table.InputVars)
                    tc += ComputeNodeComplexity(input, analysis);
                foreach (var (row, _) in liveRows)
                    tc += ComputeNodeComplexity(row.Result, analysis);
                return tc;

            default:
                int c = 0;
                foreach (var child in AstWalk.EvaluatedChildren(node))
                    c += ComputeNodeComplexity(child, analysis);
                return c;
        }
    }

    private static int CountBranchingInCondition(AstNode condition, ModuleAnalysis analysis)
    {
        if (condition is BinaryExpr bin
            && (bin.Operator == "&&" || bin.Operator == "||"))
        {
            return 1
                + CountBranchingInCondition(bin.Left, analysis)
                + CountBranchingInCondition(bin.Right, analysis);
        }
        return ComputeNodeComplexity(condition, analysis);
    }
}
