using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Where a transition reads a field of its host through <c>self</c>. In a scope that binds no <c>self</c>, the host's
/// fields are in scope by name, so <c>self.Field</c> reads the field <c>Field</c> and <c>self.Field.Member</c> reads
/// <c>Member</c> off it. A reader of such a scope takes these reads as the field reads they are, with the field's name
/// as the head of the path.
/// </summary>
internal static class SelfFieldReads
{
    /// <summary>The field path <paramref name="node"/> reads through <c>self</c>, the field first: <c>[Field]</c> for
    /// <c>self.Field</c> and <c>[Field, Member]</c> for <c>self.Field.Member</c>; null when it reads none.</summary>
    internal static IReadOnlyList<string>? PathOf(AstNode? node) => node switch
    {
        QualifiedIdentifierExpr { Parts.Count: >= 2 } path when path.Parts[0] == "self" => Tail(path.Parts),
        MemberAccessExpr { Object: IdentifierExpr { Name: "self" }, MemberName: var field } => [field],
        _ => null,
    };

    /// <summary>The field <paramref name="node"/> reads as a whole through <c>self</c>, or null.</summary>
    internal static string? FieldOf(AstNode? node) => PathOf(node) is [var field] ? field : null;

    /// <summary>
    /// Collects into <paramref name="into"/> the names <paramref name="node"/> reads at the head of a name or a path,
    /// as <see cref="FreeIdentifiers.CollectHeads"/> does, with each read through <c>self</c> headed by its field.
    /// </summary>
    internal static void CollectHeads(AstNode? node, ISet<string> into)
    {
        if (node is null) return;
        if (PathOf(node) is { } path)
        {
            into.Add(path[0]);
            return;
        }
        switch (node)
        {
            case IdentifierExpr id:
                into.Add(id.Name);
                return;
            case QualifiedIdentifierExpr q:
                if (q.Parts.Count > 0) into.Add(q.Parts[0]);
                return;
        }
        foreach (var child in AstWalk.Children(node))
            CollectHeads(child, into);
    }

    /// <summary>Whether <paramref name="predicate"/> holds for a name <see cref="CollectHeads"/> collects from
    /// <paramref name="node"/>.</summary>
    internal static bool ReferencesAny(AstNode? node, System.Func<string, bool> predicate)
    {
        var heads = new HashSet<string>(System.StringComparer.Ordinal);
        CollectHeads(node, heads);
        foreach (var head in heads)
            if (predicate(head)) return true;
        return false;
    }

    /// <summary>
    /// <paramref name="node"/> with each read through <c>self</c> spelled by its field's name, for a reader that compares
    /// or spells an operand: <c>self.Field</c> becomes <c>Field</c> and <c>self.Field.Member</c> becomes
    /// <c>Field.Member</c>. The expressions around such a read are rebuilt, and a <c>match</c> arm's pattern and any
    /// node that reads no field through <c>self</c> stay as written.
    /// </summary>
    internal static AstNode ByName(AstNode node)
    {
        switch (node)
        {
            case var _ when PathOf(node) is { } path:
                return path.Count == 1
                    ? new IdentifierExpr(path[0], node.Location)
                    : new QualifiedIdentifierExpr(path, node.Location);
            case BinaryExpr binary:
            {
                var left = ByName(binary.Left);
                var right = ByName(binary.Right);
                return Same(left, binary.Left) && Same(right, binary.Right)
                    ? binary
                    : binary with { Left = left, Right = right };
            }
            case UnaryExpr unary:
            {
                var operand = ByName(unary.Operand);
                return Same(operand, unary.Operand) ? unary : unary with { Operand = operand };
            }
            case MemberAccessExpr member:
            {
                var target = ByName(member.Object);
                return Same(target, member.Object) ? member : member with { Object = target };
            }
            case IndexExpr index:
            {
                var collection = ByName(index.Collection);
                var at = ByName(index.Index);
                return Same(collection, index.Collection) && Same(at, index.Index)
                    ? index
                    : index with { Collection = collection, Index = at };
            }
            case RoundedExpr rounded:
            {
                var operand = ByName(rounded.Operand);
                var increment = rounded.Increment is null ? null : ByName(rounded.Increment);
                return Same(operand, rounded.Operand) && Same(increment, rounded.Increment)
                    ? rounded
                    : rounded with { Operand = operand, Increment = increment };
            }
            case CallExpr call:
            {
                var target = ByName(call.Target);
                var arguments = ByName(call.Arguments);
                return Same(target, call.Target) && arguments is null
                    ? call
                    : call with { Target = target, Arguments = arguments ?? call.Arguments };
            }
            case IfExpr branch:
            {
                var condition = ByName(branch.Condition);
                var then = ByName(branch.ThenBranch);
                var otherwise = ByName(branch.ElseBranch);
                return Same(condition, branch.Condition) && Same(then, branch.ThenBranch)
                    && Same(otherwise, branch.ElseBranch)
                    ? branch
                    : branch with { Condition = condition, ThenBranch = then, ElseBranch = otherwise };
            }
            case SomeExpr some:
            {
                var value = ByName(some.Value);
                return Same(value, some.Value) ? some : some with { Value = value };
            }
            // A pattern is matched as written; only a guard and a body read values.
            case MatchExpr match:
            {
                var subject = ByName(match.Subject);
                var arms = ByName(match.Arms);
                return Same(subject, match.Subject) && arms is null
                    ? match
                    : match with { Subject = subject, Arms = arms ?? match.Arms };
            }
            case MatchArm arm:
            {
                var guard = arm.Guard is null ? null : ByName(arm.Guard);
                var body = ByName(arm.Body);
                return Same(guard, arm.Guard) && Same(body, arm.Body) ? arm : arm with { Guard = guard, Body = body };
            }
            case TableExpr table:
            {
                var inputs = ByName(table.InputVars);
                var rows = ByName(table.Rows);
                return inputs is null && rows is null
                    ? table
                    : table with { InputVars = inputs ?? table.InputVars, Rows = rows ?? table.Rows };
            }
            case TableRow row:
            {
                var result = ByName(row.Result);
                return Same(result, row.Result) ? row : row with { Result = result };
            }
            case ListExpr list:
            {
                var elements = ByName(list.Elements);
                return elements is null ? list : list with { Elements = elements };
            }
            case LambdaExpr lambda:
            {
                var body = ByName(lambda.Body);
                return Same(body, lambda.Body) ? lambda : lambda with { Body = body };
            }
            case WithExpr with:
            {
                var target = ByName(with.Base);
                var assignments = ByName(with.Assignments);
                return Same(target, with.Base) && assignments is null
                    ? with
                    : with with { Base = target, Assignments = assignments ?? with.Assignments };
            }
            case FieldAssignment assignment:
            {
                var value = ByName(assignment.Value);
                return Same(value, assignment.Value) ? assignment : assignment with { Value = value };
            }
            case Block block:
            {
                var statements = ByName(block.Statements);
                var trailing = block.TrailingExpr is null ? null : ByName(block.TrailingExpr);
                return statements is null && Same(trailing, block.TrailingExpr)
                    ? block
                    : block with { Statements = statements ?? block.Statements, TrailingExpr = trailing };
            }
            case ExprStatement statement:
            {
                var expression = ByName(statement.Expression);
                return Same(expression, statement.Expression) ? statement : statement with { Expression = expression };
            }
            case ReturnStatement statement:
            {
                var value = ByName(statement.Value);
                return Same(value, statement.Value) ? statement : statement with { Value = value };
            }
            default:
                return node;
        }
    }

    private static bool Same(AstNode? a, AstNode? b) => ReferenceEquals(a, b);

    // Each of `nodes` by name, or null when that leaves every one as written.
    private static List<T>? ByName<T>(IReadOnlyList<T> nodes) where T : AstNode
    {
        List<T>? read = null;
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = (T)ByName(nodes[i]);
            if (read is null && Same(node, nodes[i])) continue;
            if (read is null)
            {
                read = new List<T>(nodes.Count);
                for (var j = 0; j < i; j++) read.Add(nodes[j]);
            }
            read.Add(node);
        }
        return read;
    }

    private static List<string> Tail(IReadOnlyList<string> parts)
    {
        var tail = new List<string>(parts.Count - 1);
        for (var i = 1; i < parts.Count; i++) tail.Add(parts[i]);
        return tail;
    }
}
