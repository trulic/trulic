using System.Numerics;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

public class RationalTests
{
    [Fact]
    public void UpgradeGate_ExecutesOnTheRequestedRuntime()
    {
        var requested = Environment.GetEnvironmentVariable("TRULIC_EXPECT_RUNTIME_MAJOR");
        var framework = (System.Runtime.Versioning.TargetFrameworkAttribute)Attribute.GetCustomAttribute(
            typeof(RationalTests).Assembly, typeof(System.Runtime.Versioning.TargetFrameworkAttribute))!;
        var target = new System.Runtime.Versioning.FrameworkName(framework.FrameworkName).Version.Major;
        Assert.Equal(requested is null ? target : int.Parse(requested, System.Globalization.CultureInfo.InvariantCulture),
            Environment.Version.Major);
        if (Environment.GetEnvironmentVariable("TRULIC_EXPECT_FRAMEWORK_DESCRIPTION") is { } description)
            Assert.Equal(description, System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);
    }

    [Theory]
    [InlineData("0.1", "1", 1)]
    [InlineData("0.1000000000000000055511151231", "1000000000000000055511151231", 28)]
    [InlineData("-0.1000000000000000055511151231", "-1000000000000000055511151231", 28)]
    public void SuppliedDecimal_PreservesItsValueWithoutInferringItsProvenance(string text, string numerator, int scale)
    {
        var supplied = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        var expected = new Rational(BigInteger.Parse(numerator, System.Globalization.CultureInfo.InvariantCulture), BigInteger.Pow(10, scale));
        Assert.Equal(expected, Rational.FromDecimal(supplied));
        Assert.Equal(supplied, expected.ToDecimalExact());
    }

    [Fact]
    public void Net11BinaryFloatToDecimalCast_IsPreservedAsSuppliedByHost()
    {
        // .NET 11 changed (decimal)double to exact rounding; Trulic preserves the
        // host-supplied Decimal bits without inferring prior float provenance (#1772).
        double binary = double.Parse("0.1", System.Globalization.CultureInfo.InvariantCulture);
        decimal supplied = (decimal)binary;
        Assert.Equal("0.1000000000000000055511151231", supplied.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var rational = Rational.FromDecimal(supplied);
        Assert.Equal(supplied, rational.ToDecimalExact());
        Assert.NotEqual(Rational.FromDecimal(0.1m), rational);
    }

    [Fact]
    public void CanonicalDefaultAndArithmetic_AreExact()
    {
        Assert.Equal(new Rational(0, 7), default);
        Assert.Equal(BigInteger.One, default(Rational).Denominator);
        var half = new Rational(1, 2);
        Assert.Equal(half, new Rational(-2, -4));
        Assert.Equal(half.GetHashCode(), new Rational(3, 6).GetHashCode());
        Assert.Single(new HashSet<Rational> { half, new(3, 6) });
        Assert.Equal(new Rational(1), new Rational(1, 3) * new Rational(3));
        Assert.Equal(new Rational(5, 6), half + new Rational(1, 3));
        Assert.Equal(new Rational(1, 6), half - new Rational(1, 3));
        Assert.True(new Rational(-1, 3) < half);
        Assert.True(half <= new Rational(2, 3));
        Assert.True(half > default(Rational));
        Assert.True(half >= new Rational(3, 6));
    }

    [Fact]
    public void BoundedConversions_RejectLoss()
    {
        Assert.Equal(new Rational(1, 10), Rational.FromDecimal(0.1m));
        Assert.Equal(decimal.MaxValue, Rational.FromDecimal(decimal.MaxValue).ToDecimalExact());
        Assert.Equal(decimal.MinValue, Rational.FromDecimal(decimal.MinValue).ToDecimalExact());
        Assert.Equal(0.001m, new Rational(1, 1000).ToDecimalExact());
        Assert.Equal(long.MinValue, new Rational(long.MinValue).ToIntegerExact());
        Assert.Throws<InvalidOperationException>(() => new Rational(1, 3).ToDecimalExact());
        Assert.Throws<InvalidOperationException>(() => new Rational(1, 2).ToIntegerExact());
        Assert.Throws<OverflowException>(() => new Rational(BigInteger.One << 96).ToDecimalExact());
        Assert.Throws<OverflowException>(() => new Rational(1, BigInteger.Pow(10, 29)).ToDecimalExact());
        Assert.Throws<OverflowException>(() => new Rational(BigInteger.One << 63).ToIntegerExact());
    }

    [Fact]
    public void ExactCapture_DoesNotUseDecimalOrPrototypeCap()
    {
        Assert.Equal(new Rational(1, BigInteger.Pow(10, 40)),
            Rational.ParseExact("0.00000000000000000001") * Rational.ParseExact("0.00000000000000000001"));
        var huge = new Rational(BigInteger.One << 5000);
        Assert.Equal(new Rational(1), huge / huge);
        Assert.Throws<DivideByZeroException>(() => new Rational(1, 0));
        Assert.Throws<DivideByZeroException>(() => huge / default(Rational));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1e-3")]
    [InlineData(" 1")]
    [InlineData("1.2.3")]
    [InlineData(".5")]
    [InlineData("1.")]
    [InlineData("+1")]
    public void Capture_RejectsUnsupportedSpellings(string text) =>
        Assert.Throws<FormatException>(() => Rational.ParseExact(text));

    [Fact]
    public void FastPathAndBigPath_AgreeAcrossLongBoundaries()
    {
        var min = (Rational)long.MinValue;
        var minFromBig = new Rational(new BigInteger(long.MinValue));
        Assert.Equal(minFromBig, min);
        Assert.Equal(minFromBig.GetHashCode(), min.GetHashCode());
        Assert.Equal(long.MinValue, min.ToIntegerExact());

        var negMin = -min;
        Assert.Equal(new Rational(-new BigInteger(long.MinValue)), negMin);
        Assert.Equal(new Rational(0), min + negMin);

        var max = (Rational)long.MaxValue;
        var twiceMax = max + max;
        Assert.Equal(new Rational(new BigInteger(long.MaxValue) * 2), twiceMax);
        Assert.Equal(max, twiceMax - max);

        var nearMax = new Rational(long.MaxValue - 1, long.MaxValue);
        var sum = nearMax + new Rational(1, long.MaxValue);
        Assert.Equal(new Rational(1), sum);
        Assert.Equal(BigInteger.One, sum.Denominator);
        Assert.True(nearMax < new Rational(1));
        Assert.True(new Rational(1) > nearMax);
        Assert.Equal(new Rational(1), nearMax.Round(new Rational(1), TrulicRounding.HalfUp));
    }
}

