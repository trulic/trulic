using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// What kind of branch decision a <see cref="BranchSite"/> represents. Each
/// kind is counted by <see cref="CyclomaticComplexity.Of"/>: every site but a
/// table's first row adds 1, so
/// <c>cc == 1 + nonTableSites + tableRowSites − tables</c>, verified by the
/// <c>Site_Count_Aligns_With_CyclomaticComplexity</c> test.
/// </summary>
public enum BranchKind
{
    /// <summary>An <c>if</c> or <c>else if</c> condition (statement or
    /// expression form). Counted by CC; its two sides are outcomes a row owes
    /// (TRULIC3005, #302).</summary>
    If,

    /// <summary>
    /// An <c>&amp;&amp;</c> short-circuit operator in a condition. Counted by
    /// CC; the emitter records a false/true pair per leaf through
    /// <see cref="CodeGen.EmittedBranchSite"/>.
    /// </summary>
    AndOperator,

    /// <summary>
    /// An <c>||</c> short-circuit operator in a condition. Counted by
    /// CC; see
    /// <see cref="AndOperator"/>.
    /// </summary>
    OrOperator,

    /// <summary>
    /// A <c>match</c> arm beyond the first. Counted by CC. At runtime
    /// the emitter records ONE branch per match with outcome = arm
    /// index, so every live arm is an outcome a row owes.
    /// </summary>
    MatchArm,

    /// <summary>
    /// A <c>when</c>-clause guard on a match arm. Counted by CC AND
    /// recorded at runtime (#403): the emitter gives each guarded arm its
    /// own branch id and records an outcome at every leaf of the guard's
    /// <c>&amp;&amp;</c>/<c>||</c> spine — <c>2i</c> when leaf <c>i</c>
    /// evaluates false, <c>2i+1</c> when true — so each side of each leaf is
    /// an outcome a row owes, less the sides that leave the match with no arm
    /// (<c>FallOffOutcomes</c>).
    /// </summary>
    MatchGuard,

    /// <summary>
    /// A row in a <c>table</c> expression. Recorded at run time, and each
    /// row is an outcome a row owes; CC counts (rows − 1) per table, as it
    /// counts (arms − 1) per match.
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
///   <item><see cref="CyclomaticComplexity"/>, which counts the same
///   decisions, so every decision CC charges is one whose outcomes are
///   recorded.</item>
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
    public static IEnumerable<BranchSite> Enumerate(FunctionDecl func) => Enumerate(func, null);

    internal static IEnumerable<BranchSite> Enumerate(FunctionDecl func, ModuleAnalysis? analysis)
    {
        if (func.Body is null) yield break;

        var collected = new List<BranchSite>();
        CollectFromNode(func.Body, collected, analysis);

        for (int i = 0; i < collected.Count; i++)
        {
            yield return collected[i] with { Id = i };
        }
    }

    private static void CollectFromNode(AstNode node, List<BranchSite> sites, ModuleAnalysis? analysis)
    {
        switch (node)
        {
            case IfStatement ifStmt:
                sites.Add(new BranchSite(0, BranchKind.If, ifStmt.Location));
                CollectFromCondition(ifStmt.Condition, sites, analysis);
                CollectFromNode(ifStmt.ThenBlock, sites, analysis);
                // An else-if is a single IfStatement inside the else block, so
                // walking the block yields its If site; a plain else adds none.
                if (ifStmt.ElseBlock is not null)
                    CollectFromNode(ifStmt.ElseBlock, sites, analysis);
                break;

            case IfExpr ifExpr:
                // Ternary-style if as a value-producing expression. Same
                // cyclomatic weight as IfStatement (+1 for the decision).
                sites.Add(new BranchSite(0, BranchKind.If, ifExpr.Location));
                CollectFromCondition(ifExpr.Condition, sites, analysis);
                CollectFromNode(ifExpr.ThenBranch, sites, analysis);
                CollectFromNode(ifExpr.ElseBranch, sites, analysis);
                break;

            case MatchExpr matchExpr:
                // CC counts (live arms - 1) — first arm is the natural
                // through-path, and statically-dead arms (#377) are dropped by the
                // emitter, so they neither count toward CC nor emit a RecordBranch
                // outcome. Branch sites mirror LiveArms exactly to keep the
                // Site_Count_Aligns_With_CyclomaticComplexity invariant.
                var liveArms = analysis is null
                    ? MatchArmSubsumption.LiveArms(matchExpr)
                    : MatchArmSubsumption.LiveArms(matchExpr, analysis);
                for (int i = 0; i < liveArms.Count - 1; i++)
                {
                    sites.Add(new BranchSite(0, BranchKind.MatchArm, matchExpr.Location));
                }
                // Walk the subject — `match f(match …) { … }` must count
                // the inner match's arms too.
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
                foreach (var row in table.Rows)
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
        AstNode condition, List<BranchSite> sites, ModuleAnalysis? analysis)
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

        // Non-boolean condition (a function call, a match expression that
        // evaluates to Boolean, etc.) — fall back to the general walker so
        // nested branching constructs still get counted.
        CollectFromNode(condition, sites, analysis);
    }
}
