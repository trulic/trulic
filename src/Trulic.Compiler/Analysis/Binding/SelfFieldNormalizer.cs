using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Rewrite a transition arrow check / payload expression's
/// <c>self.&lt;field&gt;</c> references back to the bare field name the
/// transition root scope uses, so an arrow <c>check self.Balance &gt;= 0</c>
/// narrows a binding named <c>Balance</c>.
/// <para>
/// <b>Two trees reach this walk, and only one of them makes every
/// <c>self.X</c> a field.</b> After <c>UfcsRewriter</c> has run, the receiver
/// is SYNTHESIZED and wraps field references alone, so the strip needs no
/// question asked: <see cref="PostRewriteTree"/> is the field set for it.
/// AUTHOR source is the other tree. There <c>self.X</c> is whatever the author
/// wrote — a parameter, a capability, a module function, a name that resolves
/// to nothing — and stripping it unconditionally hands the bare segment to a
/// scope that answers for a DIFFERENT name. Such a caller passes the host's
/// field names, and the strip runs only for a member that is one; every other
/// path keeps its <c>self.</c> head and is answered by the caller's own rules.
/// </para>
/// <para>
/// Either way the caller gates on <c>self</c> NOT being a real in-scope
/// binding: a genuine <c>self: Order</c> parameter keeps its accesses intact.
/// Structure-preserving on every expression and statement form — an
/// under-covered node would silently drop a narrowing guard (a dead row then
/// reads reachable), so the traversal is pinned by the walker convergence gate.
/// </para>
/// </summary>
internal static class SelfFieldNormalizer
{
    /// <summary>The field set a caller passes when <c>UfcsRewriter</c> has
    /// already run over the tree: every <c>self.X</c> is then a synthesized field
    /// reference, so the strip asks no question.</summary>
    public const IReadOnlyCollection<string>? PostRewriteTree = null;

    public static AstNode Normalize(AstNode node, IReadOnlyCollection<string>? hostFields)
    {
        switch (node)
        {
            case MemberAccessExpr { Object: IdentifierExpr { Name: "self" } } m
                when hostFields is null || hostFields.Contains(m.MemberName):
                return new IdentifierExpr(m.MemberName, m.Location);
            case QualifiedIdentifierExpr q when q.Parts.Count >= 2 && q.Parts[0] == "self"
                && (hostFields is null || hostFields.Contains(q.Parts[1])):
            {
                if (q.Parts.Count == 2) return new IdentifierExpr(q.Parts[1], q.Location);
                var parts = new List<string>(q.Parts.Count - 1);
                for (var i = 1; i < q.Parts.Count; i++) parts.Add(q.Parts[i]);
                return new QualifiedIdentifierExpr(parts, q.Location);
            }
            case BinaryExpr b:
                return b with { Left = Normalize(b.Left, hostFields), Right = Normalize(b.Right, hostFields) };
            case UnaryExpr u:
                return u with { Operand = Normalize(u.Operand, hostFields) };
            case IfExpr ife:
                return ife with
                {
                    Condition = Normalize(ife.Condition, hostFields),
                    ThenBranch = Normalize(ife.ThenBranch, hostFields),
                    ElseBranch = Normalize(ife.ElseBranch, hostFields),
                };
            case MemberAccessExpr m2:
                return m2 with { Object = Normalize(m2.Object, hostFields) };
            case IndexExpr ix:
                return ix with { Collection = Normalize(ix.Collection, hostFields), Index = Normalize(ix.Index, hostFields) };
            case RoundedDivisionExpr rde:
                return rde with
                {
                    Left = Normalize(rde.Left, hostFields),
                    Right = Normalize(rde.Right, hostFields),
                    Increment = rde.Increment is null ? null : Normalize(rde.Increment, hostFields),
                };
            case CallExpr c:
                return c with { Target = Normalize(c.Target, hostFields), Arguments = NormalizeList(c.Arguments, hostFields) };
            case SomeExpr se:
                return se with { Value = Normalize(se.Value, hostFields) };
            case ListExpr le:
                return le with { Elements = NormalizeList(le.Elements, hostFields) };
            case WithExpr we:
                return we with { Base = Normalize(we.Base, hostFields), Assignments = NormalizeList(we.Assignments, hostFields) };
            case FieldAssignment fa:
                return fa with { Value = Normalize(fa.Value, hostFields) };
            case IndexedFieldAssignment ifa:
            {
                var segments = new List<PathSegment>(ifa.Segments.Count);
                foreach (var seg in ifa.Segments)
                    segments.Add(seg.Index is null ? seg : seg with { Index = Normalize(seg.Index, hostFields) });
                return ifa with { Segments = segments, Value = Normalize(ifa.Value, hostFields) };
            }
            case ConstructExpr ce:
            {
                var assignments = new List<FieldAssignment>(ce.Assignments.Count);
                foreach (var asn in ce.Assignments)
                    assignments.Add(asn with { Value = Normalize(asn.Value, hostFields) });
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
                        Guard = arm.Guard is null ? null : Normalize(arm.Guard, hostFields),
                        Body = Normalize(arm.Body, hostFields),
                    });
                return me with { Subject = Normalize(me.Subject, hostFields), Arms = arms };
            }
            case TableExpr te:
            {
                // Row patterns skipped — binder-position rule, see MatchExpr.
                var rows = new List<TableRow>(te.Rows.Count);
                foreach (var row in te.Rows)
                    rows.Add(row with { Result = Normalize(row.Result, hostFields) });
                return te with { InputVars = NormalizeList(te.InputVars, hostFields), Rows = rows };
            }
            case LambdaExpr la:
                return la with { Body = Normalize(la.Body, hostFields) };
            case Block bl:
                return bl with
                {
                    Statements = NormalizeList(bl.Statements, hostFields),
                    TrailingExpr = bl.TrailingExpr is null ? null : Normalize(bl.TrailingExpr, hostFields),
                };
            case LetStatement let:
                return let with { Value = Normalize(let.Value, hostFields) };
            case ReturnStatement r:
                return r with { Value = Normalize(r.Value, hostFields) };
            case ExprStatement es:
                return es with { Expression = Normalize(es.Expression, hostFields) };
            case RejectStatement rj:
                return rj with { Error = Normalize(rj.Error, hostFields) };
            case EmitStatement em:
                return em with { Event = Normalize(em.Event, hostFields) };
            case IfStatement ifs:
                return ifs with
                {
                    Condition = Normalize(ifs.Condition, hostFields),
                    ThenBlock = (Block)Normalize(ifs.ThenBlock, hostFields),
                    ElseBlock = ifs.ElseBlock is null ? null : (Block)Normalize(ifs.ElseBlock, hostFields),
                };
            default:
                return node;
        }
    }

    private static List<AstNode> NormalizeList(
        IReadOnlyList<AstNode> nodes, IReadOnlyCollection<string>? hostFields)
    {
        var result = new List<AstNode>(nodes.Count);
        foreach (var n in nodes) result.Add(Normalize(n, hostFields));
        return result;
    }
}
