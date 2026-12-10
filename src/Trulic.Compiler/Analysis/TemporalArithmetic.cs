using ArithmeticPolicy = Trulic.Compiler.Analysis.ScalarArithmeticPolicy;

namespace Trulic.Compiler.Analysis;

/// <summary>The type an arithmetic operator gives over two operands of the time model, from the dogfooded
/// <c>ScalarArithmeticPolicy</c>.</summary>
internal static class TemporalArithmetic
{
    public readonly record struct Fit(bool IsTemporal, string? Result);

    public static bool IsTemporalBase(string? baseType) =>
        baseType is "Instant" or "Duration" or "Date" or "Time" or "LocalDateTime"
            or "CalendarDuration";

    /// <summary>Whether <paramref name="op"/> over the base types <paramref name="left"/> and <paramref name="right"/>
    /// is time arithmetic and, when it is, the base type of its result, or null when the policy refuses it.</summary>
    public static Fit Classify(string op, string? left, string? right)
    {
        if (!IsTemporalBase(left) && !IsTemporalBase(right))
            return new Fit(false, null);
        if (left is null || right is null)
            return new Fit(false, null);
        if (op == "+" && (left is "String" || right is "String"))
            return new Fit(false, null);
        return new Fit(true,
            ArithmeticPolicy.ScalarArithmeticPolicyFunctions.TemporalResult(op, left, right)
                is ArithmeticPolicy.ArithmeticResult.Variants.Denotes denotes
                ? denotes.TypeName
                : null);
    }
}
