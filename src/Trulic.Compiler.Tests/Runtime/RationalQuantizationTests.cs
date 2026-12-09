using System.Numerics;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Tests.Runtime;

public class RationalQuantizationTests
{
    private static readonly Dictionary<TrulicRounding, int[]> ExpectedUnits = new()
    {
        [TrulicRounding.HalfUp] = [-3, -2, -2, -1, 0, 1, 2, 2, 3, 2],
        [TrulicRounding.HalfEven] = [-2, -2, -2, -1, 0, 1, 2, 2, 2, 2],
        [TrulicRounding.HalfDown] = [-2, -2, -1, -1, 0, 1, 1, 2, 2, 2],
        [TrulicRounding.Truncate] = [-2, -1, -1, -1, 0, 1, 1, 1, 2, 2],
        [TrulicRounding.Floor] = [-3, -2, -2, -2, 0, 1, 1, 1, 2, 2],
        [TrulicRounding.Ceiling] = [-2, -1, -1, -1, 0, 2, 2, 2, 3, 2],
        [TrulicRounding.Away] = [-3, -2, -2, -2, 0, 2, 2, 2, 3, 2],
    };

    public static TheoryData<TrulicRounding, int> GridModes()
    {
        var cells = new TheoryData<TrulicRounding, int>();
        foreach (var mode in Enum.GetValues<TrulicRounding>())
            foreach (var denominator in new[] { 100, 20, 3 })
                cells.Add(mode, denominator);
        return cells;
    }

    [Fact]
    public void RoundingMatrix_CoversEveryRuntimeMode()
    {
        Assert.Equal(Enum.GetValues<TrulicRounding>().Order(), ExpectedUnits.Keys.Order());
        Assert.Equal(7, ExpectedUnits.Count);
        Assert.Equal(21, GridModes().Count);
        Assert.All(ExpectedUnits.Values, values => Assert.Equal(10, values.Length));
    }

    [Theory]
    [MemberData(nameof(GridModes))]
    public void EveryMode_SelectsTheExpectedGridPoint(TrulicRounding mode, int denominator)
    {
        int[] quarterUnits = [-10, -7, -6, -5, 0, 5, 6, 7, 10, 8];
        var grid = new Rational(1, denominator);
        for (var i = 0; i < quarterUnits.Length; i++)
        {
            var input = new Rational(quarterUnits[i], 4 * denominator);
            var actual = input.Round(grid, mode);
            Assert.Equal(new Rational(ExpectedUnits[mode][i], denominator), actual);
            Assert.True(actual.IsOnGrid(grid));
            Assert.Equal(actual, actual.Round(grid, mode));
        }
    }


    [Fact]
    public void GridAndConversion_FailIndependently()
    {
        var huge = new Rational(BigInteger.One << 100);
        Assert.Equal(huge, huge.Round(new Rational(1), TrulicRounding.HalfEven));
        Assert.Throws<OverflowException>(() => huge.ToIntegerExact());
        Assert.Throws<OverflowException>(() => huge.ToDecimalExact());
        Assert.Throws<ArgumentOutOfRangeException>(() => huge.Round(default, TrulicRounding.Floor));
        Assert.Throws<ArgumentOutOfRangeException>(() => huge.Round(new Rational(-1), TrulicRounding.Floor));
        Assert.Throws<ArgumentOutOfRangeException>(() => huge.Round(new Rational(1), (TrulicRounding)99));
        Assert.Equal(new Rational(1), Rational.ParseExact("1.004999999999999999999999999999")
            .Round(new Rational(1, 100), TrulicRounding.HalfUp));
    }
}
