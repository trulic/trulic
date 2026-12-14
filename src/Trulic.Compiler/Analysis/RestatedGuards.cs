using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class RestatedGuards
{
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
            if (!guard.Negated)
                foreach (var conjunct in Conjuncts(guard.Node))
                    holding.Add(TrulicExpressionFormatter.Format(conjunct));
            else if (guard.Node is UnaryExpr { Operator: "!" } not)
                foreach (var conjunct in Conjuncts(not.Operand))
                    holding.Add(TrulicExpressionFormatter.Format(conjunct));
        }
        return holding;
    }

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

    public static bool Restates(
        AstNode check, IReadOnlyDictionary<string, BoundExpr> bindings,
        IReadOnlyDictionary<string, List<AstNode>> holding, IReadOnlyCollection<string>? unbound,
        Func<AstNode, AstNode, bool> sameName) =>
        holding.Count > 0 && Restates(check, ToSyntaxBindings(bindings), holding, unbound, sameName);

    public static bool Restates(
        BoundExpr check, IReadOnlyDictionary<string, BoundExpr> bindings,
        IReadOnlyDictionary<string, List<AstNode>> holding, IReadOnlyCollection<string>? unbound,
        Func<AstNode, AstNode, bool> sameName) =>
        holding.Count > 0 && Restates(ToSyntax(check), ToSyntaxBindings(bindings), holding, unbound, sameName);

    public static bool Restates(
        AstNode check, IReadOnlyDictionary<string, AstNode> bindings, HashSet<string> holding,
        IReadOnlyCollection<string>? unbound = null)
    {
        if (holding.Count == 0)
            return false;
        var bound = Bind(check, bindings, shadowed: new HashSet<string>(StringComparer.Ordinal), unbound);
        return bound is not null && holding.Contains(TrulicExpressionFormatter.Format(bound));
    }

    public static bool Restates(
        AstNode check, IReadOnlyDictionary<string, BoundExpr> bindings, HashSet<string> holding,
        IReadOnlyCollection<string>? unbound = null) =>
        holding.Count > 0 && Restates(check, ToSyntaxBindings(bindings), holding, unbound);

    public static bool Restates(
        BoundExpr check, IReadOnlyDictionary<string, BoundExpr> bindings, HashSet<string> holding,
        IReadOnlyCollection<string>? unbound = null) =>
        holding.Count > 0 && Restates(ToSyntax(check), ToSyntaxBindings(bindings), holding, unbound);

    public static string? Spelled(
        AstNode check, IReadOnlyDictionary<string, AstNode> bindings, IReadOnlyCollection<string>? unbound = null) =>
        Bind(check, bindings, shadowed: new HashSet<string>(StringComparer.Ordinal), unbound) is { } bound
            ? TrulicExpressionFormatter.Format(bound)
            : null;

    public static string? Spelled(
        AstNode check, IReadOnlyDictionary<string, BoundExpr> bindings, IReadOnlyCollection<string>? unbound = null) =>
        Spelled(check, ToSyntaxBindings(bindings), unbound);

    public static string? Spelled(
        BoundExpr check, IReadOnlyDictionary<string, BoundExpr> bindings, IReadOnlyCollection<string>? unbound = null) =>
        Spelled(ToSyntax(check), ToSyntaxBindings(bindings), unbound);

    private static Dictionary<string, AstNode> ToSyntaxBindings(IReadOnlyDictionary<string, BoundExpr> bindings)
    {
        var result = new Dictionary<string, AstNode>(bindings.Count, StringComparer.Ordinal);
        foreach (var pair in bindings)
            result[pair.Key] = ToSyntax(pair.Value);
        return result;
    }

    private static AstNode ToSyntax(BoundExpr expr)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        if (!unwrapped.Synthesized)
            return unwrapped.Syntax;
        return unwrapped switch
        {
            BoundFieldReference { WrittenWithSelf: true, SelfObject: { } self } field =>
                new MemberAccessExpr(ToSyntax(self), field.Name, field.Location),
            BoundFieldReference { WrittenWithSelf: true } field =>
                new QualifiedIdentifierExpr(["self", field.Name], field.Location),
            BoundReference reference => new IdentifierExpr(reference.Name, reference.Location),
            BoundPath path => new QualifiedIdentifierExpr(path.Parts, path.Location),
            BoundMemberAccess member => new MemberAccessExpr(ToSyntax(member.Object), member.Member, member.Location),
            BoundLiteral literal => new LiteralExpr(literal.Kind, literal.Value, literal.Location),
            BoundBinary binary => new BinaryExpr(ToSyntax(binary.Left), binary.Operator, ToSyntax(binary.Right), binary.Location),
            BoundUnary unary => new UnaryExpr(unary.Operator, ToSyntax(unary.Operand), unary.Location),
            BoundCall call => new CallExpr(ToSyntax(call.Callee), [.. call.Arguments.Select(ToSyntax)], call.Location),
            BoundLambda lambda => new LambdaExpr(lambda.Parameter, ToSyntax(lambda.Body), lambda.Location),
            BoundIndex index => new IndexExpr(ToSyntax(index.Collection), ToSyntax(index.Index), index.Location),
            BoundSome some => new SomeExpr(ToSyntax(some.Value), some.Location),
            BoundNone none => new NoneExpr(none.Location),
            BoundList list => new ListExpr([.. list.Elements.Select(ToSyntax)], list.Location),
            _ => unwrapped.Syntax,
        };
    }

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

    private sealed class ByIdentity : IEqualityComparer<AstNode>
    {
        public static readonly ByIdentity Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
