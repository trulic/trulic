using System;

namespace Trulic.Verification;

/// <summary>
/// The closed defect category ([ADR-0009](docs/adr/0009-defects-throw-verified-means-defect-free.md)):
/// a partial operation the runtime <em>throws</em> on. The list does not grow
/// without a superseding ADR.
/// </summary>
public enum DefectKind
{
    /// <summary>An arithmetic result outside the runtime range of its type — an
    /// integer width, or the <c>Decimal</c> value bound (language reference
    /// §3.1.4).</summary>
    ArithmeticOverflow,

    DivisionByZero,
    OutOfBoundsIndex,
}

/// <summary>
/// The one place a host exception becomes an ADR-0009 defect, and the one place
/// a defect gets the name a verdict prints. It lives in the execution core
/// rather than in the solver tier because the defect set is a property of the
/// LANGUAGE, and every tier that observes a raised exception asks the same
/// question of it.
/// <para>
/// Two tiers read it today: the conjecture sampler, whose interpreter raises
/// its own signal at each site it owns and asks this only for what it did not
/// raise, and this project's executor, for an exception an entry's own handler
/// did not take. A <c>verify</c> row is the third tier and does NOT reach it —
/// the emitted delegate catches first and reports <c>unverified</c> carrying
/// the host message. That divergence is pinned in
/// <c>DecimalPrecisionPinTests</c> and belongs to #941, which owns one answer
/// for a defect inside a row across all three tiers.
/// </para>
/// </summary>
public static class RuntimeDefects
{
    /// <summary>
    /// The defect an exception denotes, or <c>null</c> where it denotes none.
    /// <para>
    /// The type per kind is the one the RUNTIME raises for that defect, so the
    /// map states a fact about the emitted program: <c>checked</c> arithmetic
    /// overflows with an <see cref="OverflowException"/>, an integer divisor of
    /// zero raises <see cref="DivideByZeroException"/>, and
    /// <c>Trulic.Runtime.TrulicList</c> indexes out of range with an
    /// <see cref="ArgumentOutOfRangeException"/>.
    /// </para>
    /// <para>
    /// A BASE type answers <c>null</c>. An <see cref="ArithmeticException"/> is
    /// the base of two arms here and is still not a defect: naming one would
    /// pick a kind the raise site never chose.
    /// </para>
    /// <para>
    /// This is a BACKSTOP and not the classification. Each caller's own defect
    /// sites raise a typed signal that carries the kind the site knows, and a
    /// caller reaches this map only for an exception no site claimed. The arms
    /// are therefore wider than any one caller's vocabulary —
    /// <see cref="ArgumentOutOfRangeException"/> most of all, which the BCL
    /// raises for many things that are not an index — so a caller must not use
    /// it where nothing of the author's program ran.
    /// </para>
    /// </summary>
    public static DefectKind? KindOf(Exception raised) => raised switch
    {
        OverflowException => DefectKind.ArithmeticOverflow,
        DivideByZeroException => DefectKind.DivisionByZero,
        IndexOutOfRangeException or ArgumentOutOfRangeException => DefectKind.OutOfBoundsIndex,
        _ => null,
    };

    /// <summary>The name a verdict prints for a defect. One phrase per kind, so
    /// a reader of a row learns which partial operation the run reached.</summary>
    public static string Label(this DefectKind kind) => kind switch
    {
        DefectKind.ArithmeticOverflow => "arithmetic overflow",
        DefectKind.DivisionByZero => "division by zero",
        DefectKind.OutOfBoundsIndex => "out-of-bounds indexing",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unlabelled defect kind"),
    };
}
