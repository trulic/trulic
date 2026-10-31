using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// What kind of branch decision a <see cref="BranchSite"/> represents.
/// Two groups:
/// <list type="bullet">
///   <item>TCC-counted decision points (<see cref="If"/>,
///   <see cref="AndOperator"/>, <see cref="OrOperator"/>,
///   <see cref="MatchArm"/>, <see cref="MatchGuard"/>) — these satisfy
///   the invariant <c>(siteCount excluding TableRow) + 1 == TCC</c>,
///   verified by the <c>Site_Count_Aligns_With_ComputeTCC</c> test.</item>
///   <item>Table rows (<see cref="TableRow"/>) — recorded at run time, and
///   NOT counted by <see cref="CyclomaticComplexity.ComputeTCC"/>.</item>
/// </list>
/// </summary>
public enum BranchKind
{
    /// <summary>An <c>if</c> or <c>else if</c> condition (statement or expression form). Counted by TCC.</summary>
    If,

    /// <summary>
    /// An <c>&amp;&amp;</c> short-circuit operator in a condition. Counted by
    /// TCC but NOT separately recorded at runtime — the enclosing
    /// <see cref="If"/>'s outcome captures enough discrimination to
    /// satisfy <c>RequiredDistinctTraces</c> for realistic shapes.
    /// </summary>
    AndOperator,

    /// <summary>
    /// An <c>||</c> short-circuit operator in a condition. Counted by
    /// TCC but NOT separately recorded at runtime; see
    /// <see cref="AndOperator"/>.
    /// </summary>
    OrOperator,

    /// <summary>
    /// A <c>match</c> arm beyond the first. Counted by TCC. At runtime
    /// the emitter records ONE branch per match with outcome = arm
    /// index — that single recording differentiates as many execution
    /// paths as the match has arms, which is sufficient to satisfy
    /// <c>RequiredDistinctTraces</c>.
    /// </summary>
    MatchArm,

    /// <summary>
    /// A <c>when</c>-clause guard on a match arm. Counted by TCC AND
    /// recorded at runtime (#403): the emitter gives each guarded arm its
    /// own branch id and records an outcome at every leaf of the guard's
    /// <c>&amp;&amp;</c>/<c>||</c> spine — <c>2i</c> when leaf <c>i</c>
    /// evaluates false, <c>2i+1</c> when true — so a guarded match
    /// contributes fingerprints per (arm index × guard outcome path).
    /// Arm-index recording alone is not enough: TCC charges the guard and
    /// each of its short-circuit operators, so a 2-arm match with a
    /// guard-inflated TCC would demand more distinct traces than its two
    /// arms can ever produce and TRULIC3005 would be unsatisfiable.
    /// </summary>
    MatchGuard,

    /// <summary>
    /// A row in a <c>table</c> expression. Recorded at run time; table rows
    /// do NOT contribute to TCC.
    /// </summary>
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
///   <item><see cref="CyclomaticComplexity"/> — to compute
///   <c>RequiredDistinctTraces</c> from the TCC-derived formula
///   (#42 was originally counting scenarios; the renamed obligation
///   counts distinct execution-trace fingerprints).</item>
///   <item>The emitter — to inject <c>ctx.RecordBranch(branchId, outcomeId)</c>
///   calls at exactly the points the analyzer counted (a match guard records
///   through <c>RecordGuard</c>, one outcome per short-circuit leaf).</item>
/// </list>
/// Without a shared enumerator the two would drift.
/// <para>
/// Every node that is not a decision point is walked through
/// <see cref="AstWalk.EvaluatedChildren"/>, so a <c>match</c> or
/// <c>table</c> nested in any evaluated position counts, a
/// <see cref="LambdaExpr"/> body included (#659): the emitter records its
/// branches inline in the function's trace. The explicit <c>match</c> and
/// <c>table</c> cases walk no pattern position, because a pattern is a binder.
/// A callee's body is not walked (#42 grilling Q5).
/// </para>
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
        CollectFromNode(func.Body, collected);

        for (int i = 0; i < collected.Count; i++)
        {
            yield return collected[i] with { Id = i };
        }
    }

    private static void CollectFromNode(AstNode node, List<BranchSite> sites)
    {
        switch (node)
        {
            case IfStatement ifStmt:
                sites.Add(new BranchSite(0, BranchKind.If, ifStmt.Location));
                CollectFromCondition(ifStmt.Condition, sites);
                CollectFromNode(ifStmt.ThenBlock, sites);
                // An else-if is a single IfStatement inside the else block, so
                // walking the block yields its If site; a plain else adds none.
                if (ifStmt.ElseBlock is not null)
                    CollectFromNode(ifStmt.ElseBlock, sites);
                break;

            case IfExpr ifExpr:
                // Ternary-style if as a value-producing expression. Same
                // cyclomatic weight as IfStatement (+1 for the decision).
                sites.Add(new BranchSite(0, BranchKind.If, ifExpr.Location));
                CollectFromCondition(ifExpr.Condition, sites);
                CollectFromNode(ifExpr.ThenBranch, sites);
                CollectFromNode(ifExpr.ElseBranch, sites);
                break;

            case MatchExpr matchExpr:
                // ComputeTCC counts (live arms - 1) — first arm is the natural
                // through-path, and statically-dead arms (#377) are dropped by the
                // emitter, so they neither count toward TCC nor emit a RecordBranch
                // outcome. Branch sites mirror LiveArms exactly to keep the
                // Site_Count_Aligns_With_ComputeTCC invariant.
                var liveArms = MatchArmSubsumption.LiveArms(matchExpr);
                for (int i = 0; i < liveArms.Count - 1; i++)
                {
                    sites.Add(new BranchSite(0, BranchKind.MatchArm, matchExpr.Location));
                }
                // Walk the subject — `match f(match …) { … }` must count
                // the inner match's arms too.
                CollectFromNode(matchExpr.Subject, sites);
                foreach (var (arm, _) in liveArms)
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
                foreach (var iv in table.InputVars)
                    CollectFromNode(iv, sites);
                foreach (var row in table.Rows)
                {
                    sites.Add(new BranchSite(0, BranchKind.TableRow, row.Location));
                    CollectFromNode(row.Result, sites);
                }
                break;

            default:
                // Every other node introduces no site of its own.
                foreach (var child in AstWalk.EvaluatedChildren(node))
                    CollectFromNode(child, sites);
                break;
        }
    }

    private static void CollectFromCondition(AstNode condition, List<BranchSite> sites)
    {
        if (condition is BinaryExpr bin
            && (bin.Operator == "&&" || bin.Operator == "||"))
        {
            sites.Add(new BranchSite(
                0,
                bin.Operator == "&&" ? BranchKind.AndOperator : BranchKind.OrOperator,
                bin.Location));
            CollectFromCondition(bin.Left, sites);
            CollectFromCondition(bin.Right, sites);
            return;
        }

        // Non-boolean condition (a function call, a match expression that
        // evaluates to Boolean, etc.) — fall back to the general walker so
        // nested branching constructs still get counted.
        CollectFromNode(condition, sites);
    }
}
