using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The order of two <c>Option</c> values (#1148, language reference §3.10):
/// <c>None</c> is below every <c>Some</c>, and two <c>Some</c> values order
/// by their payloads. The rule applies when both operands hold one payload
/// type and that type orders. <see cref="OrderabilityAnalyzer"/> refuses any
/// other <c>Option</c> ordering with <c>TRULIC2126</c>, and the emitter reads
/// <see cref="SharedType"/> for the type both operands take.
/// </summary>
internal static class OptionOrdering
{
    /// <summary>
    /// The type both operands of an ordering take when either is an
    /// <c>Option</c>, or null. A <c>Some</c> of a constant and a <c>None</c>
    /// have no type of their own and take the other operand's. With no typed
    /// operand, a <c>Some</c> of a constant gives an <c>Option</c> of the
    /// constant's type.
    /// </summary>
    public static BoundType? SharedType(
        AstNode left, AstNode right, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        var (leftType, rightType) = OperandTypes(left, right, typeOf, analysis);
        return IsOption(leftType, analysis) ? leftType
            : IsOption(rightType, analysis) ? rightType
            : null;
    }

    /// <summary>
    /// The operand types the rule judges: each operand's own type, or, when
    /// neither has one, the type a <c>Some</c> of a constant gives. A
    /// <c>Some</c> or <c>None</c> that still has none takes the other side's
    /// <c>Option</c> type.
    /// </summary>
    public static (BoundType? Left, BoundType? Right) OperandTypes(
        AstNode left, AstNode right, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        var leftType = typeOf(left);
        var rightType = typeOf(right);
        if (leftType is null && rightType is null)
        {
            leftType = ConstantType(left, typeOf, analysis);
            rightType = ConstantType(right, typeOf, analysis);
        }
        if (leftType is null && IsOptionConstant(left) && IsOption(rightType, analysis))
            leftType = rightType;
        if (rightType is null && IsOptionConstant(right) && IsOption(leftType, analysis))
            rightType = leftType;
        return (leftType, rightType);
    }

    /// <summary>Whether <paramref name="type"/> resolves to an
    /// <c>Option</c>.</summary>
    public static bool IsOption(BoundType? type, ModuleAnalysis analysis) =>
        type is not null && Payload(type, analysis) is not null;

    /// <summary>
    /// Why two operands, at least one an <c>Option</c>, do not order, or null
    /// when they do. The answer completes the sentence of the refusal.
    /// </summary>
    public static string? Refusal(BoundType left, BoundType right, ModuleAnalysis analysis)
    {
        var leftPayload = Payload(left, analysis);
        var rightPayload = Payload(right, analysis);
        if (leftPayload is null || rightPayload is null)
            return "an `Option` orders only against an `Option`";
        if (!ModuleAnalysis.SameType(leftPayload, rightPayload))
            return "the payload types differ";
        if (Payload(leftPayload, analysis) is not null)
            return Refusal(leftPayload, rightPayload, analysis);
        return Orders(leftPayload, analysis)
            ? null
            : $"{MapEntry.Spell(leftPayload)} has no order";
    }

    /// <summary>
    /// Whether a payload orders: its base is a built-in scalar over which
    /// <c>a &lt; b</c> is defined, by the tables the bare operator reads.
    /// </summary>
    private static bool Orders(BoundType payload, ModuleAnalysis analysis)
    {
        if (analysis.ResolveBaseType(payload)?.Base is not
            {
                Identity: BoundTypeIdentity.BuiltIn { Name: var name },
                TypeArguments.Count: 0,
            })
        {
            return false;
        }
        return ExpressionTypes.IsTemporalBase(name)
            ? ExpressionTypes.ClassifyTemporalArithmetic("<", name, name).Result is not null
            : ExpressionTypes.ClassifyScalarArithmetic("<", name, name).Result is not null;
    }

    private static BoundType? Payload(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base is
        {
            Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
            TypeArguments: [var payload],
        }
            ? payload
            : null;

    private static bool IsOptionConstant(AstNode node) => node is SomeExpr or NoneExpr;

    /// <summary>The <c>Option</c> type a <c>Some</c> of a constant gives
    /// alone: an <c>Option</c> of the constant's type, one layer for each
    /// <c>Some</c>.</summary>
    private static BoundType? ConstantType(
        AstNode node, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        if (node is not SomeExpr some)
            return null;
        var payload = some.Value is SomeExpr
            ? ConstantType(some.Value, typeOf, analysis)
            : typeOf(some.Value);
        return payload is null ? null : analysis.BuiltInType("Option", [payload], some.Location);
    }
}
