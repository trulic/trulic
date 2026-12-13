using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public enum BranchKind
{
    If,

    AndOperator,

    OrOperator,

    MatchArm,

    MatchGuard,

    TableRow,
}

public sealed record BranchSite(int Id, BranchKind Kind, SourceLocation Location);

public static class BranchSites
{
    internal static IEnumerable<BranchSite> Enumerate(FunctionDecl func, ModuleAnalysis analysis)
    {
        if (func.Body is null) yield break;

        var collected = new List<BranchSite>();
        CollectFromNode(func.Body, collected, analysis);

        for (int i = 0; i < collected.Count; i++)
        {
            yield return collected[i] with { Id = i };
        }
    }

    private static void CollectFromNode(AstNode node, List<BranchSite> sites, ModuleAnalysis analysis)
    {
        switch (node)
        {
            case IfStatement ifStmt:
                sites.Add(new BranchSite(0, BranchKind.If, ifStmt.Location));
                CollectFromCondition(ifStmt.Condition, sites, analysis);
                CollectFromNode(ifStmt.ThenBlock, sites, analysis);
                if (ifStmt.ElseBlock is not null)
                    CollectFromNode(ifStmt.ElseBlock, sites, analysis);
                break;

            case IfExpr ifExpr:
                sites.Add(new BranchSite(0, BranchKind.If, ifExpr.Location));
                CollectFromCondition(ifExpr.Condition, sites, analysis);
                CollectFromNode(ifExpr.ThenBranch, sites, analysis);
                CollectFromNode(ifExpr.ElseBranch, sites, analysis);
                break;

            case MatchExpr matchExpr:
                var liveArms = MatchArmSubsumption.LiveArms(matchExpr, analysis);
                for (int i = 0; i < liveArms.Count - 1; i++)
                {
                    sites.Add(new BranchSite(0, BranchKind.MatchArm, matchExpr.Location));
                }
                CollectFromNode(matchExpr.Subject, sites, analysis);
                foreach (var (arm, _) in liveArms)
                {
                    if (arm.Guard is not null)
                    {
                        sites.Add(new BranchSite(0, BranchKind.MatchGuard, arm.Location));
                        CollectFromCondition(arm.Guard, sites, analysis);
                    }
                    CollectFromNode(arm.Body, sites, analysis);
                }
                break;

            case TableExpr table:
                foreach (var iv in table.InputVars)
                    CollectFromNode(iv, sites, analysis);
                foreach (var (row, _) in MatchArmSubsumption.LiveRows(table, analysis))
                {
                    sites.Add(new BranchSite(0, BranchKind.TableRow, row.Location));
                    CollectFromNode(row.Result, sites, analysis);
                }
                break;

            default:
                // Every other node introduces no site of its own.
                foreach (var child in AstWalk.EvaluatedChildren(node))
                    CollectFromNode(child, sites, analysis);
                break;
        }
    }

    private static void CollectFromCondition(
        AstNode condition, List<BranchSite> sites, ModuleAnalysis analysis)
    {
        if (condition is BinaryExpr bin
            && (bin.Operator == "&&" || bin.Operator == "||"))
        {
            sites.Add(new BranchSite(
                0,
                bin.Operator == "&&" ? BranchKind.AndOperator : BranchKind.OrOperator,
                bin.Location));
            CollectFromCondition(bin.Left, sites, analysis);
            CollectFromCondition(bin.Right, sites, analysis);
            return;
        }

        CollectFromNode(condition, sites, analysis);
    }
}
