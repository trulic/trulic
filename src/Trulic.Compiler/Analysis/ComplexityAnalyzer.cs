using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Computes Trulic Cyclomatic Complexity (TCC) and table complexity
/// for verification obligation scaling.
/// </summary>
public static class ComplexityAnalyzer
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
        return 1 + ComputeNodeComplexity(func.Body, counted: null, assumeBoolean: false);
    }

    /// <summary>
    /// Counts distinct right-hand-side values in a table expression.
    /// </summary>
    public static int ComputeTableComplexity(TableExpr table)
    {
        var distinctValues = new HashSet<string>();
        foreach (var row in table.Rows)
            distinctValues.Add(NormalizeExpr(row.Result));
        return distinctValues.Count;
    }

    /// <summary>
    /// Computes the required number of distinct execution traces a
    /// function's happy-path verifies must collectively exercise
    /// (#42). This walker only gathers the axis inputs (TCC, table
    /// complexity); the combination rule is dogfooded Trulic —
    /// <c>ObligationPolicy.RequiredTraces</c>, compiled in through the
    /// bootstrap snapshot (ADR-0018).
    /// </summary>
    public static int RequiredDistinctTraces(FunctionDecl func)
    {
        if (func.Body is null) return 0;
        return RequiredUnder(func.Body, assumeBoolean: false);
    }

    /// <summary>
    /// The requirement with each match's arms read as <see cref="MatchArmSubsumption.LiveArms(MatchExpr)"/>
    /// reads them, or with every subject taken as Boolean.
    /// </summary>
    private static int RequiredUnder(Block body, bool assumeBoolean)
    {
        var tables = new List<TableExpr>();
        CollectTables(body, tables, assumeBoolean);

        var tcc = 1 + ComputeNodeComplexity(body, counted: null, assumeBoolean);
        var totalTableComplexity = 0;
        foreach (var table in tables)
            totalTableComplexity += ComputeTableComplexity(table);

        return (int)ObligationPolicy.ObligationPolicyFunctions.RequiredTraces(
            tcc, tables.Count > 0, totalTableComplexity);
    }

    /// <summary>
    /// Whether <see cref="RequiredDistinctTraces"/> is DETERMINED for
    /// <paramref name="func"/> against the module set the caller rewrote it
    /// with. The count is arm-derived, and the arms come from
    /// <c>MatchArmSubsumption.LiveArms</c>, whose only type-dependent input is
    /// the rewrite's <see cref="MatchExpr.SubjectIsBoolean"/> annotation — so a
    /// caller holding a partial module set can compute the number over arms
    /// codegen drops and demand coverage the emitted program cannot produce.
    /// <para>
    /// Asked per FUNCTION and answered positively: a module reachable from an
    /// import the caller could not supply is still checked, because an absent
    /// module is only relevant where it actually left a subject untyped. The
    /// caller must SKIP a function this returns <see langword="false"/> for
    /// rather than report a number it cannot stand behind (#602).
    /// </para>
    /// <para>
    /// Answered over the requirement itself, not over a proxy for it. The
    /// counting walk reports the matches it read; when one of them has an arm
    /// set that turns on the typing, the requirement is computed with every
    /// subject left as annotated and with every subject taken as Boolean. A
    /// Boolean reading only drops arms, and a dropped arm never raises TCC,
    /// table complexity or <c>ObligationPolicy.RequiredTraces</c>, so these two
    /// bound every mixed reading: equal bounds mean a determined requirement.
    /// A moved arm set that leaves the requirement unchanged, such as TCC 4
    /// against 2, is therefore determined.
    /// </para>
    /// <para>
    /// A skipped check is not free, which is why the width matters: it drops a
    /// coverage obligation on a legal program whose requirement was exactly
    /// computable, with no diagnostic in either direction. The partial module
    /// closure that makes a subject unresolvable is the LSP's normal state
    /// mid-edit — the same surface this decline exists to protect — so an
    /// over-wide walk would silently under-fire there most of all.
    /// </para>
    /// </summary>
    public static bool RequiredTracesAreDetermined(FunctionDecl func)
    {
        if (func.Body is null) return true;

        var counted = new List<MatchExpr>();
        ComputeNodeComplexity(func.Body, counted, assumeBoolean: false);
        if (!counted.Any(MatchArmSubsumption.BooleanClosureUndetermined))
            return true;

        return RequiredUnder(func.Body, assumeBoolean: false)
            == RequiredUnder(func.Body, assumeBoolean: true);
    }

    private static List<(MatchArm Arm, int Index)> LiveArms(MatchExpr match, bool assumeBoolean) =>
        assumeBoolean
            ? MatchArmSubsumption.LiveArms(match, subjectIsBoolean: true)
            : MatchArmSubsumption.LiveArms(match);

    /// <summary>
    /// The counting walk. It classifies the decision points and leaves every
    /// other node, <c>table</c> included, to <see cref="AstWalk.EvaluatedChildren"/>.
    /// </summary>
    private static int ComputeNodeComplexity(AstNode node, List<MatchExpr>? counted, bool assumeBoolean)
    {
        switch (node)
        {
            case IfStatement ifStmt:
                return 1
                    + CountBranchingInCondition(ifStmt.Condition, counted, assumeBoolean)
                    + ComputeNodeComplexity(ifStmt.ThenBlock, counted, assumeBoolean)
                    + (ifStmt.ElseBlock is null ? 0 : ComputeNodeComplexity(ifStmt.ElseBlock, counted, assumeBoolean));

            case IfExpr ifExpr:
                return 1
                    + CountBranchingInCondition(ifExpr.Condition, counted, assumeBoolean)
                    + ComputeNodeComplexity(ifExpr.ThenBranch, counted, assumeBoolean)
                    + ComputeNodeComplexity(ifExpr.ElseBranch, counted, assumeBoolean);

            case MatchExpr matchExpr:
                // Count only the arms codegen emits (#377): a statically-dead arm
                // is dropped by the emitter, so counting it would demand more
                // distinct traces than the emitted code can produce. Recorded
                // here, where the count reads this match, so determinability and
                // the count come out of one traversal.
                counted?.Add(matchExpr);
                var liveArms = LiveArms(matchExpr, assumeBoolean);
                int mc = liveArms.Count > 0 ? liveArms.Count - 1 : 0;
                mc += ComputeNodeComplexity(matchExpr.Subject, counted, assumeBoolean);
                foreach (var (arm, _) in liveArms)
                {
                    if (arm.Guard is not null)
                        mc += 1 + CountBranchingInCondition(arm.Guard, counted, assumeBoolean);
                    mc += ComputeNodeComplexity(arm.Body, counted, assumeBoolean);
                }
                return mc;

            default:
                // A bare `&&` / `||` outside a condition adds nothing; a call's
                // arguments count, its callee's body does not (#42 grilling Q5).
                int c = 0;
                foreach (var child in AstWalk.EvaluatedChildren(node))
                    c += ComputeNodeComplexity(child, counted, assumeBoolean);
                return c;
        }
    }

    /// <summary>
    /// Counts branching constructs reachable from an <c>if</c> condition
    /// or match arm guard: each <c>&amp;&amp;</c>/<c>||</c> adds 1, and any
    /// nested branching expressions (match, if-expression, etc.) inside
    /// non-boolean operands contribute via <see cref="ComputeNodeComplexity"/>.
    /// </summary>
    private static int CountBranchingInCondition(AstNode condition, List<MatchExpr>? counted, bool assumeBoolean)
    {
        if (condition is BinaryExpr bin
            && (bin.Operator == "&&" || bin.Operator == "||"))
        {
            return 1
                + CountBranchingInCondition(bin.Left, counted, assumeBoolean)
                + CountBranchingInCondition(bin.Right, counted, assumeBoolean);
        }
        // Non-logical condition — walk it with the general node walker so
        // nested match / if-expression / table inside `if (f(match x …))`
        // still contributes to TCC.
        return ComputeNodeComplexity(condition, counted, assumeBoolean);
    }

    private static void CollectTables(AstNode node, List<TableExpr> tables, bool assumeBoolean)
    {
        if (node is TableExpr table)
            tables.Add(table);

        // Only live arms are emitted, so a table in a dead arm adds no
        // table complexity: mirror the arm set the counting walk reads.
        if (node is MatchExpr match)
        {
            CollectTables(match.Subject, tables, assumeBoolean);
            foreach (var (arm, _) in LiveArms(match, assumeBoolean))
            {
                if (arm.Guard is not null) CollectTables(arm.Guard, tables, assumeBoolean);
                CollectTables(arm.Body, tables, assumeBoolean);
            }
            return;
        }

        foreach (var child in AstWalk.EvaluatedChildren(node))
            CollectTables(child, tables, assumeBoolean);
    }

    private static string NormalizeExpr(AstNode node)
    {
        return node switch
        {
            LiteralExpr lit => $"{lit.Kind}:{lit.RawValue}",
            IdentifierExpr id => id.Name,
            QualifiedIdentifierExpr qid => string.Join(".", qid.Parts),
            BinaryExpr bin => $"({NormalizeExpr(bin.Left)}{bin.Operator}{NormalizeExpr(bin.Right)})",
            UnaryExpr un => $"({un.Operator}{NormalizeExpr(un.Operand)})",
            CallExpr call => $"{NormalizeExpr(call.Target)}({string.Join(",", call.Arguments.Select(NormalizeExpr))})",
            MemberAccessExpr m => $"{NormalizeExpr(m.Object)}.{m.MemberName}",
            _ => node.GetType().Name
        };
    }
}
