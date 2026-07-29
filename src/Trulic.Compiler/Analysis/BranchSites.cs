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
///   <item>Table rows (<see cref="TableRow"/>) — recorded for runtime
///   trace-fingerprinting but counted on a separate axis by
///   <see cref="ComplexityAnalyzer.ComputeTableComplexity"/>, NOT by
///   <see cref="ComplexityAnalyzer.ComputeTCC"/>. The
///   <c>RequiredDistinctTraces</c> formula combines both axes.</item>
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
    /// A row in a <c>table</c> expression. Recorded on a separate axis —
    /// table rows do NOT contribute to TCC; they're counted by
    /// <see cref="ComplexityAnalyzer.ComputeTableComplexity"/>.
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
///   <item><see cref="ComplexityAnalyzer"/> — to compute
///   <c>RequiredDistinctTraces</c> from the TCC-derived formula
///   (#42 was originally counting scenarios; the renamed obligation
///   counts distinct execution-trace fingerprints).</item>
///   <item>The emitter — to inject <c>ctx.RecordBranch(branchId, outcomeId)</c>
///   calls at exactly the points the analyzer counted (a match guard records
///   through <c>RecordGuard</c>, one outcome per short-circuit leaf).</item>
/// </list>
/// Without a shared enumerator the two would drift, and the runtime's
/// trace-hash count could never satisfy the analyzer's required count —
/// <see cref="AchievableDistinctTraces"/> is the count side of that contract.
/// <para>
/// Traversal walks every container expression (binary operators, calls,
/// constructors, with-updates, lists, indexers, etc.) so a <c>match</c>
/// or <c>table</c> nested inside <c>Some(match …)</c>, <c>f(match …)</c>,
/// or <c>arr[match …]</c> is correctly counted. <see cref="LambdaExpr"/>
/// bodies are deliberately NOT walked — their branches belong to the
/// callee scope (modular-reasoning argument, #42 grilling Q5).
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
        CollectFromBlock(func.Body, collected);

        for (int i = 0; i < collected.Count; i++)
        {
            yield return collected[i] with { Id = i };
        }
    }

    /// <summary>
    /// A model of how many distinct trace fingerprints a function body
    /// produces from the sites the emitter records — if/if-expression
    /// outcomes, match arm indices, table rows, and (since #403) match-guard
    /// outcome paths. Composition follows control flow: sequential decisions
    /// multiply, mutually exclusive outcomes add. It answers "does the
    /// recording model keep up with what TCC charges", which is the question
    /// <see cref="ComplexityAnalyzer.RequiredDistinctTraces"/> raises for
    /// TRULIC3005.
    /// <para>
    /// <b>Not a bound in either direction</b> — treat the number as a hint,
    /// never as proof that an obligation is (un)satisfiable:
    /// </para>
    /// <list type="bullet">
    ///   <item>It can <i>undercount</i>. A guarded arm whose pattern is not
    ///   total also has a pattern-miss path, which records the arm without any
    ///   guard outcome — a real fingerprint counted here as none. Branches
    ///   inside a <see cref="LambdaExpr"/> body are excluded from the walk (a
    ///   callee-scope decision, #42 grilling Q5) yet still record at runtime
    ///   when the lambda runs inline.</item>
    ///   <item>It can <i>overcount</i>. Statements in a block multiply, so a
    ///   body of early-return <c>if</c>s is credited combinations that its
    ///   control flow makes mutually exclusive. Reachability of an individual
    ///   outcome is assumed, exactly as TCC assumes it.</item>
    /// </list>
    /// <para>
    /// Known recording gap the model does reflect: <c>&amp;&amp;</c>/<c>||</c>
    /// inside an <c>if</c> condition are counted by TCC but not recorded (see
    /// <see cref="BranchKind.AndOperator"/>), so a condition-heavy single
    /// <c>if</c> is charged more than it records. Guards, which are recorded,
    /// are not affected.
    /// </para>
    /// </summary>
    public static int AchievableDistinctTraces(FunctionDecl func)
    {
        if (func is null) throw new System.ArgumentNullException(nameof(func));
        if (func.Body is null) return 1;
        return (int)PathsInBlock(func.Body);
    }

    // Path counts multiply, so a pathological body could overflow; saturate at
    // int.MaxValue instead — every consumer only compares against a required
    // count that is orders of magnitude smaller.
    private const long PathCap = int.MaxValue;

    private static long Mul(long a, long b) =>
        a == 0 || b == 0 ? 0 : a > PathCap / b ? PathCap : a * b;

    private static long Add(long a, long b) => a + b > PathCap ? PathCap : a + b;

    private static long PathsInBlock(Block block)
    {
        long paths = 1;
        foreach (var stmt in block.Statements)
            paths = Mul(paths, Paths(stmt));
        if (block.TrailingExpr is not null)
            paths = Mul(paths, Paths(block.TrailingExpr));
        return paths;
    }

    private static long Paths(AstNode node)
    {
        switch (node)
        {
            case IfStatement ifStmt:
                return Mul(
                    Paths(ifStmt.Condition),
                    Add(PathsInBlock(ifStmt.ThenBlock),
                        ifStmt.ElseBlock is null ? 1 : PathsInBlock(ifStmt.ElseBlock)));

            case IfExpr ifExpr:
                return Mul(
                    Paths(ifExpr.Condition),
                    Add(Paths(ifExpr.ThenBranch), Paths(ifExpr.ElseBranch)));

            case MatchExpr matchExpr:
                return PathsInMatch(matchExpr);

            case TableExpr table:
                long inputs = 1;
                foreach (var iv in table.InputVars)
                    inputs = Mul(inputs, Paths(iv));
                long rows = 0;
                foreach (var row in table.Rows)
                    rows = Add(rows, Paths(row.Result));
                return Mul(inputs, rows);

            case Block block:
                return PathsInBlock(block);

            default:
                long product = 1;
                foreach (var child in BranchChildren(node))
                    product = Mul(product, Paths(child));
                return product;
        }
    }

    /// <summary>
    /// Fingerprints a match can produce: each arm is reached by its own
    /// guard succeeding after every preceding guard failed, and each guard
    /// failure has as many recorded outcome paths as its spine has ways to
    /// short-circuit. An unguarded arm contributes exactly one way, which is
    /// the pre-#403 arm-index-only count.
    /// </summary>
    private static long PathsInMatch(MatchExpr match)
    {
        var liveArms = MatchArmSubsumption.LiveArms(match);
        long total = 0;
        long fallThrough = 1; // ways the preceding guarded arms were vetoed
        foreach (var (arm, _) in liveArms)
        {
            var (guardTrue, guardFalse) = arm.Guard is null
                ? (1L, 1L)
                : GuardPaths(arm.Guard);
            total = Add(total, Mul(Mul(fallThrough, guardTrue), Paths(arm.Body)));
            if (arm.Guard is not null)
                fallThrough = Mul(fallThrough, guardFalse);
        }
        return Mul(Paths(match.Subject), total);
    }

    /// <summary>
    /// Distinct recorded outcome paths through a guard, split by the value it
    /// produced. Mirrors the emitter's leaf instrumentation: a leaf records
    /// true or false, <c>&amp;&amp;</c> only evaluates its right operand when
    /// the left was true, <c>||</c> only when it was false. A chain of
    /// <c>k</c> operators therefore has <c>k+2</c> paths — one per conjunct
    /// that can veto it, plus the all-true path — which is what balances the
    /// <c>1 + k</c> TCC charge the guard carries.
    /// </summary>
    private static (long True, long False) GuardPaths(AstNode guard)
    {
        if (guard is BinaryExpr { Operator: "&&" } and)
        {
            var (lt, lf) = GuardPaths(and.Left);
            var (rt, rf) = GuardPaths(and.Right);
            return (Mul(lt, rt), Add(lf, Mul(lt, rf)));
        }
        if (guard is BinaryExpr { Operator: "||" } or)
        {
            var (lt, lf) = GuardPaths(or.Left);
            var (rt, rf) = GuardPaths(or.Right);
            return (Add(lt, Mul(lf, rt)), Mul(lf, rf));
        }
        // A spine leaf: it records either polarity, and any decision nested
        // inside it (a `match` in a guard operand) records ahead of it.
        var nested = Paths(guard);
        return (nested, nested);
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

            case Block block:
                CollectFromBlock(block, sites);
                break;

            default:
                // Statement wrappers and container expressions: recurse, but
                // introduce no sites of their own.
                foreach (var child in BranchChildren(node))
                    CollectFromNode(child, sites);
                break;
        }
    }

    /// <summary>
    /// The children a branch walk descends into for every node that is not
    /// itself a decision point. Shared by the site collector and the
    /// achievable-trace counter so the two cannot disagree about what a
    /// container contains.
    /// <para>
    /// <see cref="LambdaExpr"/> bodies and callee bodies are deliberately
    /// absent — branches inside them belong to the callee's scope, not the
    /// lexical caller (#42 grilling Q5). A <c>CallExpr</c>'s arguments are the
    /// caller's own expressions and are walked. Literals, identifiers,
    /// qualified identifiers and <c>NoneExpr</c> have no children that could
    /// carry branch sites.
    /// </para>
    /// </summary>
    private static IEnumerable<AstNode> BranchChildren(AstNode node)
    {
        switch (node)
        {
            case LetStatement let:
                yield return let.Value;
                break;

            case ReturnStatement ret:
                yield return ret.Value;
                break;

            case RejectStatement rej:
                yield return rej.Error;
                break;

            case EmitStatement emit:
                yield return emit.Event;
                break;

            case ExprStatement expr:
                yield return expr.Expression;
                break;

            case BinaryExpr bin:
                // `&&` / `||` outside an if/while condition or arm guard do
                // NOT add a branch site (TCC scopes boolean-short-circuit
                // counting to conditions). Operands may still contain
                // nested match / table / if-expressions.
                yield return bin.Left;
                yield return bin.Right;
                break;

            case UnaryExpr unary:
                yield return unary.Operand;
                break;

            case CallExpr call:
                yield return call.Target;
                foreach (var arg in call.Arguments)
                    yield return arg;
                break;

            case MemberAccessExpr m:
                yield return m.Object;
                break;

            case IndexExpr ix:
                yield return ix.Collection;
                yield return ix.Index;
                break;

            case WithExpr with:
                yield return with.Base;
                foreach (var a in with.Assignments)
                    yield return a;
                break;

            case FieldAssignment fa:
                yield return fa.Value;
                break;

            case IndexedFieldAssignment ifa:
                foreach (var seg in ifa.Segments)
                    if (seg.Index is not null) yield return seg.Index;
                yield return ifa.Value;
                break;

            case ConstructExpr ce:
                foreach (var a in ce.Assignments)
                    yield return a;
                break;

            case SomeExpr some:
                yield return some.Value;
                break;

            case ListExpr list:
                foreach (var el in list.Elements)
                    yield return el;
                break;

            case RoundedDivisionExpr rd:
                yield return rd.Left;
                yield return rd.Right;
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
