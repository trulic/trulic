using System.Globalization;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// What a <see cref="RoundedExpr"/> yields, given whether its operand is a
/// whole number (#749). The analyzer, the emitter and the SMT tier read this
/// one owner, so the type an author is told and the value a run produces
/// cannot disagree.
/// </summary>
public static class Rounding
{
    /// <summary>The base types whose values are whole numbers.</summary>
    public static bool IsWholeNumberBase(string? baseType) =>
        baseType is "Integer" or "Int32" or "Int64" or "Byte";

    /// <summary>The <c>by</c> increment's value, or null for the <c>to</c> form.</summary>
    public static decimal? IncrementOf(RoundedExpr rounded) =>
        rounded.Increment is LiteralExpr literal
        && decimal.TryParse(literal.RawValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    /// <summary>
    /// Whether the result is a whole number: <c>to 0</c>, or a whole increment
    /// over a whole-number operand (<c>n rounded HalfUp by 10</c>).
    /// </summary>
    public static bool YieldsWholeNumber(RoundedExpr rounded, bool wholeOperand) =>
        rounded.Increment is null
            ? rounded.DecimalPlaces == 0
            : wholeOperand && IncrementOf(rounded) is { } increment && increment == decimal.Truncate(increment);

    /// <summary>
    /// Whether a rounded term's result is a whole number, or null when that
    /// turns on an operand nothing types. The analyzer and the emitter both
    /// ask this, each with its own reading of a leaf's base type, so the type
    /// the checker accepts is the C# type the emitter writes.
    /// </summary>
    public static bool? ResultIsWhole(RoundedExpr rounded, Func<AstNode, string?> baseOf)
    {
        if (rounded.Increment is null)
            return rounded.DecimalPlaces == 0;
        if (!YieldsWholeNumber(rounded, wholeOperand: true))
            return false;
        return IsWholeNumber(rounded.Operand, baseOf);
    }

    /// <summary>
    /// Whether a value is a whole number, read from its shape: <c>/</c> is a
    /// <c>Decimal</c> whatever its operands (§4.8), <c>+ - *</c> and a
    /// negation are whole when every operand is, an <c>if</c>, <c>match</c>
    /// or <c>table</c> when every result is, a <c>rounded</c> term by its
    /// result, and any other value by its base type. Null when a part nothing
    /// types decides it. The binder leaves <c>/</c> untyped, so a leaf-only
    /// reading guessed the other operand's type for <c>done / total * 100</c>.
    /// </summary>
    public static bool? IsWholeNumber(AstNode node, Func<AstNode, string?> baseOf) => node switch
    {
        ExprStatement statement => IsWholeNumber(statement.Expression, baseOf),
        IfExpr or MatchExpr or TableExpr or Block => Binding.ResultFlow.Leaves(node)
            .Select(leaf => IsWholeNumber(leaf, baseOf))
            .Aggregate((bool?)true, Both),
        LiteralExpr { Kind: LiteralKind.Integer } => true,
        LiteralExpr { Kind: LiteralKind.Decimal } => false,
        BinaryExpr { Operator: "/" } => false,
        BinaryExpr { Operator: "+" or "-" or "*" } binary =>
            Both(IsWholeNumber(binary.Left, baseOf), IsWholeNumber(binary.Right, baseOf)),
        UnaryExpr { Operator: "-" } negation => IsWholeNumber(negation.Operand, baseOf),
        RoundedExpr rounded => ResultIsWhole(rounded, baseOf),
        _ => baseOf(node) is { } baseType ? IsWholeNumberBase(baseType) : null,
    };

    private static bool? Both(bool? left, bool? right) =>
        left == false || right == false ? false
        : left is null || right is null ? null
        : true;

    /// <summary>
    /// The rounded terms whose result is <paramref name="value"/>'s result:
    /// the value itself, the operands of its <c>+ - * /</c> or negation chain,
    /// and the results of its <c>if</c>, <c>match</c> and <c>table</c>
    /// branches. A call argument, a list element, an option payload or a
    /// callback result fills a slot of its own, so no term inside one is
    /// here. The emitter casts a whole one of these terms to the width of the
    /// slot that the value fills (#749).
    /// </summary>
    public static IEnumerable<RoundedExpr> ResultTerms(AstNode value) => value switch
    {
        ExprStatement statement => ResultTerms(statement.Expression),
        RoundedExpr rounded => [rounded],
        BinaryExpr { Operator: "+" or "-" or "*" or "/" } binary =>
            ResultTerms(binary.Left).Concat(ResultTerms(binary.Right)),
        UnaryExpr { Operator: "-" } negation => ResultTerms(negation.Operand),
        IfExpr or MatchExpr or TableExpr or Block => Binding.ResultFlow.Leaves(value).SelectMany(ResultTerms),
        _ => [],
    };

    /// <summary>
    /// Whether a rounded term is in the result of <paramref name="value"/>
    /// (<see cref="ResultTerms"/>). An unannotated <c>let</c> over such a
    /// value writes a whole result as an <c>Integer</c> (#749).
    /// </summary>
    public static bool InAnyResult(AstNode value) => ResultTerms(value).Any();

    /// <summary>
    /// Why the rounding changes nothing over a whole-number operand, or null
    /// when it can change the value. A whole number has no fraction, and it
    /// already sits on every grid whose step divides 1.
    /// </summary>
    public static string? WholeNumberNoOp(RoundedExpr rounded)
    {
        if (rounded.Increment is null)
            return "a whole number has no fraction to round";
        return IncrementOf(rounded) is { } increment && increment > 0m && 1m % increment == 0m
            ? $"every whole number is already a multiple of {increment.ToString(CultureInfo.InvariantCulture)}"
            : null;
    }

    /// <summary>The source spelling of the rounding suffix, without its operand.</summary>
    public static string Suffix(RoundedExpr rounded) =>
        rounded.Increment is LiteralExpr literal
            ? $"rounded {rounded.RoundingMode} by {literal.RawValue}"
            : $"rounded {rounded.RoundingMode} to {rounded.DecimalPlaces}";
}
