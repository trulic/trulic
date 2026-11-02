using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// A path guard that restates a check (#751): under
/// <c>if (xs.all(x =&gt; x &gt; 0)) { let p: Positives = xs; }</c> the guard is
/// the check of <c>Positives</c> with <c>value</c> read as <c>xs</c>, so the
/// landing needs no proof of it, whatever Z3 reads. A check is restated when,
/// with each name it reads bound to the expression the landing gives it (an
/// alias's <c>value</c>, a record's fields), it reads exactly as a condition
/// that holds on the path: a guard taken on its true side, a conjunct of
/// one, or the operand of a <c>!</c> taken on its false side.
/// <para>
/// The comparison is textual over the formatted source, so it is exact: a
/// guard that implies the check without restating it (<c>n &gt; 5</c> for
/// <c>value &gt;= 0</c>) is left to Z3. A bound value that would be captured
/// by a lambda in the check leaves the check unrestated.
/// </para>
/// <para>
/// Text alone does not say what a name means: an imported alias's
/// <c>check Good(value)</c> reads its own module's <c>Good</c>, and a guard
/// <c>Good(n)</c> in a module with a <c>Good</c> of its own spells the same
/// (Codex P1 on #1286). So each name the check itself writes, other than a
/// name it binds or a lambda's parameter, is asked of the caller against the
/// name at the same place in the guard, as the binder resolves both; a name
/// it cannot show to be the same declaration leaves the check to Z3.
/// </para>
/// </summary>
internal static class RestatedGuards
{
    /// <summary>
    /// The fields a <c>with</c> rebuilds through a nested or an indexed path:
    /// <c>with { Home.City: city }</c> rebuilds <c>Home</c>, and
    /// <c>with { Items[0].Balance: n }</c> rebuilds <c>Items</c>. Such a field
    /// is neither a value the <c>with</c> writes nor the field as it was, so a
    /// check that reads it has no spelling a guard can restate, on a
    /// function's <c>with</c> and on an arrow's alike (review N3, and Codex P1
    /// and round 3 on #1286). Each restated-guard shortcut reads it here, as
    /// unbound.
    /// </summary>
    public static HashSet<string> RebuiltFields(IEnumerable<AstNode> assignments)
    {
        var rebuilt = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assignment in assignments)
        {
            switch (assignment)
            {
                case FieldAssignment { Path.Count: > 1 } nested:
                    rebuilt.Add(nested.Path[0]);
                    break;
                case IndexedFieldAssignment { Segments.Count: > 0 } indexed:
                    rebuilt.Add(indexed.Segments[0].FieldName);
                    break;
            }
        }
        return rebuilt;
    }

    /// <summary>The conditions that hold where <paramref name="guards"/> do,
    /// formatted: each boolean guard on its true side split at <c>&amp;&amp;</c>,
    /// and the operand of a negated <c>!</c> guard. A pattern guard or a
    /// table row says nothing here.</summary>
    public static HashSet<string> HoldingConditions(IEnumerable<PathGuard> guards)
    {
        var holding = new HashSet<string>(StringComparer.Ordinal);
        foreach (var guard in guards)
        {
            if (guard.SubjectVar is not null || guard.RowPatterns is not null || guard.CompanionGuard is not null)
                continue;
            if (!guard.Negated)
                foreach (var conjunct in Conjuncts(guard.Node))
                    holding.Add(TrulicExpressionFormatter.Format(conjunct));
            else if (guard.Node is UnaryExpr { Operator: "!" } not)
                foreach (var conjunct in Conjuncts(not.Operand))
                    holding.Add(TrulicExpressionFormatter.Format(conjunct));
        }
        return holding;
    }

    /// <summary>The conditions <see cref="HoldingConditions"/> gives, each
    /// with the guard nodes that spell it, so a name in a restated check can
    /// be compared with the name the guard writes.</summary>
    public static Dictionary<string, List<AstNode>> HoldingNodes(IEnumerable<PathGuard> guards)
    {
        var holding = new Dictionary<string, List<AstNode>>(StringComparer.Ordinal);
        void Add(AstNode conjunct)
        {
            var text = TrulicExpressionFormatter.Format(conjunct);
            if (!holding.TryGetValue(text, out var nodes))
                holding[text] = nodes = [];
            nodes.Add(conjunct);
        }
        foreach (var guard in guards)
        {
            if (guard.SubjectVar is not null || guard.RowPatterns is not null || guard.CompanionGuard is not null)
                continue;
            if (!guard.Negated)
                foreach (var conjunct in Conjuncts(guard.Node))
                    Add(conjunct);
            else if (guard.Node is UnaryExpr { Operator: "!" } not)
                foreach (var conjunct in Conjuncts(not.Operand))
                    Add(conjunct);
        }
        return holding;
    }

    /// <summary>Whether <paramref name="check"/>, with
    /// <paramref name="bindings"/> read for the names it reads, is one of
    /// <paramref name="holding"/>, and each name the check writes names what
    /// the guard's name at the same place does: <paramref name="sameName"/>
    /// answers for a name of the check and the guard's name. A name in
    /// <paramref name="unbound"/> restates nothing (review N3).</summary>
    public static bool Restates(
        AstNode check, IReadOnlyDictionary<string, AstNode> bindings,
        IReadOnlyDictionary<string, List<AstNode>> holding, IReadOnlyCollection<string>? unbound,
        Func<AstNode, AstNode, bool> sameName)
    {
        if (holding.Count == 0)
            return false;
        var bound = Bind(check, bindings, shadowed: new HashSet<string>(StringComparer.Ordinal), unbound);
        if (bound is null || !holding.TryGetValue(TrulicExpressionFormatter.Format(bound), out var guards))
            return false;
        var written = new HashSet<AstNode>(ByIdentity.Instance);
        void Collect(AstNode node)
        {
            if (!written.Add(node))
                return;
            foreach (var child in AstWalk.Children(node))
                Collect(child);
        }
        Collect(check);
        return guards.Any(guard => Agrees(bound, guard, written, new HashSet<string>(StringComparer.Ordinal), sameName));
    }

    /// <summary>Whether <paramref name="bound"/> and <paramref name="guard"/>,
    /// which format alike, name the same things: each name of the check
    /// (<paramref name="written"/>) that a lambda does not bind is asked of
    /// <paramref name="sameName"/>. A value the landing gives is the
    /// function's own, as the guard's is, so it is read as written.</summary>
    private static bool Agrees(
        AstNode bound, AstNode guard, HashSet<AstNode> written, HashSet<string> lambdas, Func<AstNode, AstNode, bool> sameName)
    {
        bool Recurse(AstNode b, AstNode g) => Agrees(b, g, written, lambdas, sameName);
        switch (bound)
        {
            case IdentifierExpr id:
                return guard is IdentifierExpr
                    && (!written.Contains(bound) || lambdas.Contains(id.Name) || sameName(bound, guard));
            case QualifiedIdentifierExpr dotted:
                return guard is QualifiedIdentifierExpr
                    && (!written.Contains(bound) || lambdas.Contains(dotted.Parts[0]) || sameName(bound, guard));
            case LiteralExpr:
                return guard is LiteralExpr;
            case BinaryExpr binary:
                return guard is BinaryExpr other && other.Operator == binary.Operator
                    && Recurse(binary.Left, other.Left) && Recurse(binary.Right, other.Right);
            case UnaryExpr unary:
                return guard is UnaryExpr otherUnary && otherUnary.Operator == unary.Operator
                    && Recurse(unary.Operand, otherUnary.Operand);
            case MemberAccessExpr member:
                return guard is MemberAccessExpr otherMember
                    && string.Equals(otherMember.MemberName, member.MemberName, StringComparison.Ordinal)
                    && Recurse(member.Object, otherMember.Object);
            case CallExpr call:
                return guard is CallExpr otherCall && otherCall.Arguments.Count == call.Arguments.Count
                    && Recurse(call.Target, otherCall.Target)
                    && call.Arguments.Zip(otherCall.Arguments, (b, g) => (b, g)).All(pair => Recurse(pair.b, pair.g));
            case LambdaExpr lambda:
            {
                if (guard is not LambdaExpr otherLambda
                    || !string.Equals(otherLambda.Parameter, lambda.Parameter, StringComparison.Ordinal))
                    return false;
                var inner = new HashSet<string>(lambdas, StringComparer.Ordinal) { lambda.Parameter };
                return Agrees(lambda.Body, otherLambda.Body, written, inner, sameName);
            }
            default:
                // A value the landing gives, read as the guard writes it.
                return !written.Contains(bound);
        }
    }

    /// <summary>Whether <paramref name="check"/>, with
    /// <paramref name="bindings"/> read for the names it reads, is one of
    /// <paramref name="holding"/>. A name in <paramref name="unbound"/> (a
    /// record's field the landing gives no value read here) has no spelling,
    /// so a check that reads it is not restated: read bare, it would name
    /// something else where the guard stands (review N3).</summary>
    public static bool Restates(
        AstNode check, IReadOnlyDictionary<string, AstNode> bindings, HashSet<string> holding,
        IReadOnlyCollection<string>? unbound = null)
    {
        if (holding.Count == 0)
            return false;
        var bound = Bind(check, bindings, shadowed: new HashSet<string>(StringComparer.Ordinal), unbound);
        return bound is not null && holding.Contains(TrulicExpressionFormatter.Format(bound));
    }

    /// <summary><paramref name="check"/> as source, with
    /// <paramref name="bindings"/> read for the names it reads: the guard
    /// that restates it. Null where a form is not read here, or where it
    /// reads a name in <paramref name="unbound"/>.</summary>
    public static string? Spelled(
        AstNode check, IReadOnlyDictionary<string, AstNode> bindings, IReadOnlyCollection<string>? unbound = null) =>
        Bind(check, bindings, shadowed: new HashSet<string>(StringComparer.Ordinal), unbound) is { } bound
            ? TrulicExpressionFormatter.Format(bound)
            : null;

    private static bool Mentions(AstNode node, string name) => node switch
    {
        IdentifierExpr id => string.Equals(id.Name, name, StringComparison.Ordinal),
        QualifiedIdentifierExpr dotted => string.Equals(dotted.Parts[0], name, StringComparison.Ordinal),
        _ => AstWalk.Children(node).Any(child => Mentions(child, name)),
    };

    private static IEnumerable<AstNode> Conjuncts(AstNode condition) =>
        condition is BinaryExpr { Operator: "&&" } and
            ? Conjuncts(and.Left).Concat(Conjuncts(and.Right))
            : [condition];

    /// <summary><paramref name="node"/> with each bound name replaced, or
    /// null where a lambda shadows a bound name or a form is not read
    /// here.</summary>
    private static AstNode? Bind(
        AstNode node, IReadOnlyDictionary<string, AstNode> bindings, HashSet<string> shadowed,
        IReadOnlyCollection<string>? unbound)
    {
        AstNode? Recurse(AstNode child) => Bind(child, bindings, shadowed, unbound);

        switch (node)
        {
            case IdentifierExpr id when !shadowed.Contains(id.Name) && unbound?.Contains(id.Name) == true:
                return null;
            case QualifiedIdentifierExpr dotted when !shadowed.Contains(dotted.Parts[0]) && unbound?.Contains(dotted.Parts[0]) == true:
                return null;
            case IdentifierExpr id when !shadowed.Contains(id.Name) && bindings.TryGetValue(id.Name, out var value):
                // Inside a lambda, a value that names the lambda's parameter
                // would be captured by it.
                return shadowed.Any(name => Mentions(value, name)) ? null : value;
            case IdentifierExpr or LiteralExpr:
                return node;
            case QualifiedIdentifierExpr dotted when dotted.Parts.Count > 1
                && !shadowed.Contains(dotted.Parts[0]) && bindings.TryGetValue(dotted.Parts[0], out var head)
                && !shadowed.Any(name => Mentions(head, name)):
                // `Items.Length` with `Items` bound to `o.Items` reads `o.Items.Length`.
                return head switch
                {
                    IdentifierExpr name => dotted with { Parts = [name.Name, .. dotted.Parts.Skip(1)] },
                    QualifiedIdentifierExpr qualified => dotted with { Parts = [.. qualified.Parts, .. dotted.Parts.Skip(1)] },
                    _ => dotted.Parts.Skip(1).Aggregate(head, (receiver, part) => new MemberAccessExpr(receiver, part, dotted.Location)),
                };
            case QualifiedIdentifierExpr dotted when dotted.Parts.Count > 1 && bindings.ContainsKey(dotted.Parts[0])
                && !shadowed.Contains(dotted.Parts[0]):
                return null;
            case QualifiedIdentifierExpr:
                return node;
            case BinaryExpr binary:
                return Recurse(binary.Left) is { } left && Recurse(binary.Right) is { } right
                    ? binary with { Left = left, Right = right }
                    : null;
            case UnaryExpr unary:
                return Recurse(unary.Operand) is { } operand ? unary with { Operand = operand } : null;
            case MemberAccessExpr member:
                return Recurse(member.Object) is { } receiver ? member with { Object = receiver } : null;
            case CallExpr call:
            {
                if (Recurse(call.Target) is not { } target)
                    return null;
                var arguments = new List<AstNode>(call.Arguments.Count);
                foreach (var argument in call.Arguments)
                {
                    if (Recurse(argument) is not { } bound)
                        return null;
                    arguments.Add(bound);
                }
                return call with { Target = target, Arguments = arguments };
            }
            case LambdaExpr lambda:
            {
                // A lambda's parameter hides a binding of its name in its body.
                var inner = new HashSet<string>(shadowed, StringComparer.Ordinal) { lambda.Parameter };
                return Bind(lambda.Body, bindings, inner, unbound) is { } body ? lambda with { Body = body } : null;
            }
            default:
                return null;
        }
    }

    /// <summary>Reference identity. netstandard2.0 has no
    /// <c>ReferenceEqualityComparer</c>.</summary>
    private sealed class ByIdentity : IEqualityComparer<AstNode>
    {
        public static readonly ByIdentity Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
