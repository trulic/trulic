using System;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal static class ConstantListJoin
{
    private abstract record Shape;

    private sealed record Hole : Shape;

    private sealed record Known(BoundType Type) : Shape;

    private sealed record Wrap(string Name, Shape Argument) : Shape;

    private const string DefaultElement = "Integer";

    public static BoundType? Join(
        SyntaxView left, SyntaxView right, Func<SyntaxView, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        if (ShapeOf(left, typeOf) is not Wrap { Name: "List" } leftShape
            || ShapeOf(right, typeOf) is not Wrap { Name: "List" } rightShape
            || Join(leftShape, rightShape) is not { } joined)
        {
            return null;
        }
        return Fill(joined, left.Location, analysis);
    }

    private static Shape? ShapeOf(SyntaxView node, Func<SyntaxView, BoundType?> typeOf)
    {
        if (typeOf(node) is { } type)
            return FromType(type);
        switch (node)
        {
            case ParenthesizedExpressionSyntax { Expression: { } inner }:
                return ShapeOf(inner, typeOf);
            case NoneExpressionSyntax or NameExpressionSyntax { Name: "None" } or LiteralExpressionSyntax { LiteralKind: LiteralKind.None }:
                return new Wrap("Option", new Hole());
            case SomeExpressionSyntax { Value: { } val }:
                return ShapeOf(val, typeOf) is { } payload ? new Wrap("Option", payload) : null;
            case ListExpressionSyntax list:
            {
                Shape? element = new Hole();
                foreach (var item in list.Elements)
                {
                    if (element is null || ShapeOf(item, typeOf) is not { } itemShape)
                        return null;
                    element = Join(element, itemShape);
                }
                return element is null ? null : new Wrap("List", element);
            }
            case ExpressionStatementSyntax { Expression: { } expr }:
                return ShapeOf(expr, typeOf);
            case ConditionalExpressionSyntax { ThenBranch: { } thenBranch, ElseBranch: { } elseBranch }:
                return ShapeOf(thenBranch, typeOf) is { } thenShape
                    && ShapeOf(elseBranch, typeOf) is { } elseShape
                    ? Join(thenShape, elseShape)
                    : null;
            case MatchExpressionSyntax match:
            {
                Shape? joined = new Hole();
                foreach (var arm in match.Arms)
                {
                    if (joined is null || arm.Body is not { } body || ShapeOf(body, typeOf) is not { } armShape)
                        return null;
                    joined = Join(joined, armShape);
                }
                return joined;
            }
            case CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts: ["List", "Repeat"] }, Arguments.Count: 2 } repeat:
                return ShapeOf(repeat.Arguments[0], typeOf) is { } repeated ? new Wrap("List", repeated) : null;
            default:
                return null;
        }
    }

    private static Shape FromType(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" } builtIn, TypeArguments: [var argument] }
            ? new Wrap(builtIn.Name, FromType(argument))
            : new Known(type);

    private static Shape? Join(Shape left, Shape right) => (left, right) switch
    {
        (Hole, _) => right,
        (_, Hole) => left,
        (Known a, Known b) when ModuleAnalysis.SameType(a.Type, b.Type) => a,
        (Known a, Known b) when NumericJoin(a.Type, b.Type) is { } numeric => new Known(numeric),
        (Wrap a, Wrap b) when a.Name == b.Name && Join(a.Argument, b.Argument) is { } argument =>
            new Wrap(a.Name, argument),
        _ => null,
    };

    private static BoundType? NumericJoin(BoundType left, BoundType right) =>
        left.Identity is BoundTypeIdentity.BuiltIn { Name: var from }
        && right.Identity is BoundTypeIdentity.BuiltIn { Name: var to }
        && ConversionLattice.IsNumeric(from) && ConversionLattice.IsNumeric(to)
        && ConversionLattice.NumericJoin(from, to) is { } common
            ? BoundType.Made(common, new BoundTypeIdentity.BuiltIn(common), [], left.Location)
            : null;

    private static BoundType Fill(Shape shape, SourceLocation location, ModuleAnalysis analysis) => shape switch
    {
        Known known => known.Type,
        Wrap wrap => analysis.BuiltInType(wrap.Name, [Fill(wrap.Argument, location, analysis)], location),
        _ => analysis.BuiltInType(DefaultElement, location),
    };
}
