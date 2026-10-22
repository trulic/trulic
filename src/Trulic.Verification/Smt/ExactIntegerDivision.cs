using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Which <c>rounded</c> term the SMT tier discharges exactly, and why every
/// other one refuses (#807, #749).
/// <para>
/// One owner, two consumers. <see cref="ProofRefusalPredicate"/> asks whether
/// the proof may be dispatched. <see cref="SmtEncoder"/> asks what to encode.
/// A gate that accepts what the encoder cannot state is a defect. An encoder
/// that states what the gate never accepted is the same defect, from the other
/// side.
/// </para>
/// <para>
/// <c>Integer</c> encodes to <c>IntSort</c>, and Z3's <c>Int</c> theory carries
/// an exact <c>div</c>. For a POSITIVE divisor that <c>div</c> is the floor.
/// So <c>n / k rounded Floor to 0</c> gives the value the runtime computes. That
/// is the whole accept set. Everything else keeps a refusal. Each refusal
/// states a reason that is true of the program it refuses. #807 reports one
/// blanket reason instead. It named the Decimal encoding over a program with
/// no Decimal in it.
/// </para>
/// </summary>
internal static class ExactIntegerDivision
{
    /// <summary>
    /// The positive whole divisor this division has, or null when the divisor
    /// is not one. A literal divisor is what makes the SIGN known. Z3's
    /// <c>div</c> rounds toward negative infinity for a positive divisor only.
    /// A divisor whose sign the encoder cannot read is not the floor.
    /// </summary>
    public static long? PositiveDivisor(AstNode right) =>
        right is LiteralExpr { Kind: LiteralKind.Integer } literal
        && long.TryParse(
            literal.RawValue,
            System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture,
            out var value)
        && value > 0
            ? value
            : null;

    /// <summary>The division a <c>rounded</c> term rounds, or null when its
    /// operand is not a <c>/</c>.</summary>
    public static BinaryExpr? DivisionOf(RoundedExpr rounded) =>
        rounded.Operand is BinaryExpr { Operator: "/" } division ? division : null;

    /// <summary>
    /// Whether the SHAPE of this term is the one the encoder states. It
    /// says nothing about the operand types: an integer-sorted left operand is
    /// the encoder's own check, and a typed one is the refusal predicate's.
    /// </summary>
    public static bool HasExactShape(RoundedExpr rounded) =>
        rounded.Increment is null
        && rounded.DecimalPlaces == 0
        && string.Equals(rounded.RoundingMode, "Floor", System.StringComparison.Ordinal)
        && DivisionOf(rounded) is { } division
        && PositiveDivisor(division.Right) is not null;

    /// <summary>
    /// The reason this term refuses, or null when the tier discharges it.
    /// The operand base types come from the binder, so the reason names the
    /// types the author wrote: the division's two operands, or the rounded
    /// value alone in <paramref name="left"/> when the operand is not a
    /// division.
    /// </summary>
    public static string? RefusalFor(RoundedExpr rounded, string? left, string? right)
    {
        var spelling = rounded.Increment is null
            ? $"`rounded {rounded.RoundingMode} to {rounded.DecimalPlaces}`"
            : $"`rounded {rounded.RoundingMode} by <increment>`";

        if (DivisionOf(rounded) is not { } division)
            return NonDivisionRefusal(spelling, left);
        if (rounded.Increment is not null)
            return $"{spelling} snaps to a point on a Decimal grid, which is not exact under the "
                + "Decimal→Real encoding";
        if (left is null || right is null)
            return $"{spelling} divides an operand this module cannot type, so the encoder cannot "
                + "say the result is exact";
        if (!IsIntegerBase(left) || !IsIntegerBase(right))
        {
            // Name the Decimal encoding only for a base that HAS one. The guard
            // is "not a whole-number base", which is wider: a `Date` reaches it
            // too, and a message claiming a Decimal encoding is false of a
            // program holding no Decimal. That is #807's own defect — a refusal
            // naming a reason untrue of the program — so it does not belong in
            // #807's fix.
            var offending = IsIntegerBase(left) ? right : left;
            return IsRealBase(offending)
                ? $"{spelling} over `{offending}` is not exact under the Decimal→Real encoding"
                : $"{spelling} over `{offending}` is not whole-number division, and this tier "
                    + "encodes the whole-number case alone";
        }
        if (rounded.DecimalPlaces != 0)
            return $"{spelling} over `{left}` gives a Decimal at {rounded.DecimalPlaces} places, which "
                + "is not exact under the Decimal→Real encoding";
        if (!string.Equals(rounded.RoundingMode, "Floor", System.StringComparison.Ordinal))
            return $"{spelling} over `{left}` is not encoded. Z3's `Int` theory carries the FLOOR "
                + "division, so `rounded Floor to 0` is the spelling this tier discharges";
        if (PositiveDivisor(division.Right) is null)
            return $"{spelling} over `{left}` needs a positive whole divisor written as a literal. "
                + "Z3's `div` is the floor for a positive divisor, and the encoder cannot read the "
                + "sign of this one";
        return null;
    }

    /// <summary>
    /// A <c>rounded</c> over a value that is not a division. Over a
    /// <c>Decimal</c> it is not exact under the Real encoding. Over a whole
    /// number the only legal form is a whole <c>by</c> grid, which this tier
    /// does not encode.
    /// </summary>
    private static string NonDivisionRefusal(string spelling, string? operand)
    {
        if (operand is null)
            return $"{spelling} rounds an operand this module cannot type, so the encoder cannot "
                + "say the result is exact";
        if (IsIntegerBase(operand))
            return $"{spelling} over `{operand}` is not encoded. This tier encodes the whole-number "
                + "`n / k rounded Floor to 0` alone";
        return IsRealBase(operand)
            ? $"{spelling} over `{operand}` is not exact under the Decimal→Real encoding"
            : $"{spelling} over `{operand}` is not encoded";
    }

    /// <summary>
    /// The base type names that reach <c>IntSort</c> as a NUMBER, named rather
    /// than read from the sort table. The sort table answers which Z3 sort
    /// carries a name, and the timeline names reach <c>IntSort</c> too. This
    /// asks whether a division over the name is whole-number division, and no
    /// timeline name is. TRULIC2107 refuses a division over every name
    /// <see cref="Trulic.Compiler.Analysis.Binding.ExpressionTypes.IsTemporalBase"/>
    /// holds, before any proof runs, so <c>d / 2 rounded Floor to 0</c> over a
    /// <c>Date</c> never reaches this tier (probe
    /// <c>796-date-division-and-addition</c>). This list stands on its own
    /// either way.
    /// </summary>
    private static bool IsIntegerBase(string baseType) =>
        baseType is "Integer" or "Int32" or "Int64";

    /// <summary>The bases the encoder carries as a Z3 <c>Real</c>, so a refusal
    /// over one of them can name the Decimal→Real encoding truthfully.</summary>
    private static bool IsRealBase(string baseType) =>
        baseType == "Decimal";
}
