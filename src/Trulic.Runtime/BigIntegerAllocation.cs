using System.Globalization;
using System.Numerics;

namespace Trulic.Runtime;

/// <summary>BigInteger implementation capacity is allocation loss, not Rational overflow.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types",
    Justification = "The backend capacity ceiling is an operational resource failure, not a mathematical precondition.")]
internal static class BigIntegerAllocation
{
    internal static BigInteger Add(BigInteger left, BigInteger right)
    {
        try { return left + right; }
        catch (OverflowException exception) { throw Capacity(exception); }
    }

    internal static BigInteger Multiply(BigInteger left, BigInteger right)
    {
        try { return left * right; }
        catch (OverflowException exception) { throw Capacity(exception); }
    }

    internal static BigInteger Power(int value, int exponent)
    {
        try { return BigInteger.Pow(value, exponent); }
        catch (OverflowException exception) { throw Capacity(exception); }
    }

    internal static BigInteger ParseInteger(string value)
    {
        try { return BigInteger.Parse(value, CultureInfo.InvariantCulture); }
        catch (OverflowException exception) { throw Capacity(exception); }
    }

    private static OutOfMemoryException Capacity(OverflowException exception) =>
        new("Exact arithmetic exceeds the host allocation capacity.", exception);
}
