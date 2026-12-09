using System.Numerics;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Tests.Runtime;

public class BigIntegerAllocationTests
{
    public static TheoryData<string, TrulicRounding, Type> FailureCells()
    {
        var cells = new TheoryData<string, TrulicRounding, Type>();
        foreach (var mode in Enum.GetValues<TrulicRounding>())
            cells.Add("grid", mode, typeof(OutOfMemoryException));
        cells.Add("kernel", TrulicRounding.HalfEven, typeof(OutOfMemoryException));
        cells.Add("fraction", TrulicRounding.HalfEven, typeof(InvalidOperationException));
        cells.Add("precision", TrulicRounding.HalfEven, typeof(OverflowException));
        cells.Add("decimal-range", TrulicRounding.HalfEven, typeof(OverflowException));
        cells.Add("integer-range", TrulicRounding.HalfEven, typeof(OverflowException));
        return cells;
    }

    [Theory]
    [MemberData(nameof(FailureCells))]
    public void CapacityLossAndExplicitConversionFailures_StayDistinct(string route, TrulicRounding mode, Type expected)
    {
        Action operation = route switch
        {
            "grid" => () => TrulicMath.Round(new Rational(1, 3), int.MaxValue, mode),
            "kernel" => () => BigIntegerAllocation.Power(10, int.MaxValue),
            "fraction" => () => new Rational(1, 3).ToDecimalExact(),
            "precision" => () => new Rational(1, BigInteger.Pow(10, 29)).ToDecimalExact(),
            "decimal-range" => () => new Rational(BigInteger.Pow(10, 30)).ToDecimalExact(),
            "integer-range" => () => new Rational(BigInteger.One << 100).ToIntegerExact(),
            _ => throw new ArgumentOutOfRangeException(nameof(route)),
        };
        Assert.IsType(expected, Record.Exception(operation));
    }
}
