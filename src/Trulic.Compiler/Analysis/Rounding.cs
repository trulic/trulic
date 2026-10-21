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
