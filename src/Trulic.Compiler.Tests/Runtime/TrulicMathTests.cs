using System;
using System.Globalization;
using Trulic.Runtime;
using Trulic.Runtime.Internal;
using Xunit;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// Behavioral coverage for <see cref="TrulicMath.Round"/>, the single
/// implementation behind decorated division (<c>a / b rounded &lt;Mode&gt; to
/// &lt;n&gt;</c>). The matrix covers tie
/// behavior (HalfUp vs HalfEven vs HalfDown vs Away), directed-mode sign
/// handling (Floor vs Ceiling vs Truncate), off-by-one boundaries at exact
/// multiples, and scale/argument limits. All math is over <see cref="decimal"/>,
/// so equality is exact — there is no epsilon.
/// </summary>
public class TrulicMathTests
{
    // Inputs are exact decimal literals supplied as strings: `decimal` is not a
    // valid attribute-argument type, and a `double` like 2.005 is not exactly
    // representable — casting it to decimal would test binary-float artifacts
    // rather than the exact decimal ties these cases are about.
    private static decimal D(string s) => decimal.Parse(s, NumberStyles.Number, CultureInfo.InvariantCulture);

    // ---- Ties at two decimal places (the rounding-mode-defining case) ----

    [Theory]
    // HalfUp: nearest, ties away from zero.
    [InlineData(TrulicRounding.HalfUp, "2.005", "2.01")]
    [InlineData(TrulicRounding.HalfUp, "-2.005", "-2.01")]
    [InlineData(TrulicRounding.HalfUp, "2.004", "2.00")]
    // HalfEven: nearest, ties to even.
    [InlineData(TrulicRounding.HalfEven, "2.005", "2.00")]
    [InlineData(TrulicRounding.HalfEven, "2.015", "2.02")]
    [InlineData(TrulicRounding.HalfEven, "-2.005", "-2.00")]
    // HalfDown: nearest, ties toward zero.
    [InlineData(TrulicRounding.HalfDown, "2.005", "2.00")]
    [InlineData(TrulicRounding.HalfDown, "-2.005", "-2.00")]
    [InlineData(TrulicRounding.HalfDown, "2.006", "2.01")]
    public void Ties_RoundPerMode(TrulicRounding mode, string value, string expected)
    {
        Assert.Equal(D(expected), TrulicMath.Round(D(value), 2, mode));
    }

    // ---- Directed modes: the > vs >= / sign-sensitive cases ----

    [Theory]
    // Truncate: toward zero (drops the fraction on both signs).
    [InlineData(TrulicRounding.Truncate, "2.009", "2.00")]
    [InlineData(TrulicRounding.Truncate, "-2.009", "-2.00")]
    // Floor: toward negative infinity (a negative value rounds *down*).
    [InlineData(TrulicRounding.Floor, "2.009", "2.00")]
    [InlineData(TrulicRounding.Floor, "-2.001", "-2.01")]
    // Ceiling: toward positive infinity (a negative value rounds *up*).
    [InlineData(TrulicRounding.Ceiling, "2.001", "2.01")]
    [InlineData(TrulicRounding.Ceiling, "-2.009", "-2.00")]
    // Away: magnitude up on both signs (not just at ties).
    [InlineData(TrulicRounding.Away, "2.001", "2.01")]
    [InlineData(TrulicRounding.Away, "-2.001", "-2.01")]
    [InlineData(TrulicRounding.Away, "2.000", "2.00")]
    public void DirectedModes_RespectSign(TrulicRounding mode, string value, string expected)
    {
        Assert.Equal(D(expected), TrulicMath.Round(D(value), 2, mode));
    }

    // ---- Off-by-one boundaries: exact multiple vs one unit over ----

    [Theory]
    [InlineData(TrulicRounding.Ceiling, 100, 10, 10)] // exactly divisible: no lift
    [InlineData(TrulicRounding.Ceiling, 101, 10, 11)] // one over: lifts to next
    [InlineData(TrulicRounding.Ceiling, 105, 10, 11)] // canonical page-count case
    [InlineData(TrulicRounding.Floor, 109, 10, 10)]   // floor never lifts a positive
    [InlineData(TrulicRounding.Floor, 110, 10, 11)]
    [InlineData(TrulicRounding.Truncate, 119, 10, 11)]
    public void IntegerBoundaries_AtScaleZero(TrulicRounding mode, int num, int den, int expected)
    {
        Assert.Equal(expected, TrulicMath.Round((decimal)num / den, 0, mode));
    }

    // A Ceiling at exactly the multiple must NOT lift (the >= vs > boundary).
    [Fact]
    public void Ceiling_AtExactMultiple_DoesNotOverCount()
    {
        Assert.Equal(10m, TrulicMath.Round(100m / 10m, 0, TrulicRounding.Ceiling));
        // One unit past the multiple is the first value that lifts.
        Assert.Equal(11m, TrulicMath.Round(101m / 10m, 0, TrulicRounding.Ceiling));
    }

    // ---- Scale is honored by every mode (the old Ceiling/Floor bug) ----

    [Fact]
    public void Ceiling_HonorsDecimalPlaces()
    {
        // 1/3 = 0.3333... ; Ceiling to 4 places must keep four digits, not
        // collapse to an integer.
        Assert.Equal(0.3334m, TrulicMath.Round(1m / 3m, 4, TrulicRounding.Ceiling));
        Assert.Equal(0.3333m, TrulicMath.Round(1m / 3m, 4, TrulicRounding.Floor));
    }

    [Theory]
    [InlineData(TrulicRounding.HalfUp)]
    [InlineData(TrulicRounding.HalfEven)]
    [InlineData(TrulicRounding.HalfDown)]
    [InlineData(TrulicRounding.Truncate)]
    [InlineData(TrulicRounding.Floor)]
    [InlineData(TrulicRounding.Ceiling)]
    [InlineData(TrulicRounding.Away)]
    public void AllModes_AreValueEqual_ForAnExactValue(TrulicRounding mode)
    {
        // A value already at the target scale is unchanged by every mode.
        Assert.Equal(3.33m, TrulicMath.Round(3.33m, 2, mode));
    }

    // ---- Zero and negative-zero behavior ----

    [Theory]
    [InlineData(TrulicRounding.HalfUp)]
    [InlineData(TrulicRounding.HalfDown)]
    [InlineData(TrulicRounding.Truncate)]
    [InlineData(TrulicRounding.Floor)]
    [InlineData(TrulicRounding.Ceiling)]
    [InlineData(TrulicRounding.Away)]
    public void Zero_RoundsToZero(TrulicRounding mode)
    {
        Assert.Equal(0m, TrulicMath.Round(0m, 2, mode));
        // A sub-scale magnitude that rounds toward zero collapses to 0.
        Assert.Equal(0m, TrulicMath.Round(-0.001m, 2, TrulicRounding.Truncate));
    }

    // ---- The grid exponent is independent of Decimal storage ----

    [Theory]
    [InlineData(0)]
    [InlineData(28)]
    [InlineData(29)]
    [InlineData(int.MaxValue)]
    public void DecimalPlaces_WithinRange_Succeeds(int places)
    {
        // Does not throw; result is value-equal to the input at that scale.
        var result = TrulicMath.Round(1m, places, TrulicRounding.HalfUp);
        Assert.Equal(1m, result);
    }

    [Theory]
    [InlineData(-1)]
    public void DecimalPlaces_OutOfRange_Throws(int places)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => TrulicMath.Round(1m, places, TrulicRounding.HalfUp));
        Assert.Equal("decimals", ex.ParamName);
    }

    [Fact]
    public void UndefinedMode_Throws()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => TrulicMath.Round(1m, 2, (TrulicRounding)999));
        Assert.Equal("mode", ex.ParamName);
    }

    // ---- Increment rounding (`rounded <Mode> by <increment>`) ----

    [Theory]
    [InlineData("2.07", "0.05", TrulicRounding.HalfUp, "2.05")]   // nearest nickel
    [InlineData("2.08", "0.05", TrulicRounding.HalfUp, "2.10")]
    [InlineData("2.02", "0.05", TrulicRounding.HalfUp, "2.00")]
    [InlineData("2.025", "0.05", TrulicRounding.HalfUp, "2.05")]  // tie: away from zero
    [InlineData("2.025", "0.05", TrulicRounding.HalfEven, "2.00")] // tie: to even (40 increments)
    [InlineData("2.02", "0.05", TrulicRounding.Ceiling, "2.05")]  // directed up to grid
    [InlineData("2.08", "0.05", TrulicRounding.Floor, "2.05")]    // directed down to grid
    [InlineData("13", "5", TrulicRounding.HalfUp, "15")]          // integer increment
    public void RoundToIncrement_SnapsToNearestMultiple(
        string value, string increment, TrulicRounding mode, string expected)
    {
        Assert.Equal(D(expected), TrulicMath.RoundToIncrement(D(value), D(increment), mode));
    }

    [Theory]
    [InlineData("3.0000000000000000000000000001", "3", TrulicRounding.Ceiling, "6")]
    [InlineData("5.9999999999999999999999999999", "3", TrulicRounding.Floor, "3")]
    [InlineData("5.9999999999999999999999999999", "3", TrulicRounding.Truncate, "3")]
    // Negative mirrors: Floor/Ceiling swap sides of the grid for value < 0.
    [InlineData("-3.0000000000000000000000000001", "3", TrulicRounding.Floor, "-6")]
    [InlineData("-3.0000000000000000000000000001", "3", TrulicRounding.Away, "-6")]
    [InlineData("-5.9999999999999999999999999999", "3", TrulicRounding.Ceiling, "-3")]
    [InlineData("-5.9999999999999999999999999999", "3", TrulicRounding.Truncate, "-3")]
    public void RoundToIncrement_DirectedModes_PreserveDirectionNearGridBoundary(
        string value, string increment, TrulicRounding mode, string expected)
    {
        Assert.Equal(D(expected), TrulicMath.RoundToIncrement(D(value), D(increment), mode));
    }

    [Fact]
    public void RoundToIncrement_LargeValueAlreadyOnGrid_DoesNotOverflow()
    {
        Assert.Equal(
            decimal.MaxValue,
            TrulicMath.RoundToIncrement(decimal.MaxValue, 0.1m, TrulicRounding.HalfUp));
    }

    // decimal.MaxValue is odd, so `% 2` leaves it one increment short of the
    // even grid: directed modes that land on the toward-zero multiple must not
    // overflow computing the (unused) away-grid neighbor.
    [Theory]
    [InlineData(TrulicRounding.Truncate)]
    [InlineData(TrulicRounding.Floor)]
    public void RoundToIncrement_PositiveOffGridNearMaxValue_DoesNotOverflow(TrulicRounding mode)
    {
        Assert.Equal(
            decimal.MaxValue - 1m,
            TrulicMath.RoundToIncrement(decimal.MaxValue, 2m, mode));
    }

    [Theory]
    [InlineData(TrulicRounding.Truncate)]
    [InlineData(TrulicRounding.Ceiling)]
    public void RoundToIncrement_NegativeOffGridNearMinValue_DoesNotOverflow(TrulicRounding mode)
    {
        Assert.Equal(
            decimal.MinValue + 1m,
            TrulicMath.RoundToIncrement(decimal.MinValue, 2m, mode));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.05)]
    public void RoundToIncrement_NonPositiveIncrement_Throws(double increment)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => TrulicMath.RoundToIncrement(1m, (decimal)increment, TrulicRounding.HalfUp));
        Assert.Equal("increment", ex.ParamName);
    }

    // HalfDown and Away differ only at — and only because of — the tie: away
    // lifts the magnitude, half-down drops it. Pinning the pair guards against
    // a future refactor collapsing one into the other.
    [Fact]
    public void HalfDown_And_Away_DivergeAtTie()
    {
        Assert.Equal(2.00m, TrulicMath.Round(2.005m, 2, TrulicRounding.HalfDown));
        Assert.Equal(2.01m, TrulicMath.Round(2.005m, 2, TrulicRounding.Away));
    }

    // ---- Large-magnitude values already at/below target scale (#381) ----

    // A value whose scale is already <= the requested decimals is unchanged by
    // rounding under EVERY mode — it is already representable at that precision.
    // A directed mode (Truncate/Floor/Ceiling/HalfDown/Away) that scales the
    // value up by a power of ten before truncating overflows near the decimal
    // range and throws OverflowException, whereas HalfUp/HalfEven route
    // through BCL Math.Round and return the value: same input, divergent
    // outcome across modes. A no-op round must never throw.
    [Theory]
    [InlineData(TrulicRounding.HalfUp)]
    [InlineData(TrulicRounding.HalfEven)]
    [InlineData(TrulicRounding.HalfDown)]
    [InlineData(TrulicRounding.Truncate)]
    [InlineData(TrulicRounding.Floor)]
    [InlineData(TrulicRounding.Ceiling)]
    [InlineData(TrulicRounding.Away)]
    public void LargeMagnitude_AlreadyAtScale_IsNoOpForEveryMode(TrulicRounding mode)
    {
        // decimal.MaxValue/MinValue have scale 0, well within 2 decimals: every
        // mode returns the value unchanged rather than overflowing the scale-up.
        Assert.Equal(decimal.MaxValue, TrulicMath.Round(decimal.MaxValue, 2, mode));
        Assert.Equal(decimal.MinValue, TrulicMath.Round(decimal.MinValue, 2, mode));
    }

    // The short-circuit must not swallow a genuine rounding: a large magnitude
    // that still carries more fractional digits than the target rounds normally
    // (and cannot overflow — a value with scale > decimals has a mantissa small
    // enough that scaling up by 10^decimals stays within range).
    [Fact]
    public void LargeMagnitude_WithExtraFraction_StillRounds()
    {
        Assert.Equal(123456.79m, TrulicMath.Round(123456.789m, 2, TrulicRounding.Away));
        Assert.Equal(123456.78m, TrulicMath.Round(123456.789m, 2, TrulicRounding.Floor));
    }

    // ---- Integer Euclidean modulo and truncated remainder (#1484) ----

    [Theory]
    // All four sign quadrants: 0 <= r < |right|
    [InlineData(7L, 3L, 1L)]
    [InlineData(-7L, 3L, 2L)]
    [InlineData(7L, -3L, 1L)]
    [InlineData(-7L, -3L, 2L)]
    // Exact multiples and zero dividend
    [InlineData(0L, 3L, 0L)]
    [InlineData(0L, -3L, 0L)]
    [InlineData(-6L, 3L, 0L)]
    [InlineData(-6L, -3L, 0L)]
    // Extreme 64-bit boundaries, including totalized (long.MinValue, -1)
    [InlineData(long.MinValue, -1L, 0L)]
    [InlineData(long.MinValue, 1L, 0L)]
    [InlineData(long.MinValue, 2L, 0L)]
    [InlineData(long.MinValue, -2L, 0L)]
    [InlineData(long.MinValue, 3L, 1L)]
    [InlineData(long.MinValue, -3L, 1L)]
    [InlineData(-1L, long.MinValue, long.MaxValue)]
    [InlineData(long.MinValue + 1L, long.MinValue, 1L)]
    [InlineData(long.MinValue, long.MinValue, 0L)]
    [InlineData(long.MaxValue, long.MinValue, long.MaxValue)]
    [InlineData(long.MinValue, long.MaxValue, long.MaxValue - 1L)]
    public void ModInteger_CoversAllQuadrantsAnd64BitBoundaries(long left, long right, long expected)
    {
        Assert.Equal(expected, TrulicMath.ModInteger(left, right));
    }

    [Theory]
    // All four sign quadrants: sign of left (C# % semantics)
    [InlineData(7L, 3L, 1L)]
    [InlineData(-7L, 3L, -1L)]
    [InlineData(7L, -3L, 1L)]
    [InlineData(-7L, -3L, -1L)]
    // Exact multiples and zero dividend
    [InlineData(0L, 3L, 0L)]
    [InlineData(0L, -3L, 0L)]
    [InlineData(-6L, 3L, 0L)]
    [InlineData(-6L, -3L, 0L)]
    // Extreme 64-bit boundaries, including totalized (long.MinValue, -1)
    [InlineData(long.MinValue, -1L, 0L)]
    [InlineData(long.MinValue, 1L, 0L)]
    [InlineData(long.MinValue, 2L, 0L)]
    [InlineData(long.MinValue, -2L, 0L)]
    [InlineData(long.MinValue, 3L, -2L)]
    [InlineData(long.MinValue, -3L, -2L)]
    [InlineData(-1L, long.MinValue, -1L)]
    [InlineData(long.MinValue, long.MinValue, 0L)]
    [InlineData(long.MaxValue, long.MinValue, long.MaxValue)]
    [InlineData(long.MinValue, long.MaxValue, -1L)]
    public void RemInteger_CoversAllQuadrantsAnd64BitBoundaries(long left, long right, long expected)
    {
        Assert.Equal(expected, TrulicMath.RemInteger(left, right));
    }

    [Fact]
    public void ModAndRemInteger_ZeroDivisor_ThrowsDivideByZeroException()
    {
        Assert.Throws<DivideByZeroException>(() => TrulicMath.ModInteger(7L, 0L));
        Assert.Throws<DivideByZeroException>(() => TrulicMath.RemInteger(7L, 0L));
    }
}
