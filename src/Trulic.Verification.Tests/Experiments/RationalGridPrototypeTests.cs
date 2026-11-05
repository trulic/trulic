using System.Numerics;
using Trulic.Runtime;
using Xunit;

namespace Trulic.Verification.Tests.Experiments;

public class RationalGridPrototypeTests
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
        var grid = new PrototypeRational(1, denominator);
        for (var i = 0; i < quarterUnits.Length; i++)
        {
            var input = new PrototypeRational(quarterUnits[i], 4 * denominator);
            var actual = input.Round(grid, mode);
            Assert.Equal(new PrototypeRational(ExpectedUnits[mode][i], denominator), actual);
            Assert.True(actual.IsOnGrid(grid));
            Assert.Equal(actual, actual.Round(grid, mode));
        }
    }

    [Fact]
    public void ExactDivision_RetainsAThirdThroughMultiplication()
    {
        var third = new PrototypeRational(1) / new PrototypeRational(3);
        Assert.Equal(new PrototypeRational(1, 3), third);
        Assert.Equal(new PrototypeRational(1), third * new PrototypeRational(3));
        Assert.NotEqual(1m, (1m / 3m) * 3m);
    }

    [Fact]
    public void CanonicalValues_IncludeDefaultZeroAndValueHashing()
    {
        Assert.Equal(new PrototypeRational(0, 7), default);
        Assert.Equal(BigInteger.One, default(PrototypeRational).Denominator);
        var half = new PrototypeRational(1, 2);
        Assert.Equal(half, new PrototypeRational(-2, -4));
        Assert.Equal(half.GetHashCode(), new PrototypeRational(3, 6).GetHashCode());
        Assert.Single(new HashSet<PrototypeRational> { half, new(3, 6) });
        Assert.True(new PrototypeRational(-1, 3) < half);
        Assert.True(half < new PrototypeRational(2, 3));
    }

    [Fact]
    public void GridAndRepresentation_AreDifferentChecks()
    {
        var mill = new PrototypeRational(1, 1000);
        Assert.Equal(0.001m, mill.ToDecimalExact());
        Assert.False(mill.IsOnGrid(new(1, 100)));
        Assert.Equal(new PrototypeRational(67, 20),
            PrototypeRational.ParseExact("3.37").Round(new(1, 20), TrulicRounding.HalfEven));
        Assert.Throws<InvalidOperationException>(() => new PrototypeRational(1, 3).ToDecimalExact());
    }

    [Fact]
    public void RoundingAnIntegralRational_DoesNotNarrowItToLong()
    {
        var huge = new PrototypeRational(BigInteger.Pow(10, 20));
        Assert.Equal(huge, huge.Round(new(1), TrulicRounding.HalfEven));
        Assert.Equal(100000000000000000000m, huge.ToDecimalExact());
    }

    [Fact]
    public void LiteralCaptureAndTinyProducts_DoNotPassThroughDecimal()
    {
        var literal = PrototypeRational.ParseExact("0.1234567890123456789012345678901");
        Assert.Equal(new PrototypeRational(BigInteger.Parse("1234567890123456789012345678901"),
            BigInteger.Pow(10, 31)), literal);
        var tiny = PrototypeRational.FromDecimal(0.00000000000000000001m);
        Assert.Equal(new PrototypeRational(1, BigInteger.Pow(10, 40)), tiny * tiny);
        Assert.Throws<OverflowException>(() => (tiny * tiny).ToDecimalExact());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0.125")]
    [InlineData("1.2300")]
    [InlineData("79228162514264337593543950335")]
    [InlineData("-79228162514264337593543950335")]
    [InlineData("0.0000000000000000000000000001")]
    public void HostDecimal_RoundTripsExactly(string text)
    {
        var value = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(value, PrototypeRational.FromDecimal(value).ToDecimalExact());
        Assert.Equal(PrototypeRational.ParseExact(text), PrototypeRational.FromDecimal(value));
    }

    [Fact]
    public void DecimalConversion_RefusesMagnitudeAndPrecisionLoss()
    {
        var beyond = new PrototypeRational(BigInteger.One << 96);
        Assert.Throws<OverflowException>(() => beyond.ToDecimalExact());
        Assert.Throws<OverflowException>(() => new PrototypeRational(1, BigInteger.Pow(10, 29)).ToDecimalExact());
    }

    [Fact]
    public void EarlyDecimalConversion_ChangesTheSideOfAMidpoint()
    {
        var denominator = BigInteger.Pow(10, 30);
        var input = new PrototypeRational(1005 * BigInteger.Pow(10, 27) - 1, denominator);
        var direct = input.Round(new(1, 100), TrulicRounding.HalfUp).ToDecimalExact();
        var earlyDecimal = input.Round(new(1, BigInteger.Pow(10, 28)), TrulicRounding.HalfEven).ToDecimalExact();
        var twice = TrulicMath.Round(earlyDecimal, 2, TrulicRounding.HalfUp);
        Assert.Equal(1.00m, direct);
        Assert.Equal(1.005m, earlyDecimal);
        Assert.Equal(1.01m, twice);
    }

    [Fact]
    public void Allocation_PreservesTotalAndDeterministicRemainders()
    {
        Assert.Equal(new[] { 3.34m, 3.33m, 3.33m }, PrototypeSettlement.Allocate(10m, 1, 1, 1));
        Assert.Equal(new[] { 1.11m, 1.11m, 7.78m }, PrototypeSettlement.Allocate(10m, 1, 1, 7));
        Assert.Equal(new[] { 0m, 10m }, PrototypeSettlement.Allocate(10m, 0, 1));
        Assert.Equal(new[] { 0m, 0m }, PrototypeSettlement.Allocate(0m, 1, 2));
        var cent = new PrototypeRational(1, 100);
        for (var cents = 0; cents <= 20; cents++)
            for (var first = 0; first <= 3; first++)
                for (var second = 0; second <= 3; second++)
                {
                    var parts = PrototypeSettlement.Allocate(cents / 100m, first, second, 1);
                    Assert.Equal(3, parts.Length);
                    Assert.Equal(cents / 100m, parts.Sum());
                    Assert.All(parts, part =>
                    {
                        Assert.True(part >= 0);
                        Assert.True(PrototypeRational.FromDecimal(part).IsOnGrid(cent));
                    });
                }
    }

    [Fact]
    public void IndependentRounding_IsAKilledAllocationVariant()
    {
        var share = new PrototypeRational(10, 3);
        var wrong = Enumerable.Repeat(share.Round(new(1, 100), TrulicRounding.HalfEven).ToDecimalExact(), 3).ToArray();
        Assert.Equal(new[] { 3.33m, 3.33m, 3.33m }, wrong);
        Assert.Equal(9.99m, wrong.Sum());
        Assert.Equal(10m, PrototypeSettlement.Allocate(10m, 1, 1, 1).Sum());
    }

    [Fact]
    public void InvalidInputs_FailAtTheirOwnBoundary()
    {
        Assert.Throws<DivideByZeroException>(() => new PrototypeRational(1, 0));
        Assert.Throws<DivideByZeroException>(() => new PrototypeRational(1) / default(PrototypeRational));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PrototypeRational(1).Round(default, TrulicRounding.Floor));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PrototypeRational(1).Round(new(-1), TrulicRounding.Floor));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PrototypeRational(1).Round(new(1), (TrulicRounding)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => PrototypeSettlement.Allocate(0.001m, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PrototypeSettlement.Allocate(-1m, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PrototypeSettlement.Allocate(1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => PrototypeSettlement.Allocate(1m, -1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => PrototypeSettlement.Allocate(1m, 0, 0));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1e-3")]
    [InlineData(" 1")]
    [InlineData("1.2.3")]
    [InlineData(".5")]
    [InlineData("1.")]
    public void WireGrammar_RejectsUnsupportedSpellings(string text) =>
        Assert.Throws<FormatException>(() => PrototypeRational.ParseExact(text));

    [Fact]
    public void BudgetFailure_IsDistinctFromNumericConversionFailure()
    {
        var large = new PrototypeRational(BigInteger.One << 3000);
        Assert.Throws<PrototypeBudgetException>(() => large * large);
        Assert.Throws<PrototypeBudgetException>(() => PrototypeRational.ParseExact(new string('1', 1025)));
        Assert.Throws<PrototypeBudgetException>(() => new PrototypeRational(BigInteger.One << PrototypeRational.BitLimit));
        Assert.Equal(new PrototypeRational(1), large / large);
    }
}
