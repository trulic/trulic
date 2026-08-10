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
    /// Traversal walks every container expression so a <c>match</c>
    /// nested inside <c>Some(match …)</c>, <c>f(match …)</c>, or an
    /// index/with/construct expression is correctly counted — kept in
    /// lockstep with <see cref="BranchSites"/> (invariant test
    /// <c>Site_Count_Aligns_With_ComputeTCC</c>).
    /// </para>
    /// </summary>
    public static int ComputeTCC(FunctionDecl func)
    {
        if (func.Body is null) return 1;
        return 1 + ComputeBlockComplexity(func.Body);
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

        var tables = new List<TableExpr>();
        CollectTables(func.Body, tables);

        var tcc = ComputeTCC(func);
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
    /// The traversal is <see cref="AstWalk.EvaluatedChildren"/>, so a construct
    /// added to the AST is descended into without an edit here. It reaches at
    /// least every match <c>ComputeTCC</c> counts; seeing one it does not
    /// costs a skipped check, never a wrong count.
    /// </para>
    /// </summary>
    public static bool RequiredTracesAreDetermined(FunctionDecl func)
    {
        if (func.Body is null) return true;
        return !HasUndeterminedBooleanClosure(func.Body);
    }

    private static bool HasUndeterminedBooleanClosure(AstNode node)
    {
        if (node is MatchExpr match && MatchArmSubsumption.BooleanClosureUndetermined(match))
            return true;

        foreach (var child in AstWalk.EvaluatedChildren(node))
            if (HasUndeterminedBooleanClosure(child))
                return true;

        return false;
    }

    private static int ComputeBlockComplexity(Block block)
    {
        int complexity = 0;
        foreach (var stmt in block.Statements)
            complexity += ComputeNodeComplexity(stmt);
        if (block.TrailingExpr is not null)
            complexity += ComputeNodeComplexity(block.TrailingExpr);
        return complexity;
    }

    private static int ComputeNodeComplexity(AstNode node)
    {
        switch (node)
        {
            case IfStatement ifStmt:
                int c = 1; // +1 for the if
                c += CountBranchingInCondition(ifStmt.Condition);
                c += ComputeBlockComplexity(ifStmt.ThenBlock);
                if (ifStmt.ElseBlock is not null)
                {
                    // Check if else block is an else-if (single IfStatement inside)
                    if (ifStmt.ElseBlock.Statements.Count == 1
                        && ifStmt.ElseBlock.Statements[0] is IfStatement)
                    {
                        c += ComputeNodeComplexity(ifStmt.ElseBlock.Statements[0]);
                    }
                    else
                    {
                        c += ComputeBlockComplexity(ifStmt.ElseBlock);
                    }
                }
                return c;

            case IfExpr ifExpr:
                // Ternary if-expression: +1 for the decision, plus any nested
                // branching in cond/then/else.
                return 1
                    + CountBranchingInCondition(ifExpr.Condition)
                    + ComputeNodeComplexity(ifExpr.ThenBranch)
                    + ComputeNodeComplexity(ifExpr.ElseBranch);

            case MatchExpr matchExpr:
                // Count only the arms codegen emits (#377): a statically-dead arm
                // (post-wildcard, or a duplicate of an earlier unguarded total
                // variant) is dropped by the emitter, so counting it would inflate
                // TCC and demand more distinct traces than the emitted code can
                // ever produce — TRULIC3005 unsatisfiable for a valid (warned)
                // program. Shares MatchArmSubsumption with the emitter and
                // BranchSites so all three see the same arm set.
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

            case LetStatement let:
                return ComputeNodeComplexity(let.Value);

            case ReturnStatement ret:
                return ComputeNodeComplexity(ret.Value);

            case RejectStatement rej:
                return ComputeNodeComplexity(rej.Error);

            case EmitStatement emit:
                return ComputeNodeComplexity(emit.Event);

            case ExprStatement expr:
                return ComputeNodeComplexity(expr.Expression);

            case Block block:
                return ComputeBlockComplexity(block);

            // Table expressions do NOT add to TCC (separate table-complexity
            // axis), but their inputs and row RHS may contain nested matches.
            case TableExpr table:
                int tc = 0;
                foreach (var iv in table.InputVars) tc += ComputeNodeComplexity(iv);
                foreach (var row in table.Rows) tc += ComputeNodeComplexity(row.Result);
                return tc;

            // -- Container expressions: recurse to count nested branching --

            case BinaryExpr bin:
                // Bare `&&` / `||` outside a condition does NOT add to TCC
                // (it scopes boolean-short-circuit counting to conditions).
                // Nested matches inside the operands still count.
                return ComputeNodeComplexity(bin.Left) + ComputeNodeComplexity(bin.Right);

            case UnaryExpr unary:
                return ComputeNodeComplexity(unary.Operand);

            case CallExpr call:
                // Per #42 grilling Q5: do NOT enter callee bodies. Target
                // is just the identifier; arguments are the caller's own
                // expressions and DO count.
                int cc = ComputeNodeComplexity(call.Target);
                foreach (var arg in call.Arguments) cc += ComputeNodeComplexity(arg);
                return cc;

            case MemberAccessExpr m:
                return ComputeNodeComplexity(m.Object);

            case IndexExpr ix:
                return ComputeNodeComplexity(ix.Collection) + ComputeNodeComplexity(ix.Index);

            case WithExpr with:
                int wc = ComputeNodeComplexity(with.Base);
                foreach (var a in with.Assignments) wc += ComputeNodeComplexity(a);
                return wc;

            case FieldAssignment fa:
                return ComputeNodeComplexity(fa.Value);

            case IndexedFieldAssignment ifa:
                int ifc = 0;
                foreach (var seg in ifa.Segments)
                    if (seg.Index is not null) ifc += ComputeNodeComplexity(seg.Index);
                ifc += ComputeNodeComplexity(ifa.Value);
                return ifc;

            case ConstructExpr ce:
                int cec = 0;
                foreach (var a in ce.Assignments) cec += ComputeNodeComplexity(a);
                return cec;

            case SomeExpr s:
                return ComputeNodeComplexity(s.Value);

            case ListExpr li:
                int lc = 0;
                foreach (var el in li.Elements) lc += ComputeNodeComplexity(el);
                return lc;

            case RoundedDivisionExpr rd:
                return ComputeNodeComplexity(rd.Left) + ComputeNodeComplexity(rd.Right);

            // LambdaExpr.Body deliberately NOT recursed — branches belong
            // to the lambda's own scope, same modular-reasoning argument
            // as CallExpr targets.
            default:
                return 0;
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

    private static void CollectTables(AstNode node, List<TableExpr> tables)
    {
        switch (node)
        {
            case TableExpr table:
                tables.Add(table);
                foreach (var iv in table.InputVars) CollectTables(iv, tables);
                foreach (var row in table.Rows) CollectTables(row.Result, tables);
                break;

            case Block block:
                foreach (var stmt in block.Statements) CollectTables(stmt, tables);
                if (block.TrailingExpr is not null) CollectTables(block.TrailingExpr, tables);
                break;

            case IfStatement ifStmt:
                CollectTables(ifStmt.Condition, tables);
                CollectTables(ifStmt.ThenBlock, tables);
                if (ifStmt.ElseBlock is not null) CollectTables(ifStmt.ElseBlock, tables);
                break;

            case IfExpr ifExpr:
                CollectTables(ifExpr.Condition, tables);
                CollectTables(ifExpr.ThenBranch, tables);
                CollectTables(ifExpr.ElseBranch, tables);
                break;

            case MatchExpr match:
                // Only live arms are emitted, so a table inside a dead arm does
                // not contribute to table-complexity — mirror LiveArms.
                CollectTables(match.Subject, tables);
                foreach (var (arm, _) in MatchArmSubsumption.LiveArms(match))
                {
                    if (arm.Guard is not null) CollectTables(arm.Guard, tables);
                    CollectTables(arm.Body, tables);
                }
                break;

            case LetStatement let: CollectTables(let.Value, tables); break;
            case ReturnStatement ret: CollectTables(ret.Value, tables); break;
            case RejectStatement rej: CollectTables(rej.Error, tables); break;
            case EmitStatement emit: CollectTables(emit.Event, tables); break;
            case ExprStatement expr: CollectTables(expr.Expression, tables); break;

            // Container expressions
            case BinaryExpr bin:
                CollectTables(bin.Left, tables);
                CollectTables(bin.Right, tables);
                break;
            case UnaryExpr unary: CollectTables(unary.Operand, tables); break;
            case CallExpr call:
                CollectTables(call.Target, tables);
                foreach (var arg in call.Arguments) CollectTables(arg, tables);
                break;
            case MemberAccessExpr m: CollectTables(m.Object, tables); break;
            case IndexExpr ix:
                CollectTables(ix.Collection, tables);
                CollectTables(ix.Index, tables);
                break;
            case WithExpr with:
                CollectTables(with.Base, tables);
                foreach (var a in with.Assignments) CollectTables(a, tables);
                break;
            case FieldAssignment fa: CollectTables(fa.Value, tables); break;
            case IndexedFieldAssignment ifa:
                foreach (var seg in ifa.Segments)
                    if (seg.Index is not null) CollectTables(seg.Index, tables);
                CollectTables(ifa.Value, tables);
                break;
            case ConstructExpr ce:
                foreach (var a in ce.Assignments) CollectTables(a, tables);
                break;
            case SomeExpr s: CollectTables(s.Value, tables); break;
            case ListExpr li:
                foreach (var el in li.Elements) CollectTables(el, tables);
                break;
            case RoundedDivisionExpr rd:
                CollectTables(rd.Left, tables);
                CollectTables(rd.Right, tables);
                break;

            // Lambda bodies and leaf nodes contribute no tables here.
        }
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
