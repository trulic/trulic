using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The order of two <c>Option</c> values (#1148, language reference §3.10):
/// <c>None</c> is below every <c>Some</c>, and two <c>Some</c> values order
/// by their payloads. The rule applies when both operands hold one payload
/// type and that type orders. <see cref="OrderabilityAnalyzer"/> refuses any
/// other ordering with an <c>Option</c> operand with <c>TRULIC2126</c>
/// through <see cref="Judge"/>, and the emitter reads
/// <see cref="SharedType"/> for the type both operands take.
/// </summary>
internal static class OptionOrdering
{
    /// <summary>The answer for one ordering: the type both operands take when
    /// the ordering is defined, the spelling of each operand for a message,
    /// and the reason it is not defined.</summary>
    public sealed record Judgement(BoundType? Shared, string Left, string Right, string? Reason);

    /// <summary>
    /// The type both operands of an ordering take when the ordering is a
    /// defined <c>Option</c> ordering, or null.
    /// </summary>
    public static BoundType? SharedType(
        AstNode left, AstNode right, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis) =>
        Judge(left, right, typeOf, analysis) is { Reason: null, Shared: { } shared } ? shared : null;

    /// <summary>
    /// Judges an ordering when either operand is an <c>Option</c>: a typed
    /// <c>Option</c>, or a <c>Some(…)</c> or <c>None</c> with no type of its
    /// own. Null when neither is, so the scalar rule answers.
    /// <para>
    /// A <c>Some</c> or <c>None</c> with no type takes the other operand's
    /// type, and its constant payload must spell that payload type, layer by
    /// layer, by the slot rule a constant follows
    /// (<see cref="NumericNarrowingAnalyzer.ConstantSpellsSlot"/>). With no
    /// typed operand, a <c>Some</c> of a constant gives an <c>Option</c> of the
    /// constant's type. When neither side gives a type, the ordering has no
    /// payload type and is refused.
    /// </para>
    /// </summary>
    public static Judgement? Judge(
        AstNode left, AstNode right, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        var leftType = typeOf(left);
        var rightType = typeOf(right);
        var leftConstant = leftType is null && IsOptionConstant(left);
        var rightConstant = rightType is null && IsOptionConstant(right);
        if (!leftConstant && !rightConstant && !IsOption(leftType, analysis) && !IsOption(rightType, analysis))
            return null;

        if (leftConstant && rightConstant)
        {
            leftType = ConstantType(left, typeOf, analysis);
            rightType = ConstantType(right, typeOf, analysis);
            if (leftType is null && rightType is null)
                return Refuse("neither operand has a payload type");
            leftConstant = leftType is null;
            rightConstant = rightType is null;
        }

        if (leftConstant || rightConstant)
        {
            var typed = leftConstant ? rightType : leftType;
            var constant = leftConstant ? left : right;
            if (typed is null)
                return Refuse("neither operand has a payload type");
            if (!IsOption(typed, analysis))
                return Refuse("an `Option` orders only against an `Option`");
            if (!ConstantFits(constant, typed, typeOf, analysis))
                return Refuse($"`{CodeGen.TrulicExpressionFormatter.Format(constant)}` does not fit "
                              + $"`{typed.Type.Format()}`");
            leftType ??= typed;
            rightType ??= typed;
        }

        if (leftType is null || rightType is null)
            return null;
        var reason = Refusal(leftType, rightType, analysis);
        return new Judgement(reason is null ? leftType : null, Spell(left, leftType), Spell(right, rightType), reason);

        Judgement Refuse(string why) =>
            new(null, Spell(left, leftType), Spell(right, rightType), why);
    }

    /// <summary>Whether <paramref name="type"/> resolves to an
    /// <c>Option</c>.</summary>
    public static bool IsOption(BoundType? type, ModuleAnalysis analysis) =>
        type is not null && Payload(type, analysis) is not null;

    /// <summary>An operand in a message: its type, or the constant as
    /// written.</summary>
    private static string Spell(AstNode node, BoundType? type) =>
        type is not null && !IsOptionConstant(node)
            ? MapEntry.Spell(type)
            : $"`{CodeGen.TrulicExpressionFormatter.Format(node)}`";

    /// <summary>
    /// Why two typed operands, at least one an <c>Option</c>, do not order,
    /// or null when they do.
    /// </summary>
    private static string? Refusal(BoundType left, BoundType right, ModuleAnalysis analysis)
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
    /// Whether a <c>Some</c> or <c>None</c> with no type of its own fits the
    /// <c>Option</c> type <paramref name="option"/>: <c>None</c> always does,
    /// and a <c>Some</c> when its payload does, one layer at a time.
    /// </summary>
    private static bool ConstantFits(
        AstNode node, BoundType option, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        if (node is NoneExpr) return true;
        if (node is not SomeExpr some || Payload(option, analysis) is not { } payload) return false;
        if (some.Value is SomeExpr or NoneExpr)
            return IsOption(payload, analysis) && ConstantFits(some.Value, payload, typeOf, analysis);
        if (!NumericNarrowingAnalyzer.IsConstant(some.Value))
            return typeOf(some.Value) is { } valueType && ModuleAnalysis.SameType(valueType, payload);
        return analysis.ResolveBaseType(payload)?.Base is
               {
                   Identity: BoundTypeIdentity.BuiltIn { Name: var name },
                   TypeArguments.Count: 0,
               }
               && NumericNarrowingAnalyzer.ConstantSpellsSlot(some.Value, name);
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
    /// <c>Some</c>. A <c>None</c> anywhere in it gives none.</summary>
    private static BoundType? ConstantType(
        AstNode node, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        if (node is not SomeExpr some)
            return null;
        var payload = some.Value is SomeExpr or NoneExpr
            ? ConstantType(some.Value, typeOf, analysis)
            : typeOf(some.Value);
        return payload is null ? null : analysis.BuiltInType("Option", [payload], some.Location);
    }
}
