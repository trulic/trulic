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
    /// A <c>when</c>-clause guard on a match arm. Counted by TCC but
    /// NOT separately recorded at runtime — different guard outcomes
    /// either select different arms (captured by the arm-index
    /// recording) or fall through to the next arm pattern (also
    /// captured). No additional runtime recording needed.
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
///   calls at exactly the points the analyzer counted.</item>
/// </list>
/// Without a shared enumerator the two would drift, and the runtime's
/// trace-hash count could never satisfy the analyzer's required count.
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

            case LetStatement let:
                CollectFromNode(let.Value, sites);
                break;

            case ReturnStatement ret:
                CollectFromNode(ret.Value, sites);
                break;

            case RejectStatement rej:
                CollectFromNode(rej.Error, sites);
                break;

            case EmitStatement emit:
                CollectFromNode(emit.Event, sites);
                break;

            case ExprStatement expr:
                CollectFromNode(expr.Expression, sites);
                break;

            case Block block:
                CollectFromBlock(block, sites);
                break;

            // -- Container expressions: recurse but introduce no sites --

            case BinaryExpr bin:
                // `&&` / `||` outside an if/while condition or arm guard do
                // NOT add a branch site (TCC scopes boolean-short-circuit
                // counting to conditions). Operands may still contain
                // nested match / table / if-expressions.
                CollectFromNode(bin.Left, sites);
                CollectFromNode(bin.Right, sites);
                break;

            case UnaryExpr unary:
                CollectFromNode(unary.Operand, sites);
                break;

            case CallExpr call:
                // Per #42 grilling Q5: calls into other Trulic functions
                // do not get traced through. Target is just the identifier;
                // arguments are the caller's expressions and DO get walked.
                CollectFromNode(call.Target, sites);
                foreach (var arg in call.Arguments)
                    CollectFromNode(arg, sites);
                break;

            case MemberAccessExpr m:
                CollectFromNode(m.Object, sites);
                break;

            case IndexExpr ix:
                CollectFromNode(ix.Collection, sites);
                CollectFromNode(ix.Index, sites);
                break;

            case WithExpr with:
                CollectFromNode(with.Base, sites);
                foreach (var a in with.Assignments)
                    CollectFromNode(a, sites);
                break;

            case FieldAssignment fa:
                CollectFromNode(fa.Value, sites);
                break;

            case IndexedFieldAssignment ifa:
                foreach (var seg in ifa.Segments)
                    if (seg.Index is not null) CollectFromNode(seg.Index, sites);
                CollectFromNode(ifa.Value, sites);
                break;

            case ConstructExpr ce:
                foreach (var a in ce.Assignments)
                    CollectFromNode(a, sites);
                break;

            case SomeExpr some:
                CollectFromNode(some.Value, sites);
                break;

            case ListExpr list:
                foreach (var el in list.Elements)
                    CollectFromNode(el, sites);
                break;

            case RoundedDivisionExpr rd:
                CollectFromNode(rd.Left, sites);
                CollectFromNode(rd.Right, sites);
                break;

            // LambdaExpr.Body deliberately NOT walked — branches inside
            // belong to the lambda's own (callee) scope, not the lexical
            // caller. Same modular-reasoning argument as CallExpr targets.
            // Literals, identifiers, qualified identifiers, NoneExpr: no
            // children that could carry branch sites.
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
