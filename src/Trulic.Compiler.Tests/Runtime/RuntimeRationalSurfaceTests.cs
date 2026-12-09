using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Tests.Runtime;

public class RuntimeRationalSurfaceTests
{
    public static IEnumerable<object[]> Modes => Enum.GetValues<TrulicRounding>().Select(mode => new object[] { mode });

    [Theory]
    [MemberData(nameof(Modes))]
    public void PlaceQuantization_RetainsRational(TrulicRounding mode) =>
        Assert.IsType<Rational>((object)TrulicMath.Round(0.1m, 2, mode));

    [Theory]
    [MemberData(nameof(Modes))]
    public void IncrementQuantization_RetainsRational(TrulicRounding mode) =>
        Assert.IsType<Rational>((object)TrulicMath.RoundToIncrement(0.1m, 0.01m, mode));

    [Fact]
    public void PlaceQuantization_IsIndependentOfDecimalScale() =>
        Assert.Equal(new Rational(1), TrulicMath.Round(1m, 29, TrulicRounding.HalfEven));
}
