using System;
using System.Numerics;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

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
        if (IsOnDecimalGrid(value, decimals)) return value;
        return value.Round(new Rational(BigInteger.One, BigIntegerAllocation.Power(10, decimals)), mode);
    }

    internal static bool IsOnDecimalGrid(Rational value, int decimals)
    {
        var denominator = value.Denominator;
        var twos = 0;
        var fives = 0;
        while (denominator.IsEven) { denominator /= 2; twos++; }
        while (denominator % 5 == 0) { denominator /= 5; fives++; }
        return denominator.IsOne && Math.Max(twos, fives) <= decimals;
    }

    /// <summary>Selects a point on a positive zero-origin grid, retaining Rational.</summary>
    public static Rational RoundToIncrement(Rational value, Rational increment, TrulicRounding mode)
    {
        if (increment.Numerator.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(increment));
        return value.Round(increment, mode);
    }

}
