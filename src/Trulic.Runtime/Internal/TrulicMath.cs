using System;
using System.Numerics;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// Grid quantization strategy for <c>value rounded &lt;Mode&gt; to &lt;n&gt;</c>.
/// Names match the rounding-mode keywords the parser accepts; the emitter maps
/// each one to the corresponding member here, so the language vocabulary and
/// the executable behavior cannot drift apart.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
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

/// <summary>Checked Integer operations and exact grid quantization for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicMath
{
    public static long AddInteger(long left, long right) => checked(left + right);
    public static long SubtractInteger(long left, long right) => checked(left - right);
    public static long MultiplyInteger(long left, long right) => checked(left * right);

    /// <summary>Euclidean modulo with result in [0, |right|); totalizes right == -1 to 0.</summary>
    public static long ModInteger(long left, long right)
    {
        if (right == -1) return 0;
        var remainder = left % right;
        if (remainder < 0)
            remainder = right > 0 ? remainder + right : remainder - right;
        return remainder;
    }

    /// <summary>Truncated remainder (sign of left); totalizes right == -1 to 0.</summary>
    public static long RemInteger(long left, long right) =>
        right == -1 ? 0 : left % right;

    /// <summary>Selects a point on the 1/10^decimals grid without narrowing the result.</summary>
    public static Rational Round(Rational value, int decimals, TrulicRounding mode)
    {
        if (decimals < 0) throw new ArgumentOutOfRangeException(nameof(decimals));
        Rational.ValidateRoundingMode(mode);
        var denominator = value.Denominator;
        var twos = 0;
        var fives = 0;
        while (denominator.IsEven) { denominator /= 2; twos++; }
        while (denominator % 5 == 0) { denominator /= 5; fives++; }
        if (denominator.IsOne && Math.Max(twos, fives) <= decimals) return value;
        return value.Round(new Rational(BigInteger.One, BigIntegerAllocation.Power(10, decimals)), mode);
    }

    /// <summary>Selects a point on a positive zero-origin grid, retaining Rational.</summary>
    public static Rational RoundToIncrement(Rational value, Rational increment, TrulicRounding mode)
    {
        if (increment.Numerator.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(increment));
        return value.Round(increment, mode);
    }

}
