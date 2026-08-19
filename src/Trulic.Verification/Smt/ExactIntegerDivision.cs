using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Which <c>rounded</c> division the SMT tier discharges exactly, and why every
/// other one refuses (#807).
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

    /// <summary>
    /// Whether the SHAPE of this division is the one the encoder states. It
    /// says nothing about the operand types: an integer-sorted left operand is
    /// the encoder's own check, and a typed one is the refusal predicate's.
    /// </summary>
    public static bool HasExactShape(RoundedDivisionExpr rd) =>
        rd.Increment is null
        && rd.DecimalPlaces == 0
        && string.Equals(rd.RoundingMode, "Floor", System.StringComparison.Ordinal)
        && PositiveDivisor(rd.Right) is not null;

    /// <summary>
    /// The reason this division refuses, or null when the tier discharges it.
    /// The operand base types come from the binder, so the reason names the
    /// types the author wrote.
    /// </summary>
    public static string? RefusalFor(RoundedDivisionExpr rd, string? left, string? right)
    {
        var spelling = rd.Increment is null
            ? $"`rounded {rd.RoundingMode} to {rd.DecimalPlaces}`"
            : $"`rounded {rd.RoundingMode} by <increment>`";

        if (rd.Increment is not null)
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
        if (rd.DecimalPlaces != 0)
            return $"{spelling} over `{left}` gives a Decimal at {rd.DecimalPlaces} places, which "
                + "is not exact under the Decimal→Real encoding";
        if (!string.Equals(rd.RoundingMode, "Floor", System.StringComparison.Ordinal))
            return $"{spelling} over `{left}` is not encoded. Z3's `Int` theory carries the FLOOR "
                + "division, so `rounded Floor to 0` is the spelling this tier discharges";
        if (PositiveDivisor(rd.Right) is null)
            return $"{spelling} over `{left}` needs a positive whole divisor written as a literal. "
                + "Z3's `div` is the floor for a positive divisor, and the encoder cannot read the "
                + "sign of this one";
        return null;
    }

    /// <summary>
    /// The base type names that reach <c>IntSort</c> as a NUMBER, named rather
    /// than read from the sort table. The sort table answers which Z3 sort
    /// carries a name, and the timeline names reach <c>IntSort</c> too. This
    /// asks whether a division over the name is whole-number division, and no
    /// timeline name is. TRULIC2107 refuses a division over an <c>Instant</c>
    /// or a <c>Duration</c> before any proof runs. It does NOT reach
    /// <c>Date</c>, <c>Time</c> or <c>DateTime</c> — <c>ExpressionTypes.IsTemporalBase</c>
    /// holds two names, so <c>d / 2 rounded Floor to 0</c> over a <c>Date</c>
    /// passes <c>compile check</c> (probe <c>796-date-division-and-addition</c>).
    /// This list stands on its own either way.
    /// </summary>
    private static bool IsIntegerBase(string baseType) =>
        baseType is "Integer" or "Int32" or "Int64";

    /// <summary>The bases the encoder carries as a Z3 <c>Real</c>, so a refusal
    /// over one of them can name the Decimal→Real encoding truthfully.</summary>
    private static bool IsRealBase(string baseType) =>
        baseType is "Decimal" or "Money";
}
