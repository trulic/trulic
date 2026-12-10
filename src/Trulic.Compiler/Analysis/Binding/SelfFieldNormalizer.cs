using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Reads each <c>self.Field</c> as the bare field <c>Field</c>. A node that reads no such field is returned as it is;
/// a node above one is rebuilt, and every rebuilt node remembers the written node it stands for
/// (<see cref="Written"/>), so a lookup keyed by the written node, such as the typed IR's, finds it from the copy.
/// </summary>
internal static class SelfFieldNormalizer
{
    private static readonly ConditionalWeakTable<AstNode, AstNode> Origins = new();

    public static AstNode Normalize(AstNode node) => Derived(Rebuild(node), node);

    /// <summary>The written node <paramref name="node"/> stands for: itself, unless this normalizer built it in place
    /// of a written node.</summary>
    public static AstNode Written(AstNode node)
    {
        while (Origins.TryGetValue(node, out var origin)) node = origin;
        return node;
    }

    /// <summary><paramref name="normalized"/>, remembered as standing for <paramref name="written"/> when it is a
    /// copy.</summary>
    private static T Derived<T>(T normalized, T written) where T : AstNode
    {
        if (!Same(normalized, written)) Origins.GetValue(normalized, _ => written);
        return normalized;
    }

    private static AstNode Rebuild(AstNode node)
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
            {
                var left = Normalize(b.Left);
                var right = Normalize(b.Right);
                return Same(left, b.Left) && Same(right, b.Right) ? b : b with { Left = left, Right = right };
            }
            case UnaryExpr u:
            {
                var operand = Normalize(u.Operand);
                return Same(operand, u.Operand) ? u : u with { Operand = operand };
            }
            case IfExpr ife:
            {
                var condition = Normalize(ife.Condition);
                var then = Normalize(ife.ThenBranch);
                var otherwise = Normalize(ife.ElseBranch);
                return Same(condition, ife.Condition) && Same(then, ife.ThenBranch) && Same(otherwise, ife.ElseBranch)
                    ? ife
                    : ife with { Condition = condition, ThenBranch = then, ElseBranch = otherwise };
            }
            case MemberAccessExpr m2:
            {
                var obj = Normalize(m2.Object);
                return Same(obj, m2.Object) ? m2 : m2 with { Object = obj };
            }
            case IndexExpr ix:
            {
                var collection = Normalize(ix.Collection);
                var index = Normalize(ix.Index);
                return Same(collection, ix.Collection) && Same(index, ix.Index)
                    ? ix
                    : ix with { Collection = collection, Index = index };
            }
            case RoundedExpr rounded:
            {
                var operand = Normalize(rounded.Operand);
                var increment = rounded.Increment is null ? null : Normalize(rounded.Increment);
                return Same(operand, rounded.Operand) && Same(increment, rounded.Increment)
                    ? rounded
                    : rounded with { Operand = operand, Increment = increment };
            }
            case CallExpr c:
            {
                var target = Normalize(c.Target);
                var arguments = NormalizeList(c.Arguments);
                return Same(target, c.Target) && arguments is null ? c : c with { Target = target, Arguments = arguments ?? c.Arguments };
            }
            case SomeExpr se:
            {
                var value = Normalize(se.Value);
                return Same(value, se.Value) ? se : se with { Value = value };
            }
            case BindingPattern bp:
            {
                var matched = Normalize(bp.Case);
                return Same(matched, bp.Case) ? bp : bp with { Case = matched };
            }
            case ListExpr le:
            {
                var elements = NormalizeList(le.Elements);
                return elements is null ? le : le with { Elements = elements };
            }
            case WithExpr we:
            {
                var target = Normalize(we.Base);
                var assignments = NormalizeList(we.Assignments);
                return Same(target, we.Base) && assignments is null ? we : we with { Base = target, Assignments = assignments ?? we.Assignments };
            }
            case FieldAssignment fa:
            {
                var value = Normalize(fa.Value);
                return Same(value, fa.Value) ? fa : fa with { Value = value };
            }
            case IndexedFieldAssignment ifa:
            {
                var segments = new List<PathSegment>(ifa.Segments.Count);
                var changed = false;
                foreach (var seg in ifa.Segments)
                {
                    var index = seg.Index is null ? null : Normalize(seg.Index);
                    changed |= !Same(index, seg.Index);
                    segments.Add(Same(index, seg.Index) ? seg : Derived(seg with { Index = index }, seg));
                }
                var value = Normalize(ifa.Value);
                return !changed && Same(value, ifa.Value) ? ifa : ifa with { Segments = segments, Value = value };
            }
            case ConstructExpr ce:
            {
                var assignments = new List<FieldAssignment>(ce.Assignments.Count);
                var changed = false;
                foreach (var asn in ce.Assignments)
                {
                    var value = Normalize(asn.Value);
                    changed |= !Same(value, asn.Value);
                    assignments.Add(Same(value, asn.Value) ? asn : Derived(asn with { Value = value }, asn));
                }
                return changed ? ce with { Assignments = assignments } : ce;
            }
            case MatchExpr me:
            {
                var arms = new List<MatchArm>(me.Arms.Count);
                var changed = false;
                foreach (var arm in me.Arms)
                {
                    var guard = arm.Guard is null ? null : Normalize(arm.Guard);
                    var body = Normalize(arm.Body);
                    var same = Same(guard, arm.Guard) && Same(body, arm.Body);
                    changed |= !same;
                    arms.Add(same ? arm : Derived(arm with { Guard = guard, Body = body }, arm));
                }
                var subject = Normalize(me.Subject);
                return !changed && Same(subject, me.Subject) ? me : me with { Subject = subject, Arms = arms };
            }
            case TableExpr te:
            {
                // Row patterns skipped — binder-position rule, see MatchExpr.
                var rows = new List<TableRow>(te.Rows.Count);
                var changed = false;
                foreach (var row in te.Rows)
                {
                    var result = Normalize(row.Result);
                    changed |= !Same(result, row.Result);
                    rows.Add(Same(result, row.Result) ? row : Derived(row with { Result = result }, row));
                }
                var inputs = NormalizeList(te.InputVars);
                return !changed && inputs is null ? te : te with { InputVars = inputs ?? te.InputVars, Rows = rows };
            }
            case LambdaExpr la:
            {
                var body = Normalize(la.Body);
                return Same(body, la.Body) ? la : la with { Body = body };
            }
            case Block bl:
            {
                var statements = NormalizeList(bl.Statements);
                var trailing = bl.TrailingExpr is null ? null : Normalize(bl.TrailingExpr);
                return statements is null && Same(trailing, bl.TrailingExpr)
                    ? bl
                    : bl with { Statements = statements ?? bl.Statements, TrailingExpr = trailing };
            }
            case LetStatement let:
            {
                var value = Normalize(let.Value);
                return Same(value, let.Value) ? let : let with { Value = value };
            }
            case ReturnStatement r:
            {
                var value = Normalize(r.Value);
                return Same(value, r.Value) ? r : r with { Value = value };
            }
            case ExprStatement es:
            {
                var expression = Normalize(es.Expression);
                return Same(expression, es.Expression) ? es : es with { Expression = expression };
            }
            case RejectStatement rj:
            {
                var error = Normalize(rj.Error);
                return Same(error, rj.Error) ? rj : rj with { Error = error };
            }
            case EmitStatement em:
            {
                var emitted = Normalize(em.Event);
                return Same(emitted, em.Event) ? em : em with { Event = emitted };
            }
            case IfStatement ifs:
            {
                var condition = Normalize(ifs.Condition);
                var then = (Block)Normalize(ifs.ThenBlock);
                var otherwise = ifs.ElseBlock is null ? null : (Block)Normalize(ifs.ElseBlock);
                return Same(condition, ifs.Condition) && Same(then, ifs.ThenBlock) && Same(otherwise, ifs.ElseBlock)
                    ? ifs
                    : ifs with { Condition = condition, ThenBlock = then, ElseBlock = otherwise };
            }
            default:
                return node;
        }
    }

    /// <summary>The nodes normalized, or null when none changes, so an unchanged node keeps its identity.</summary>
    private static List<AstNode>? NormalizeList(IReadOnlyList<AstNode> nodes)
    {
        var result = new List<AstNode>(nodes.Count);
        var changed = false;
        foreach (var n in nodes)
        {
            var normalized = Normalize(n);
            changed |= !Same(normalized, n);
            result.Add(normalized);
        }
        return changed ? result : null;
    }

    private static bool Same(AstNode? normalized, AstNode? written) => ReferenceEquals(normalized, written);
}
