using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

internal static class RestatedGuards
{
    public static HashSet<string> RebuiltFields(IEnumerable<BoundExpr> assignments)
    {
        var rebuilt = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assignment in assignments)
        {
            switch (HirBinder.Unwrap(assignment))
            {
                case BoundFieldInit { Path.Length: > 1 } nested:
                    rebuilt.Add(nested.Path[0]);
                    break;
                case BoundIndexedFieldUpdate { Segments.Length: > 0 } indexed:
                    rebuilt.Add(indexed.Segments[0].Field);
                    break;
            }
        }
        return rebuilt;
    }

    public static HashSet<string> HoldingConditions(IEnumerable<PathGuard> guards)
    {
        var holding = new HashSet<string>(StringComparer.Ordinal);
        foreach (var guard in guards)
        {
            if (guard.SubjectVar is not null || guard.RowPatterns is not null || guard.CompanionGuard is not null)
                continue;
            var expr = HirBinder.Unwrap(OptionPresence.LiftExpression(guard.Node));
            if (!guard.Negated)
                foreach (var conjunct in Conjuncts(expr))
                    holding.Add(AstShape.Format(conjunct));
            else if (expr is BoundUnary { Operator: "!" } not)
                foreach (var conjunct in Conjuncts(not.Operand))
                    holding.Add(AstShape.Format(conjunct));
        }
        return holding;
    }

    public static Dictionary<string, List<BoundExpr>> HoldingNodes(IEnumerable<PathGuard> guards)
    {
        var holding = new Dictionary<string, List<BoundExpr>>(StringComparer.Ordinal);
        void Add(BoundExpr conjunct)
        {
            var text = AstShape.Format(conjunct);
            if (!holding.TryGetValue(text, out var nodes))
                holding[text] = nodes = [];
            nodes.Add(conjunct);
        }
        foreach (var guard in guards)
        {
            if (guard.SubjectVar is not null || guard.RowPatterns is not null || guard.CompanionGuard is not null)
                continue;
            var expr = HirBinder.Unwrap(OptionPresence.LiftExpression(guard.Node));
            if (!guard.Negated)
                foreach (var conjunct in Conjuncts(expr))
                    Add(conjunct);
            else if (expr is BoundUnary { Operator: "!" } not)
                foreach (var conjunct in Conjuncts(not.Operand))
                    Add(conjunct);
        }
        return holding;
    }

    public static bool Restates(
        BoundExpr check, IReadOnlyDictionary<string, BoundExpr> bindings,
        IReadOnlyDictionary<string, List<BoundExpr>> holding, IReadOnlyCollection<string>? unbound,
        Func<BoundExpr, BoundExpr, bool> sameName)
    {
        if (holding.Count == 0)
            return false;
        var root = HirBinder.Unwrap(check);
        var bound = Bind(root, bindings, new HashSet<string>(StringComparer.Ordinal), unbound);
        if (bound is null || !holding.TryGetValue(AstShape.Format(bound), out var guards))
            return false;
        var written = new HashSet<BoundNode>(HirWalk.DescendantsAndSelf(root), ByBoundIdentity.Instance);
        return guards.Any(guard => Agrees(
            bound, guard, written,
            new HashSet<string>(StringComparer.Ordinal), sameName));
    }

    public static string? Spelled(
        BoundExpr check, IReadOnlyDictionary<string, BoundExpr> bindings, IReadOnlyCollection<string>? unbound = null) =>
        Bind(HirBinder.Unwrap(check), bindings, new HashSet<string>(StringComparer.Ordinal), unbound) is { } bound
            ? AstShape.Format(bound)
            : null;

    private static bool Agrees(
        BoundExpr bound, BoundExpr guard, HashSet<BoundNode> written, HashSet<string> lambdas,
        Func<BoundExpr, BoundExpr, bool> sameName)
    {
        bound = HirBinder.Unwrap(bound);
        guard = HirBinder.Unwrap(guard);
        bool Recurse(BoundExpr b, BoundExpr g) => Agrees(b, g, written, lambdas, sameName);

        if (AsDottedParts(bound) is { } boundParts)
        {
            return AsDottedParts(guard) is not null
                && (!written.Contains(bound) || lambdas.Contains(boundParts[0]) || sameName(bound, guard));
        }

        switch (bound)
        {
            case BoundReference reference:
                return guard is BoundReference && AsDottedParts(guard) is null
                    && (!written.Contains(bound) || lambdas.Contains(reference.Name) || sameName(bound, guard));
            case BoundLiteral:
                return guard is BoundLiteral;
            case BoundBinary binary:
                return guard is BoundBinary other && other.Operator == binary.Operator
                    && Recurse(binary.Left, other.Left) && Recurse(binary.Right, other.Right);
            case BoundUnary unary:
                return guard is BoundUnary otherUnary && otherUnary.Operator == unary.Operator
                    && Recurse(unary.Operand, otherUnary.Operand);
            case BoundMemberAccess member:
                return guard is BoundMemberAccess otherMember
                    && string.Equals(otherMember.Member, member.Member, StringComparison.Ordinal)
                    && Recurse(member.Object, otherMember.Object);
            case BoundCall call:
                return guard is BoundCall otherCall && otherCall.Arguments.Length == call.Arguments.Length
                    && Recurse(call.Callee, otherCall.Callee)
                    && call.Arguments.Zip(otherCall.Arguments, (b, g) => (b, g)).All(pair => Recurse(pair.b, pair.g));
            case BoundLambda lambda:
            {
                // Agrees compares expressions only, so a block body is never taken as the same as another.
                if (guard is not BoundLambda otherLambda || lambda.HasBlockBody || otherLambda.HasBlockBody
                    || !otherLambda.ParameterNames.SequenceEqual(lambda.ParameterNames, StringComparer.Ordinal))
                    return false;
                var inner = new HashSet<string>(lambdas, StringComparer.Ordinal);
                inner.UnionWith(lambda.ParameterNames);
                return Agrees(lambda.Body, otherLambda.Body, written, inner, sameName);
            }
            default:
                // A value the landing gives, read as the guard writes it.
                return !written.Contains(bound);
        }
    }

    private static bool Mentions(BoundNode node, string name)
    {
        foreach (var current in HirWalk.DescendantsAndSelf(node))
        {
            if (current is BoundExpr expr && AsDottedParts(expr) is { } parts)
            {
                if (string.Equals(parts[0], name, StringComparison.Ordinal))
                    return true;
            }
            else if (current is BoundReference { SelfObject: { } selfObj })
            {
                if (Mentions(selfObj, name))
                    return true;
            }
            else if (current is BoundReference reference)
            {
                if (string.Equals(reference.Name, name, StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    private static IEnumerable<BoundExpr> Conjuncts(BoundExpr condition) =>
        HirBinder.Unwrap(condition) is BoundBinary { Operator: "&&" } and
            ? Conjuncts(and.Left).Concat(Conjuncts(and.Right))
            : [HirBinder.Unwrap(condition)];

    private static BoundExpr? Bind(
        BoundExpr node, IReadOnlyDictionary<string, BoundExpr> bindings, HashSet<string> shadowed,
        IReadOnlyCollection<string>? unbound)
    {
        node = HirBinder.Unwrap(node);
        BoundExpr? Recurse(BoundExpr child) => Bind(child, bindings, shadowed, unbound);

        if (AsDottedParts(node) is { } dottedParts)
        {
            var first = dottedParts[0];
            if (!shadowed.Contains(first) && unbound?.Contains(first) == true)
                return null;
            if (dottedParts.Count > 1 && !shadowed.Contains(first) && bindings.TryGetValue(first, out var rawHead))
            {
                var head = HirBinder.Unwrap(rawHead);
                if (shadowed.Any(name => Mentions(head, name)))
                    return null;
                // `Items.Length` with `Items` bound to `o.Items` reads `o.Items.Length`.
                if (AsDottedParts(head) is { } headParts)
                {
                    return new BoundPath(
                        Synthesis.NoSyntax, null, [.. headParts, .. dottedParts.Skip(1)], null, null)
                    {
                        Synthesized = true,
                        SynthesizedAt = node.Location,
                    };
                }
                if (head is BoundReference headRef)
                {
                    return new BoundPath(
                        Synthesis.NoSyntax, null, [headRef.Name, .. dottedParts.Skip(1)], null, null)
                    {
                        Synthesized = true,
                        SynthesizedAt = node.Location,
                    };
                }
                BoundExpr receiver = head;
                for (var i = 1; i < dottedParts.Count; i++)
                {
                    receiver = new BoundMemberAccess(Synthesis.NoSyntax, null, receiver, dottedParts[i], null)
                    {
                        Synthesized = true,
                        SynthesizedAt = node.Location,
                    };
                }
                return receiver;
            }
            return node;
        }

        switch (node)
        {
            case BoundReference { SelfObject: { } self } selfMember:
                return Recurse(self) is { } boundSelf
                    ? ReferenceEquals(boundSelf, self)
                        ? node
                        : new BoundMemberAccess(Synthesis.NoSyntax, null, boundSelf, selfMember.Name, null)
                        {
                            Synthesized = true,
                            SynthesizedAt = node.Location,
                        }
                    : null;
            case BoundReference id when !shadowed.Contains(id.Name) && unbound?.Contains(id.Name) == true:
                return null;
            case BoundReference id when !shadowed.Contains(id.Name) && bindings.TryGetValue(id.Name, out var value):
            {
                var unwrappedValue = HirBinder.Unwrap(value);
                return shadowed.Any(name => Mentions(unwrappedValue, name)) ? null : unwrappedValue;
            }
            case BoundReference or BoundLiteral:
                return node;
            case BoundBinary binary:
                return Recurse(binary.Left) is { } left && Recurse(binary.Right) is { } right
                    ? binary with { Left = left, Right = right, Synthesized = true, SynthesizedAt = binary.Location }
                    : null;
            case BoundUnary unary:
                return Recurse(unary.Operand) is { } operand
                    ? unary with { Operand = operand, Synthesized = true, SynthesizedAt = unary.Location }
                    : null;
            case BoundMemberAccess member:
                return Recurse(member.Object) is { } receiver
                    ? member with { Object = receiver, Synthesized = true, SynthesizedAt = member.Location }
                    : null;
            case BoundCall call:
            {
                if (Recurse(call.Callee) is not { } target)
                    return null;
                var arguments = ImmutableArray.CreateBuilder<BoundExpr>(call.Arguments.Length);
                foreach (var argument in call.Arguments)
                {
                    if (Recurse(argument) is not { } bound)
                        return null;
                    arguments.Add(bound);
                }
                return call with
                {
                    Callee = target,
                    Arguments = arguments.MoveToImmutable(),
                    Synthesized = true,
                    SynthesizedAt = call.Location,
                };
            }
            case BoundLambda lambda:
            {
                // A lambda's parameter hides a binding of its name in its body.
                var inner = new HashSet<string>(shadowed, StringComparer.Ordinal);
                inner.UnionWith(lambda.ParameterNames);
                return Bind(lambda.Body, bindings, inner, unbound) is { } body
                    ? lambda with { Body = body, Synthesized = true, SynthesizedAt = lambda.Location }
                    : null;
            }
            default:
                return null;
        }
    }

    private static IReadOnlyList<string>? AsDottedParts(BoundExpr expr) => expr switch
    {
        BoundPath path => path.Parts,
        BoundFieldReference { WrittenWithSelf: true, SelfObject: null, Name: var field } => ["self", field],
        BoundMemberAccess { Synthesized: false, WrittenPath: { } parts } => parts,
        _ => null,
    };

    private sealed class ByBoundIdentity : IEqualityComparer<BoundNode>
    {
        public static readonly ByBoundIdentity Instance = new();
        public bool Equals(BoundNode? x, BoundNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(BoundNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
