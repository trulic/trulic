using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// What kind of branch decision a <see cref="BranchSite"/> represents.
/// Mirrors the constructs <see cref="ComplexityAnalyzer.ComputeTCC"/>
/// counts so the two stay aligned by construction (see the
/// <c>Site_Count_Aligns_With_ComputeTCC</c> invariant test).
/// </summary>
public enum BranchKind
{
    /// <summary>An <c>if</c> or <c>else if</c> condition.</summary>
    If,

    /// <summary>An <c>&amp;&amp;</c> short-circuit operator in a condition.</summary>
    AndOperator,

    /// <summary>An <c>||</c> short-circuit operator in a condition.</summary>
    OrOperator,

    /// <summary>A <c>match</c> arm beyond the first.</summary>
    MatchArm,

    /// <summary>A <c>when</c>-clause guard on a match arm.</summary>
    MatchGuard,

    /// <summary>A row in a <c>table</c> expression — recorded on a separate axis.</summary>
    TableRow,
}

/// <summary>
/// One branch decision point within a function body. The <see cref="Id"/>
/// is assigned sequentially by AST traversal order — re-enumerating the
/// same AST yields the same IDs, so codegen and the runtime see the
/// same numbering across rebuilds.
/// </summary>
public sealed record BranchSite(int Id, BranchKind Kind, SourceLocation Location);

/// <summary>
/// Enumerator over the branch decision points of a function body.
/// Single source of truth used by both:
/// <list type="bullet">
///   <item><see cref="ComplexityAnalyzer"/> — to compute
///   <c>RequiredDistinctTraces</c> from the TCC-derived formula
///   (#42 was originally counting scenarios; the renamed obligation
///   counts distinct execution-trace fingerprints).</item>
///   <item>The emitter — to inject <c>ctx.RecordBranch(branchId, outcomeId)</c>
///   calls at exactly the points the analyzer counted.</item>
/// </list>
/// Without a shared enumerator the two would drift, and the runtime's
/// trace-hash count could never satisfy the analyzer's required count.
/// </summary>
public static class BranchSites
{
    /// <summary>
    /// Enumerates the branch sites within a function body in
    /// AST-traversal order. <see cref="BranchSite.Id"/> is the 0-based
    /// index in the returned sequence — stable across calls.
    /// </summary>
    public static IEnumerable<BranchSite> Enumerate(FunctionDecl func)
    {
        if (func.Body is null) yield break;

        var collected = new List<BranchSite>();
        CollectFromBlock(func.Body, collected);

        for (int i = 0; i < collected.Count; i++)
        {
            yield return collected[i] with { Id = i };
        }
    }

    private static void CollectFromBlock(Block block, List<BranchSite> sites)
    {
        foreach (var stmt in block.Statements)
            CollectFromNode(stmt, sites);
        if (block.TrailingExpr is not null)
            CollectFromNode(block.TrailingExpr, sites);
    }

    private static void CollectFromNode(AstNode node, List<BranchSite> sites)
    {
        switch (node)
        {
            case IfStatement ifStmt:
                sites.Add(new BranchSite(0, BranchKind.If, ifStmt.Location));
                CollectFromCondition(ifStmt.Condition, sites);
                CollectFromBlock(ifStmt.ThenBlock, sites);
                if (ifStmt.ElseBlock is not null)
                {
                    // else-if is a single IfStatement inside the else block;
                    // recursing through CollectFromBlock handles both else-if
                    // (which yields another If site) and plain else (no site).
                    CollectFromBlock(ifStmt.ElseBlock, sites);
                }
                break;

            case MatchExpr matchExpr:
                // ComputeTCC counts (arms - 1) — first arm is the natural
                // through-path. Branch sites mirror that count exactly.
                for (int i = 0; i < matchExpr.Arms.Count - 1; i++)
                {
                    sites.Add(new BranchSite(0, BranchKind.MatchArm, matchExpr.Location));
                }
                foreach (var arm in matchExpr.Arms)
                {
                    if (arm.Guard is not null)
                    {
                        sites.Add(new BranchSite(0, BranchKind.MatchGuard, arm.Location));
                        CollectFromCondition(arm.Guard, sites);
                    }
                    CollectFromNode(arm.Body, sites);
                }
                break;

            case TableExpr table:
                foreach (var row in table.Rows)
                {
                    sites.Add(new BranchSite(0, BranchKind.TableRow, row.Location));
                }
                break;

            case LetStatement let:
                CollectFromNode(let.Value, sites);
                break;

            case ReturnStatement ret:
                CollectFromNode(ret.Value, sites);
                break;

            case ExprStatement expr:
                CollectFromNode(expr.Expression, sites);
                break;

            case Block block:
                CollectFromBlock(block, sites);
                break;

            // Calls into other Trulic functions are explicitly NOT
            // recursed through (#42 grilling Q5: trace explosion +
            // modular-reasoning argument). Arithmetic / member access
            // / literals carry no decision points.
        }
    }

    private static void CollectFromCondition(AstNode condition, List<BranchSite> sites)
    {
        if (condition is BinaryExpr bin)
        {
            switch (bin.Operator)
            {
                case "&&":
                    sites.Add(new BranchSite(0, BranchKind.AndOperator, bin.Location));
                    break;
                case "||":
                    sites.Add(new BranchSite(0, BranchKind.OrOperator, bin.Location));
                    break;
            }
            CollectFromCondition(bin.Left, sites);
            CollectFromCondition(bin.Right, sites);
        }
    }
}
