using System;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The list type of an equality between two list builders when no slot and
/// neither side gives one, as in <c>[None] == [Some(1)]</c> (#1145). The
/// element types of both sides join; a hole no element fills (<c>[]</c>, the
/// payload of <c>None</c>) takes <c>Integer</c>. So <c>[None] == [Some(1)]</c>
/// compares as <c>List&lt;Option&lt;Integer&gt;&gt;</c> and <c>[] == []</c> as
/// <c>List&lt;Integer&gt;</c>. Language reference §3.7.5 states the rule.
/// </summary>
internal static class ConstantListJoin
{
    private abstract record Shape;

    private sealed record Hole : Shape;

    private sealed record Known(BoundType Type) : Shape;

    /// <summary>A built-in <c>List</c> or <c>Option</c> over one argument.</summary>
    private sealed record Wrap(string Name, Shape Argument) : Shape;

    private const string DefaultElement = "Integer";

    /// <summary>
    /// The joined list type of <paramref name="left"/> and
    /// <paramref name="right"/>, or null when a side is no list or the
    /// element types do not join. <paramref name="typeOf"/> gives the type the
    /// binder gave a node, or null.
    /// </summary>
    public static BoundType? Join(
        AstNode left, AstNode right, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        if (ShapeOf(left, typeOf) is not Wrap { Name: "List" } leftShape
            || ShapeOf(right, typeOf) is not Wrap { Name: "List" } rightShape
            || Join(leftShape, rightShape) is not { } joined)
        {
            return null;
        }
        return Fill(joined, left.Location, analysis);
    }

    private static Shape? ShapeOf(AstNode node, Func<AstNode, BoundType?> typeOf)
    {
        if (typeOf(node) is { } type)
            return FromType(type);
        switch (node)
        {
            case NoneExpr or IdentifierExpr { Name: "None" } or LiteralExpr { Kind: LiteralKind.None }:
                return new Wrap("Option", new Hole());
            case SomeExpr some:
                return ShapeOf(some.Value, typeOf) is { } payload ? new Wrap("Option", payload) : null;
            case ListExpr list:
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
            case CallExpr { Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] }, Arguments.Count: 2 } repeat:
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
        (Known a, Known b) when IsWholeOrDecimal(a.Type) && IsWholeOrDecimal(b.Type) =>
            IsDecimal(a.Type) ? a : b,
        (Wrap a, Wrap b) when a.Name == b.Name && Join(a.Argument, b.Argument) is { } argument =>
            new Wrap(a.Name, argument),
        _ => null,
    };

    private static bool IsWholeOrDecimal(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: "Integer" or "Decimal" };

    private static bool IsDecimal(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: "Decimal" };

    private static BoundType Fill(Shape shape, SourceLocation location, ModuleAnalysis analysis) => shape switch
    {
        Known known => known.Type,
        Wrap wrap => analysis.BuiltInType(wrap.Name, [Fill(wrap.Argument, location, analysis)], location),
        _ => analysis.BuiltInType(DefaultElement, location),
    };
}
