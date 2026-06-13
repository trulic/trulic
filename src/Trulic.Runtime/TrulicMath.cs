using System;

namespace Trulic.Runtime;

/// <summary>
/// Rounding strategy for Trulic decorated division (<c>a / b rounded &lt;Mode&gt; to &lt;n&gt;</c>).
/// Names match the rounding-mode keywords the parser accepts; the emitter maps
/// each one to the corresponding member here, so the language vocabulary and
/// the executable behavior cannot drift apart.
/// </summary>
public enum TrulicRounding
{
    /// <summary>Nearest; ties away from zero (standard "round half up").</summary>
    HalfUp,

    /// <summary>Nearest; ties to even (banker's rounding).</summary>
    HalfEven,

    /// <summary>Nearest; ties toward zero.</summary>
    HalfDown,

    /// <summary>Directed toward zero (truncation).</summary>
    Truncate,

    /// <summary>Directed toward negative infinity.</summary>
    Floor,

    /// <summary>Directed toward positive infinity.</summary>
    Ceiling,

    /// <summary>Directed away from zero (rounds the magnitude up).</summary>
    Away,
}

/// <summary>
/// Numeric helpers used by generated code. The single entry point is
/// <see cref="Round"/>, which backs decorated division so every rounding mode
/// the language exposes has one verified implementation rather than ad-hoc
/// emitted expressions.
/// </summary>
/// <remarks>
/// All arithmetic is over <see cref="decimal"/> (Trulic has no binary floating
/// point), so results are exact to the requested scale and there is no epsilon
/// to reason about. The implementation deliberately uses only APIs available on
/// <c>netstandard2.0</c> — the directed <see cref="MidpointRounding"/> members
/// (<c>ToZero</c>, <c>ToNegativeInfinity</c>, <c>ToPositiveInfinity</c>) do not
/// exist there, so directed modes are expressed with
/// <see cref="Math.Floor(decimal)"/>, <see cref="Math.Ceiling(decimal)"/>, and
/// <see cref="Math.Truncate(decimal)"/> over a scaled value. Scaling can throw
/// <see cref="OverflowException"/> for values near the <see cref="decimal"/>
/// range — a loud failure, never a silent wrap.
/// </remarks>
public static class TrulicMath
{
    /// <summary>
    /// Rounds <paramref name="value"/> to <paramref name="decimals"/> fractional
    /// digits using the given <paramref name="mode"/>.
    /// </summary>
    /// <param name="value">The value to round.</param>
    /// <param name="decimals">Fractional digits to keep (0–28, the <see cref="decimal"/> scale limit).</param>
    /// <param name="mode">The rounding strategy.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="decimals"/> is negative or greater than 28, or
    /// <paramref name="mode"/> is not a defined <see cref="TrulicRounding"/>.
    /// </exception>
    public static decimal Round(decimal value, int decimals, TrulicRounding mode)
    {
        // Mirror the parser's 0..28 guard so a caller that bypasses the parser
        // (e.g. a future host API) fails with the same contract rather than the
        // less specific message from Math.Round.
        if (decimals < 0 || decimals > 28)
        {
            throw new ArgumentOutOfRangeException(
                nameof(decimals), decimals, "Decimal places must be between 0 and 28.");
        }

        switch (mode)
        {
            case TrulicRounding.HalfUp:
                return Math.Round(value, decimals, MidpointRounding.AwayFromZero);
            case TrulicRounding.HalfEven:
                return Math.Round(value, decimals, MidpointRounding.ToEven);
            case TrulicRounding.HalfDown:
                return RoundHalfDown(value, decimals);
            case TrulicRounding.Truncate:
                return DirectedToZero(value, decimals);
            case TrulicRounding.Floor:
                return DirectedFloor(value, decimals);
            case TrulicRounding.Ceiling:
                return DirectedCeiling(value, decimals);
            case TrulicRounding.Away:
                return RoundAwayFromZero(value, decimals);
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(mode), mode, "Unknown rounding mode.");
        }
    }

    /// <summary>
    /// Rounds <paramref name="value"/> to the nearest multiple of
    /// <paramref name="increment"/> using the given <paramref name="mode"/>.
    /// Backs the <c>rounded &lt;Mode&gt; by &lt;increment&gt;</c> target, e.g.
    /// rounding a price to the nearest nickel (<c>by 0.05</c>).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="increment"/> is not positive, or <paramref name="mode"/>
    /// is not a defined <see cref="TrulicRounding"/>.
    /// </exception>
    public static decimal RoundToIncrement(decimal value, decimal increment, TrulicRounding mode)
    {
        if (increment <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(increment), increment, "Rounding increment must be positive.");
        }

        // Count whole increments (rounded per the mode), then scale back. The
        // multiplication restores the increment's grid exactly in decimal.
        return Round(value / increment, 0, mode) * increment;
    }

    // Directed toward zero: keep the integer part of the scaled magnitude.
    private static decimal DirectedToZero(decimal value, int decimals)
    {
        var scale = Pow10(decimals);
        return Math.Truncate(value * scale) / scale;
    }

    // Directed toward negative infinity.
    private static decimal DirectedFloor(decimal value, int decimals)
    {
        var scale = Pow10(decimals);
        return Math.Floor(value * scale) / scale;
    }

    // Directed toward positive infinity.
    private static decimal DirectedCeiling(decimal value, int decimals)
    {
        var scale = Pow10(decimals);
        return Math.Ceiling(value * scale) / scale;
    }

    // Nearest, ties toward zero. Identical to HalfUp everywhere except at an
    // exact tie, where subtracting 0.5 before Ceiling drops the magnitude
    // instead of lifting it. 0.5 is exact in decimal, so this is exact.
    private static decimal RoundHalfDown(decimal value, int decimals)
    {
        var scale = Pow10(decimals);
        var rounded = Math.Ceiling((Math.Abs(value) * scale) - 0.5m);
        return Math.Sign(value) * rounded / scale;
    }

    // Directed away from zero: rounds the magnitude up to the requested scale.
    private static decimal RoundAwayFromZero(decimal value, int decimals)
    {
        var scale = Pow10(decimals);
        return Math.Sign(value) * Math.Ceiling(Math.Abs(value) * scale) / scale;
    }

    // 10^0 .. 10^28 (10^28 < decimal.MaxValue ≈ 7.9e28). Built once so each
    // rounding call is an O(1) lookup rather than an iterated multiply.
    private static readonly decimal[] PowersOf10 = BuildPowersOf10();

    private static decimal[] BuildPowersOf10()
    {
        var table = new decimal[29];
        table[0] = 1m;
        for (var i = 1; i < table.Length; i++)
        {
            table[i] = table[i - 1] * 10m;
        }

        return table;
    }

    // exponent is already range-checked to 0..28 by Round.
    private static decimal Pow10(int exponent) => PowersOf10[exponent];
}
