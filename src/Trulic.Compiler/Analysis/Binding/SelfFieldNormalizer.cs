using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Rewrite a transition arrow check / payload expression's
/// <c>self.&lt;field&gt;</c> references (the <c>UfcsRewriter</c>'s code-gen
/// vocabulary) back to the bare field name the transition root scope uses, so
/// an arrow <c>check self.Balance &gt;= 0</c> narrows a binding named
/// <c>Balance</c>. The rewriter wraps ONLY field references as
/// <c>self.&lt;field&gt;</c>, so any <c>self.X</c> is a field — strip it
/// unconditionally. Callers must gate on <c>self</c> NOT being a real in-scope
/// binding (a genuine <c>self: Order</c> parameter keeps its accesses intact).
/// Structure-preserving on every expression and statement form — an
/// under-covered node would silently drop a narrowing guard (a dead row then
/// reads reachable), so the traversal is pinned by the walker convergence gate.
/// </summary>
internal static class SelfFieldNormalizer
{
    public static AstNode Normalize(AstNode node)
    {
        switch (node)
        {
            case MemberAccessExpr { Object: IdentifierExpr { Name: "self" } } m:
                return new IdentifierExpr(m.MemberName, m.Location);
            case QualifiedIdentifierExpr q when q.Parts.Count >= 2 && q.Parts[0] == "self":
            {
                if (q.Parts.Count == 2) return new IdentifierExpr(q.Parts[1], q.Location);
                var parts = new List<string>(q.Parts.Count - 1);
                for (var i = 1; i < q.Parts.Count; i++) parts.Add(q.Parts[i]);
                return new QualifiedIdentifierExpr(parts, q.Location);
            }
            case BinaryExpr b:
                return b with { Left = Normalize(b.Left), Right = Normalize(b.Right) };
            case UnaryExpr u:
                return u with { Operand = Normalize(u.Operand) };
            case IfExpr ife:
                return ife with
                {
                    Condition = Normalize(ife.Condition),
                    ThenBranch = Normalize(ife.ThenBranch),
                    ElseBranch = Normalize(ife.ElseBranch),
                };
            case MemberAccessExpr m2:
                return m2 with { Object = Normalize(m2.Object) };
            case IndexExpr ix:
                return ix with { Collection = Normalize(ix.Collection), Index = Normalize(ix.Index) };
            case RoundedExpr rounded:
                return rounded with
                {
                    Operand = Normalize(rounded.Operand),
                    Increment = rounded.Increment is null ? null : Normalize(rounded.Increment),
                };
            case CallExpr c:
                return c with { Target = Normalize(c.Target), Arguments = NormalizeList(c.Arguments) };
            case SomeExpr se:
                return se with { Value = Normalize(se.Value) };
            case BindingPattern bp:
                // Only reached inside a pattern, which MatchExpr skips; the
                // name is a binder and stays as written.
                return bp with { Case = Normalize(bp.Case) };
            case ListExpr le:
                return le with { Elements = NormalizeList(le.Elements) };
            case WithExpr we:
                return we with { Base = Normalize(we.Base), Assignments = NormalizeList(we.Assignments) };
            case FieldAssignment fa:
                return fa with { Value = Normalize(fa.Value) };
            case IndexedFieldAssignment ifa:
            {
                var segments = new List<PathSegment>(ifa.Segments.Count);
                foreach (var seg in ifa.Segments)
                    segments.Add(seg.Index is null ? seg : seg with { Index = Normalize(seg.Index) });
                return ifa with { Segments = segments, Value = Normalize(ifa.Value) };
            }
            case ConstructExpr ce:
            {
                var assignments = new List<FieldAssignment>(ce.Assignments.Count);
                foreach (var asn in ce.Assignments)
                    assignments.Add(asn with { Value = Normalize(asn.Value) });
                return ce with { Assignments = assignments };
            }
            case MatchExpr me:
            {
                // Arm PATTERNS are deliberately NOT normalized (same for table
                // row patterns below). A pattern position is a BINDER position:
                // rewriting `self.X` to the bare `X` there would turn a
                // non-binder member access into what reads as a fresh payload
                // binder named `X`, silently changing which names an arm binds.
                // The conservative skip is safe: a pattern operand the encoder
                // can't resolve is encoded against an EMPTY environment and
                // throws → the consumer REFUSES honestly, never a silent pass.
                var arms = new List<MatchArm>(me.Arms.Count);
                foreach (var arm in me.Arms)
                    arms.Add(arm with
                    {
                        Guard = arm.Guard is null ? null : Normalize(arm.Guard),
                        Body = Normalize(arm.Body),
                    });
                return me with { Subject = Normalize(me.Subject), Arms = arms };
            }
            case TableExpr te:
            {
                // Row patterns skipped — binder-position rule, see MatchExpr.
                var rows = new List<TableRow>(te.Rows.Count);
                foreach (var row in te.Rows)
                    rows.Add(row with { Result = Normalize(row.Result) });
                return te with { InputVars = NormalizeList(te.InputVars), Rows = rows };
            }
            case LambdaExpr la:
                return la with { Body = Normalize(la.Body) };
            case Block bl:
                return bl with
                {
                    Statements = NormalizeList(bl.Statements),
                    TrailingExpr = bl.TrailingExpr is null ? null : Normalize(bl.TrailingExpr),
                };
            case LetStatement let:
                return let with { Value = Normalize(let.Value) };
            case ReturnStatement r:
                return r with { Value = Normalize(r.Value) };
            case ExprStatement es:
                return es with { Expression = Normalize(es.Expression) };
            case RejectStatement rj:
                return rj with { Error = Normalize(rj.Error) };
            case EmitStatement em:
                return em with { Event = Normalize(em.Event) };
            case IfStatement ifs:
                return ifs with
                {
                    Condition = Normalize(ifs.Condition),
                    ThenBlock = (Block)Normalize(ifs.ThenBlock),
                    ElseBlock = ifs.ElseBlock is null ? null : (Block)Normalize(ifs.ElseBlock),
                };
            default:
                return node;
        }
    }

    private static List<AstNode> NormalizeList(IReadOnlyList<AstNode> nodes)
    {
        var result = new List<AstNode>(nodes.Count);
        foreach (var n in nodes) result.Add(Normalize(n));
        return result;
    }
}
