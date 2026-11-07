using System.Collections;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Verification.Internal;
using Xunit;


using System.Numerics;

namespace Trulic.Verification.Tests;

public class ExactRationalRegressionTests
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
    public void ExactDivision_RetainsAThirdThroughMultiplication()
    {
        var third = new Rational(1) / new Rational(3);
        Assert.Equal(new Rational(1, 3), third);
        Assert.Equal(new Rational(1), third * new Rational(3));
        Assert.NotEqual(1m, (1m / 3m) * 3m);
    }

    [Fact]
    public void CanonicalValues_IncludeDefaultZeroAndValueHashing()
    {
        Assert.Equal(new Rational(0, 7), default);
        Assert.Equal(BigInteger.One, default(Rational).Denominator);
        var half = new Rational(1, 2);
        Assert.Equal(half, new Rational(-2, -4));
        Assert.Equal(half.GetHashCode(), new Rational(3, 6).GetHashCode());
        Assert.Single(new HashSet<Rational> { half, new(3, 6) });
        Assert.True(new Rational(-1, 3) < half);
        Assert.True(half < new Rational(2, 3));
    }

    [Fact]
    public void GridAndRepresentation_AreDifferentChecks()
    {
        var mill = new Rational(1, 1000);
        Assert.Equal(0.001m, mill.ToDecimalExact());
        Assert.False(mill.IsOnGrid(new(1, 100)));
        Assert.Equal(new Rational(67, 20),
            Rational.ParseExact("3.37").Round(new(1, 20), TrulicRounding.HalfEven));
        Assert.Throws<InvalidOperationException>(() => new Rational(1, 3).ToDecimalExact());
    }

    [Fact]
    public void RoundingAnIntegralRational_DoesNotNarrowItToLong()
    {
        var huge = new Rational(BigInteger.Pow(10, 20));
        Assert.Equal(huge, huge.Round(new(1), TrulicRounding.HalfEven));
        Assert.Equal(100000000000000000000m, huge.ToDecimalExact());
    }

    [Fact]
    public void LiteralCaptureAndTinyProducts_DoNotPassThroughDecimal()
    {
        var literal = Rational.ParseExact("0.1234567890123456789012345678901");
        Assert.Equal(new Rational(BigInteger.Parse("1234567890123456789012345678901"),
            BigInteger.Pow(10, 31)), literal);
        var tiny = Rational.FromDecimal(0.00000000000000000001m);
        Assert.Equal(new Rational(1, BigInteger.Pow(10, 40)), tiny * tiny);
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
        Assert.Equal(value, Rational.FromDecimal(value).ToDecimalExact());
        Assert.Equal(Rational.ParseExact(text), Rational.FromDecimal(value));
    }

    [Fact]
    public void DecimalConversion_RefusesMagnitudeAndPrecisionLoss()
    {
        var beyond = new Rational(BigInteger.One << 96);
        Assert.Throws<OverflowException>(() => beyond.ToDecimalExact());
        Assert.Throws<OverflowException>(() => new Rational(1, BigInteger.Pow(10, 29)).ToDecimalExact());
    }

    [Fact]
    public void EarlyDecimalConversion_ChangesTheSideOfAMidpoint()
    {
        var denominator = BigInteger.Pow(10, 30);
        var input = new Rational(1005 * BigInteger.Pow(10, 27) - 1, denominator);
        var direct = input.Round(new(1, 100), TrulicRounding.HalfUp).ToDecimalExact();
        var earlyDecimal = input.Round(new(1, BigInteger.Pow(10, 28)), TrulicRounding.HalfEven).ToDecimalExact();
        var twice = TrulicMath.Round(earlyDecimal, 2, TrulicRounding.HalfUp);
        Assert.Equal(1.00m, direct);
        Assert.Equal(1.005m, earlyDecimal);
        Assert.Equal(new Rational(101, 100), twice);
    }

    [Fact]
    public void Allocation_PreservesTotalAndDeterministicRemainders()
    {
        Assert.Equal(new[] { 3.34m, 3.33m, 3.33m }, Allocate(10m, 1, 1, 1));
        Assert.Equal(new[] { 1.11m, 1.11m, 7.78m }, Allocate(10m, 1, 1, 7));
        Assert.Equal(new[] { 0m, 10m }, Allocate(10m, 0, 1));
        Assert.Equal(new[] { 0m, 0m }, Allocate(0m, 1, 2));
        var cent = new Rational(1, 100);
        for (var cents = 0; cents <= 20; cents++)
            for (var first = 0; first <= 3; first++)
                for (var second = 0; second <= 3; second++)
                {
                    var parts = Allocate(cents / 100m, first, second, 1);
                    Assert.Equal(3, parts.Length);
                    Assert.Equal(cents / 100m, parts.Sum());
                    Assert.All(parts, part =>
                    {
                        Assert.True(part >= 0);
                        Assert.True(Rational.FromDecimal(part).IsOnGrid(cent));
                    });
                }
    }

    [Fact]
    public void IndependentRounding_LosesTheTotalBeforeSettlement()
    {
        var share = new Rational(10, 3);
        var wrong = Enumerable.Repeat(share.Round(new(1, 100), TrulicRounding.HalfEven).ToDecimalExact(), 3).ToArray();
        Assert.Equal(new[] { 3.33m, 3.33m, 3.33m }, wrong);
        Assert.Equal(9.99m, wrong.Sum());
        Assert.Equal(10m, Allocate(10m, 1, 1, 1).Sum());
    }

    [Fact]
    public void InvalidInputs_FailAtTheirOwnBoundary()
    {
        Assert.Throws<DivideByZeroException>(() => new Rational(1, 0));
        Assert.Throws<DivideByZeroException>(() => new Rational(1) / default(Rational));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Rational(1).Round(default, TrulicRounding.Floor));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Rational(1).Round(new(-1), TrulicRounding.Floor));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Rational(1).Round(new(1), (TrulicRounding)99));
        Assert.Contains("OffGridTotal", Rejection(0.001m, 1), StringComparison.Ordinal);
        Assert.Equal(new[] { -1m }, Allocate(-1m, 1));
        Assert.Contains("InvalidWeights", Rejection(1m), StringComparison.Ordinal);
        Assert.Contains("InvalidWeights", Rejection(1m, -1, 2), StringComparison.Ordinal);
        Assert.Contains("InvalidWeights", Rejection(1m, 0, 0), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1e-3")]
    [InlineData(" 1")]
    [InlineData("1.2.3")]
    [InlineData(".5")]
    [InlineData("1.")]
    public void WireGrammar_RejectsUnsupportedSpellings(string text) =>
        Assert.Throws<FormatException>(() => Rational.ParseExact(text));

    [Fact]
    public void Arithmetic_HasNoMathematicalBitOrDigitCap()
    {
        var large = new Rational(BigInteger.One << 3000);
        Assert.Equal(new Rational(BigInteger.One << 6000), large * large);
        var text = new string('1', 1025);
        Assert.Equal(new Rational(BigInteger.Parse(text)), Rational.ParseExact(text));
        Assert.Equal(new Rational(BigInteger.One << 4096), new Rational(BigInteger.One << 4096));
        Assert.Equal(new Rational(1), large / large);
    }

    private static readonly Lazy<Assembly> Compiled = new(() =>
    {
        var source = File.ReadAllText(Path.Combine(Trulic.Testing.GoldenFile.RepoRoot(), "patterns", "money.trulic"));
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var trees = CSharpEmitter.Emit(module, [module])
            .Select(source => CSharpSyntaxTree.ParseText(source.SourceText, path: source.HintName));
        var compilation = CSharpCompilation.Create("ProductionAllocation_" + Guid.NewGuid().ToString("N"), trees,
            VerificationPipeline.BuildReferences(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        var emitted = compilation.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        return Assembly.Load(pe.ToArray());
    });

    private static object Invoke(decimal total, long[] weights)
    {
        var assembly = Compiled.Value;
        var money = Assert.Single(assembly.GetTypes(), type => type.Name == "MoneyValue");
        var input = Activator.CreateInstance(money, [Rational.FromDecimal(total), "USD"]);
        var allocate = Assert.Single(assembly.GetTypes().SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static)),
            method => method.Name == "Allocate");
        return allocate.Invoke(null, [input, TrulicList.Of(weights.Select(weight => (decimal)weight).ToArray())])!;
    }

    public static decimal[] Allocate(decimal total, params long[] weights)
    {
        var result = Invoke(total, weights);
        Assert.True((bool)result.GetType().GetProperty("IsOk")!.GetValue(result)!, result.ToString());
        var parts = (IEnumerable)result.GetType().GetProperty("Value")!.GetValue(result)!;
        return parts.Cast<object>().Select(part =>
            ((Rational)part.GetType().GetProperty("Amount")!.GetValue(part)!).ToDecimalExact()).ToArray();
    }

    public static string Rejection(decimal total, params long[] weights)
    {
        var result = Invoke(total, weights);
        Assert.False((bool)result.GetType().GetProperty("IsOk")!.GetValue(result)!);
        return result.GetType().GetProperty("Error")!.GetValue(result)!.ToString()!;
    }
}
