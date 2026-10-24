using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Mutation;

/// <summary>
/// Reference-identity node replacement for variant generation: rebuild a
/// module with exactly one node — the mutation target — replaced, sharing
/// every unchanged subtree with the original. Identity (not structural)
/// matching is load-bearing: two structurally-equal expressions in one module
/// are two distinct mutation sites, and replacing "all equal nodes" would fuse
/// them into one variant.
/// <para>
/// The declaration-level walk descends exactly the positions
/// <c>CodeRootEnumerator</c> enumerates roots at (function bodies and checks,
/// shape / entity checks and transition arrows, alias checks, projection
/// blocks) — a mutation site can only come from there, so specification
/// blocks, examples, and tag arguments are never rewritten.
/// <c>MutationConvergenceTests</c> pins the declaration-kind agreement between
/// the two, and the expression-level walk is registered with the binder walker
/// convergence gate so a new child-bearing AST node kind fails the build until
/// it has a case here.
/// </para>
/// </summary>
internal static class MutationRewriter
{
    /// <summary>
    /// The module with <paramref name="target"/> replaced by
    /// <paramref name="replacement"/>, or null when the target sits in no
    /// executable position of any declaration — a decline, never a silent
    /// identity module.
    /// </summary>
    public static ModuleDecl? ReplaceInModule(ModuleDecl module, AstNode target, AstNode replacement)
    {
        for (var i = 0; i < module.Declarations.Count; i++)
        {
            var rewritten = ReplaceInDeclaration(module.Declarations[i], target, replacement);
            if (ReferenceEquals(rewritten, module.Declarations[i])) continue;

            var declarations = new List<AstNode>(module.Declarations.Count);
            for (var j = 0; j < module.Declarations.Count; j++)
                declarations.Add(j == i ? rewritten : module.Declarations[j]);
            return module with { Declarations = declarations };
        }
        return null;
    }

    /// <summary>
    /// The declaration with <paramref name="target"/> replaced in one of its
    /// executable positions, or the declaration itself (reference-equal) when
    /// the target is not under it.
    /// </summary>
    private static AstNode ReplaceInDeclaration(AstNode decl, AstNode target, AstNode replacement)
    {
        switch (decl)
        {
            case FunctionDecl fn:
            {
                var body = fn.Body is null ? null : (Block)Replace(fn.Body, target, replacement);
                var checks = ReplaceInChecks(fn.Checks, target, replacement);
                if (ReferenceEquals(body, fn.Body) && ReferenceEquals(checks, fn.Checks)) return fn;
                return fn with { Body = body, Checks = checks };
            }
            case TypeAliasDecl alias:
            {
                var checks = ReplaceInChecks(alias.Checks, target, replacement);
                return ReferenceEquals(checks, alias.Checks) ? alias : alias with { Checks = checks };
            }
            case ShapeDecl shape:
            {
                var checks = ReplaceInChecks(shape.Checks, target, replacement);
                var transitions = ReplaceInTransitions(shape.Transitions, target, replacement);
                if (ReferenceEquals(checks, shape.Checks) && ReferenceEquals(transitions, shape.Transitions))
                    return shape;
                return shape with { Checks = checks, Transitions = transitions };
            }
            case EntityDecl entity:
            {
                var checks = ReplaceInChecks(entity.Checks, target, replacement);
                var transitions = ReplaceInTransitions(entity.Transitions, target, replacement);
                if (ReferenceEquals(checks, entity.Checks) && ReferenceEquals(transitions, entity.Transitions))
                    return entity;
                return entity with { Checks = checks, Transitions = transitions };
            }
            case UnionDecl union:
            {
                var transitions = ReplaceInTransitions(union.Transitions, target, replacement);
                return ReferenceEquals(transitions, union.Transitions) ? union : union with { Transitions = transitions };
            }
            case ProjectionDecl proj:
            {
                var init = (Block)Replace(proj.InitBlock, target, replacement);
                List<WhenHandler>? handlers = null;
                for (var i = 0; i < proj.Handlers.Count; i++)
                {
                    var body = (Block)Replace(proj.Handlers[i].Body, target, replacement);
                    if (ReferenceEquals(body, proj.Handlers[i].Body)) continue;
                    handlers = CopyPrefix(proj.Handlers, proj.Handlers.Count);
                    handlers[i] = proj.Handlers[i] with { Body = body };
                    break; // the target is a single node; at most one handler changes
                }
                if (ReferenceEquals(init, proj.InitBlock) && handlers is null) return proj;
                return proj with { InitBlock = init, Handlers = handlers ?? proj.Handlers };
            }
            default:
                return decl;
        }
    }

    private static IReadOnlyList<CheckClause> ReplaceInChecks(
        IReadOnlyList<CheckClause> checks, AstNode target, AstNode replacement)
    {
        for (var i = 0; i < checks.Count; i++)
        {
            var condition = Replace(checks[i].Condition, target, replacement);
            var rejects = Replace(checks[i].RejectsExpr, target, replacement);
            if (ReferenceEquals(condition, checks[i].Condition)
                && ReferenceEquals(rejects, checks[i].RejectsExpr))
            {
                continue;
            }
            var copy = CopyPrefix(checks, checks.Count);
            copy[i] = checks[i] with { Condition = condition, RejectsExpr = rejects };
            return copy;
        }
        return checks;
    }

    private static TransitionsBlock? ReplaceInTransitions(
        TransitionsBlock? transitions, AstNode target, AstNode replacement)
    {
        if (transitions is null) return null;
        var entries = ReplaceInEntries(transitions.Entries, target, replacement);
        if (!ReferenceEquals(entries, transitions.Entries))
            return transitions with { Entries = entries };
        // A fact (#744) mutates like a transition: its arrows, guards,
        // checks and `with` values.
        for (var g = 0; g < transitions.Handles.Count; g++)
        {
            var group = transitions.Handles[g];
            var facts = ReplaceInEntries(group.Facts, target, replacement);
            if (ReferenceEquals(facts, group.Facts)) continue;
            var groups = CopyPrefix(transitions.Handles, transitions.Handles.Count);
            groups[g] = group with { Facts = facts };
            return transitions with { Handles = groups };
        }
        // A value of the `init { … }` record (#744).
        if (transitions.InitRecord is { } record)
            for (var i = 0; i < record.Count; i++)
            {
                var value = Replace(record[i].Value, target, replacement);
                if (ReferenceEquals(value, record[i].Value)) continue;
                var seeded = CopyPrefix(record, record.Count);
                seeded[i] = record[i] with { Value = value };
                return transitions with { InitRecord = seeded };
            }
        return transitions;
    }

    private static IReadOnlyList<TransitionEntry> ReplaceInEntries(
        IReadOnlyList<TransitionEntry> entries, AstNode target, AstNode replacement)
    {
        for (var e = 0; e < entries.Count; e++)
        {
            var entry = entries[e];
            if (ReferenceEquals(entry, target))
            {
                // An arrow reorder (#744) replaces the whole entry.
                var reordered = CopyPrefix(entries, entries.Count);
                reordered[e] = (TransitionEntry)replacement;
                return reordered;
            }
            if (entry.OtherwiseRejects is { } otherwise)
            {
                var payload = Replace(otherwise, target, replacement);
                if (!ReferenceEquals(payload, otherwise))
                {
                    var replaced = CopyPrefix(entries, entries.Count);
                    replaced[e] = entry with { OtherwiseRejects = payload };
                    return replaced;
                }
            }
            for (var a = 0; a < entry.Arrows.Count; a++)
            {
                var arrow = ReplaceInArrow(entry.Arrows[a], target, replacement);
                if (ReferenceEquals(arrow, entry.Arrows[a])) continue;
                var arrows = CopyPrefix(entry.Arrows, entry.Arrows.Count);
                arrows[a] = arrow;
                var copy = CopyPrefix(entries, entries.Count);
                copy[e] = entry with { Arrows = arrows };
                return copy;
            }
        }
        return entries;
    }

    private static TransitionArrow ReplaceInArrow(
        TransitionArrow arrow, AstNode target, AstNode replacement)
    {
        // A dropped guard (#744) replaces the whole arrow.
        if (ReferenceEquals(arrow, target)) return (TransitionArrow)replacement;
        var guard = arrow.Guard is { } writtenGuard
            ? Replace(writtenGuard, target, replacement)
            : null;
        var checks = ReplaceInChecks(arrow.Checks, target, replacement);
        var targetVariant = arrow.TargetVariant is { } written
            ? Replace(written, target, replacement)
            : null;
        List<FieldAssignment>? updates = null;
        for (var i = 0; i < arrow.WithUpdates.Count; i++)
        {
            var value = Replace(arrow.WithUpdates[i].Value, target, replacement);
            if (ReferenceEquals(value, arrow.WithUpdates[i].Value)) continue;
            updates = CopyPrefix(arrow.WithUpdates, arrow.WithUpdates.Count);
            updates[i] = arrow.WithUpdates[i] with { Value = value };
            break;
        }
        if (ReferenceEquals(guard, arrow.Guard)
            && ReferenceEquals(checks, arrow.Checks)
            && ReferenceEquals(targetVariant, arrow.TargetVariant)
            && updates is null)
        {
            return arrow;
        }
        return arrow with
        {
            Guard = guard,
            Checks = checks,
            TargetVariant = targetVariant,
            WithUpdates = updates ?? arrow.WithUpdates,
        };
    }

    /// <summary>
    /// <paramref name="node"/> with the reference-identical
    /// <paramref name="target"/> replaced by <paramref name="replacement"/>;
    /// returns <paramref name="node"/> itself (reference-equal) when the target
    /// is not under it. Descends every child position, including match-arm and
    /// table-row PATTERNS: identity-targeted replacement cannot re-bind a name
    /// the way a name-based rewrite could, and a comparison pattern
    /// (<c>&gt;= 100</c>) is a legitimate mutation site.
    /// </summary>
    public static AstNode Replace(AstNode node, AstNode target, AstNode replacement)
    {
        if (ReferenceEquals(node, target)) return replacement;
        switch (node)
        {
            case BinaryExpr b:
            {
                var left = Replace(b.Left, target, replacement);
                var right = Replace(b.Right, target, replacement);
                return ReferenceEquals(left, b.Left) && ReferenceEquals(right, b.Right)
                    ? b : b with { Left = left, Right = right };
            }
            case UnaryExpr u:
            {
                var operand = Replace(u.Operand, target, replacement);
                return ReferenceEquals(operand, u.Operand) ? u : u with { Operand = operand };
            }
            case IfExpr ife:
            {
                var cond = Replace(ife.Condition, target, replacement);
                var then = Replace(ife.ThenBranch, target, replacement);
                var els = Replace(ife.ElseBranch, target, replacement);
                return ReferenceEquals(cond, ife.Condition) && ReferenceEquals(then, ife.ThenBranch)
                    && ReferenceEquals(els, ife.ElseBranch)
                    ? ife : ife with { Condition = cond, ThenBranch = then, ElseBranch = els };
            }
            case MemberAccessExpr m:
            {
                var obj = Replace(m.Object, target, replacement);
                return ReferenceEquals(obj, m.Object) ? m : m with { Object = obj };
            }
            case IndexExpr ix:
            {
                var collection = Replace(ix.Collection, target, replacement);
                var index = Replace(ix.Index, target, replacement);
                return ReferenceEquals(collection, ix.Collection) && ReferenceEquals(index, ix.Index)
                    ? ix : ix with { Collection = collection, Index = index };
            }
            case RoundedExpr rounded:
            {
                var operand = Replace(rounded.Operand, target, replacement);
                var increment = rounded.Increment is null ? null : Replace(rounded.Increment, target, replacement);
                return ReferenceEquals(operand, rounded.Operand) && ReferenceEquals(increment, rounded.Increment)
                    ? rounded : rounded with { Operand = operand, Increment = increment };
            }
            case CallExpr c:
            {
                var callTarget = Replace(c.Target, target, replacement);
                var arguments = ReplaceInList(c.Arguments, target, replacement);
                return ReferenceEquals(callTarget, c.Target) && ReferenceEquals(arguments, c.Arguments)
                    ? c : c with { Target = callTarget, Arguments = arguments };
            }
            case SomeExpr se:
            {
                var value = Replace(se.Value, target, replacement);
                return ReferenceEquals(value, se.Value) ? se : se with { Value = value };
            }
            case ListExpr le:
            {
                var elements = ReplaceInList(le.Elements, target, replacement);
                return ReferenceEquals(elements, le.Elements) ? le : le with { Elements = elements };
            }
            case WithExpr we:
            {
                var baseExpr = Replace(we.Base, target, replacement);
                var assignments = ReplaceInList(we.Assignments, target, replacement);
                return ReferenceEquals(baseExpr, we.Base) && ReferenceEquals(assignments, we.Assignments)
                    ? we : we with { Base = baseExpr, Assignments = assignments };
            }
            case FieldAssignment fa:
            {
                var value = Replace(fa.Value, target, replacement);
                return ReferenceEquals(value, fa.Value) ? fa : fa with { Value = value };
            }
            case IndexedFieldAssignment ifa:
            {
                List<PathSegment>? segments = null;
                for (var i = 0; i < ifa.Segments.Count; i++)
                {
                    if (ifa.Segments[i].Index is not { } index) continue;
                    var replaced = Replace(index, target, replacement);
                    if (ReferenceEquals(replaced, index)) continue;
                    segments = CopyPrefix(ifa.Segments, ifa.Segments.Count);
                    segments[i] = ifa.Segments[i] with { Index = replaced };
                    break;
                }
                var value2 = Replace(ifa.Value, target, replacement);
                return segments is null && ReferenceEquals(value2, ifa.Value)
                    ? ifa : ifa with { Segments = segments ?? ifa.Segments, Value = value2 };
            }
            case ConstructExpr ce:
            {
                List<FieldAssignment>? assignments = null;
                for (var i = 0; i < ce.Assignments.Count; i++)
                {
                    var replaced = (FieldAssignment)Replace(ce.Assignments[i], target, replacement);
                    if (ReferenceEquals(replaced, ce.Assignments[i])) continue;
                    assignments = CopyPrefix(ce.Assignments, ce.Assignments.Count);
                    assignments[i] = replaced;
                    break;
                }
                return assignments is null ? ce : ce with { Assignments = assignments };
            }
            case MatchExpr me:
            {
                var subject = Replace(me.Subject, target, replacement);
                List<MatchArm>? arms = null;
                for (var i = 0; i < me.Arms.Count; i++)
                {
                    var arm = me.Arms[i];
                    var pattern = Replace(arm.Pattern, target, replacement);
                    var guard = arm.Guard is null ? null : Replace(arm.Guard, target, replacement);
                    var body = Replace(arm.Body, target, replacement);
                    if (ReferenceEquals(pattern, arm.Pattern) && ReferenceEquals(guard, arm.Guard)
                        && ReferenceEquals(body, arm.Body))
                    {
                        continue;
                    }
                    arms = CopyPrefix(me.Arms, me.Arms.Count);
                    arms[i] = arm with { Pattern = pattern, Guard = guard, Body = body };
                    break;
                }
                return ReferenceEquals(subject, me.Subject) && arms is null
                    ? me : me with { Subject = subject, Arms = arms ?? me.Arms };
            }
            case TableExpr te:
            {
                var inputVars = ReplaceInList(te.InputVars, target, replacement);
                List<TableRow>? rows = null;
                for (var i = 0; i < te.Rows.Count; i++)
                {
                    var row = te.Rows[i];
                    var patterns = ReplaceInList(row.Patterns, target, replacement);
                    var result = Replace(row.Result, target, replacement);
                    if (ReferenceEquals(patterns, row.Patterns) && ReferenceEquals(result, row.Result))
                        continue;
                    rows = CopyPrefix(te.Rows, te.Rows.Count);
                    rows[i] = row with { Patterns = patterns, Result = result };
                    break;
                }
                return ReferenceEquals(inputVars, te.InputVars) && rows is null
                    ? te : te with { InputVars = inputVars, Rows = rows ?? te.Rows };
            }
            case LambdaExpr la:
            {
                var body = Replace(la.Body, target, replacement);
                return ReferenceEquals(body, la.Body) ? la : la with { Body = body };
            }
            case Block bl:
            {
                var statements = ReplaceInList(bl.Statements, target, replacement);
                var trailing = bl.TrailingExpr is null ? null : Replace(bl.TrailingExpr, target, replacement);
                return ReferenceEquals(statements, bl.Statements) && ReferenceEquals(trailing, bl.TrailingExpr)
                    ? bl : bl with { Statements = statements, TrailingExpr = trailing };
            }
            case LetStatement let:
            {
                var value = Replace(let.Value, target, replacement);
                return ReferenceEquals(value, let.Value) ? let : let with { Value = value };
            }
            case ReturnStatement r:
            {
                var value = Replace(r.Value, target, replacement);
                return ReferenceEquals(value, r.Value) ? r : r with { Value = value };
            }
            case ExprStatement es:
            {
                var expression = Replace(es.Expression, target, replacement);
                return ReferenceEquals(expression, es.Expression) ? es : es with { Expression = expression };
            }
            case RejectStatement rj:
            {
                var error = Replace(rj.Error, target, replacement);
                return ReferenceEquals(error, rj.Error) ? rj : rj with { Error = error };
            }
            case EmitStatement em:
            {
                var evt = Replace(em.Event, target, replacement);
                return ReferenceEquals(evt, em.Event) ? em : em with { Event = evt };
            }
            case IfStatement ifs:
            {
                var cond = Replace(ifs.Condition, target, replacement);
                var then = (Block)Replace(ifs.ThenBlock, target, replacement);
                var els = ifs.ElseBlock is null ? null : (Block)Replace(ifs.ElseBlock, target, replacement);
                return ReferenceEquals(cond, ifs.Condition) && ReferenceEquals(then, ifs.ThenBlock)
                    && ReferenceEquals(els, ifs.ElseBlock)
                    ? ifs : ifs with { Condition = cond, ThenBlock = then, ElseBlock = els };
            }
            default:
                return node;
        }
    }

    private static IReadOnlyList<AstNode> ReplaceInList(
        IReadOnlyList<AstNode> nodes, AstNode target, AstNode replacement)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            var replaced = Replace(nodes[i], target, replacement);
            if (ReferenceEquals(replaced, nodes[i])) continue;
            var copy = CopyPrefix(nodes, nodes.Count);
            copy[i] = replaced;
            return copy;
        }
        return nodes;
    }

    private static List<T> CopyPrefix<T>(IReadOnlyList<T> source, int count)
    {
        var copy = new List<T>(count);
        for (var i = 0; i < count; i++) copy.Add(source[i]);
        return copy;
    }
}
