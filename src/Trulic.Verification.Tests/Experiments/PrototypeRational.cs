using System.Globalization;
using System.Numerics;
using Trulic.Runtime;

namespace Trulic.Verification.Tests.Experiments;

// Test-only arithmetic experiment; this type is not a Trulic language or runtime API.
internal readonly record struct PrototypeRational : IComparable<PrototypeRational>
{
    internal const int BitLimit = 4096;
    private readonly BigInteger _denominatorMinusOne;
    public BigInteger Numerator { get; }
    public BigInteger Denominator => _denominatorMinusOne + BigInteger.One;

    public PrototypeRational(BigInteger numerator) : this(numerator, BigInteger.One) { }

    public PrototypeRational(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.IsZero) throw new DivideByZeroException();
        if (BigInteger.Abs(numerator).GetBitLength() > BitLimit
            || BigInteger.Abs(denominator).GetBitLength() > BitLimit)
            throw new PrototypeBudgetException();
        if (denominator.Sign < 0) (numerator, denominator) = (-numerator, -denominator);
        var gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(numerator), denominator);
        Numerator = numerator / gcd;
        _denominatorMinusOne = denominator / gcd - BigInteger.One;
    }

    public static PrototypeRational FromDecimal(decimal value)
    {
        var bits = decimal.GetBits(value);
        var coefficient = (BigInteger)(uint)bits[0]
            + ((BigInteger)(uint)bits[1] << 32) + ((BigInteger)(uint)bits[2] << 64);
        if (bits[3] < 0) coefficient = -coefficient;
        return new(coefficient, BigInteger.Pow(10, (bits[3] >> 16) & 255));
    }

    public static PrototypeRational ParseExact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 1024) throw new PrototypeBudgetException();
        var digits = text.StartsWith('-') ? text[1..] : text;
        var point = digits.IndexOf('.', StringComparison.Ordinal);
        var coefficient = point < 0 ? digits : digits.Remove(point, 1);
        if (coefficient.Length == 0 || coefficient.Any(c => c is < '0' or > '9')
            || point == 0 || point == digits.Length - 1)
            throw new FormatException("Expected decimal digits with an optional fractional part.");
        var numerator = BigInteger.Parse(coefficient, CultureInfo.InvariantCulture);
        if (text.StartsWith('-')) numerator = -numerator;
        return new(numerator, BigInteger.Pow(10, point < 0 ? 0 : digits.Length - point - 1));
    }

    public decimal ToDecimalExact()
    {
        var denominator = Denominator;
        var twos = 0;
        var fives = 0;
        while (denominator % 2 == 0) { denominator /= 2; twos++; }
        while (denominator % 5 == 0) { denominator /= 5; fives++; }
        if (denominator != BigInteger.One)
            throw new InvalidOperationException("The fraction has no finite decimal expansion.");
        var scale = Math.Max(twos, fives);
        if (scale > 28) throw new OverflowException("The exact value exceeds Decimal precision.");
        var coefficient = BigInteger.Abs(Numerator)
            * BigInteger.Pow(2, scale - twos) * BigInteger.Pow(5, scale - fives);
        if (coefficient > (BigInteger.One << 96) - 1)
            throw new OverflowException("The exact value exceeds Decimal range.");
        return new decimal(unchecked((int)(uint)(coefficient & uint.MaxValue)),
            unchecked((int)(uint)((coefficient >> 32) & uint.MaxValue)),
            unchecked((int)(uint)((coefficient >> 64) & uint.MaxValue)),
            Numerator.Sign < 0, (byte)scale);
    }

    public PrototypeRational Round(PrototypeRational grid, TrulicRounding mode)
    {
        if (grid.Numerator.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(grid));
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        var units = this / grid;
        var quotient = BigInteger.DivRem(BigInteger.Abs(units.Numerator), units.Denominator, out var remainder);
        var midpoint = (remainder * 2).CompareTo(units.Denominator);
        var increment = !remainder.IsZero && mode switch
        {
            TrulicRounding.Floor => units.Numerator.Sign < 0,
            TrulicRounding.Ceiling => units.Numerator.Sign > 0,
            TrulicRounding.Truncate => false,
            TrulicRounding.Away => true,
            TrulicRounding.HalfUp => midpoint >= 0,
            TrulicRounding.HalfDown => midpoint > 0,
            TrulicRounding.HalfEven => midpoint > 0 || (midpoint == 0 && !quotient.IsEven),
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
        if (increment) quotient++;
        return new PrototypeRational(quotient * units.Numerator.Sign) * grid;
    }

    public bool IsOnGrid(PrototypeRational grid)
    {
        if (grid.Numerator.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(grid));
        return (this / grid).Denominator.IsOne;
    }

    public int CompareTo(PrototypeRational other) =>
        (Numerator * other.Denominator).CompareTo(other.Numerator * Denominator);

    public static PrototypeRational operator +(PrototypeRational a, PrototypeRational b) =>
        new(a.Numerator * b.Denominator + b.Numerator * a.Denominator, a.Denominator * b.Denominator);
    public static PrototypeRational operator -(PrototypeRational a, PrototypeRational b) => a + -b;
    public static PrototypeRational operator -(PrototypeRational a) => new(-a.Numerator, a.Denominator);
    public static PrototypeRational operator *(PrototypeRational a, PrototypeRational b)
    {
        var first = BigInteger.GreatestCommonDivisor(BigInteger.Abs(a.Numerator), b.Denominator);
        var second = BigInteger.GreatestCommonDivisor(BigInteger.Abs(b.Numerator), a.Denominator);
        return new((a.Numerator / first) * (b.Numerator / second),
            (a.Denominator / second) * (b.Denominator / first));
    }
    public static PrototypeRational operator /(PrototypeRational a, PrototypeRational b) =>
        a * new PrototypeRational(b.Denominator, b.Numerator);
    public static bool operator <(PrototypeRational a, PrototypeRational b) => a.CompareTo(b) < 0;
    public static bool operator >(PrototypeRational a, PrototypeRational b) => a.CompareTo(b) > 0;
    public static bool operator <=(PrototypeRational a, PrototypeRational b) => a.CompareTo(b) <= 0;
    public static bool operator >=(PrototypeRational a, PrototypeRational b) => a.CompareTo(b) >= 0;
}

internal sealed class PrototypeBudgetException : Exception;

internal static class PrototypeSettlement
{
    public static decimal[] Allocate(decimal total, params long[] weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        var amount = PrototypeRational.FromDecimal(total);
        var cent = new PrototypeRational(1, 100);
        if (total < 0 || !amount.IsOnGrid(cent)) throw new ArgumentOutOfRangeException(nameof(total));
        if (weights.Length == 0 || weights.Any(w => w < 0)) throw new ArgumentOutOfRangeException(nameof(weights));
        var sum = weights.Aggregate(BigInteger.Zero, (a, b) => a + b);
        if (sum.IsZero) throw new ArgumentOutOfRangeException(nameof(weights));
        var shares = weights.Select(w => amount * new PrototypeRational(w, sum)).ToArray();
        var settled = shares.Select(s => s.Round(cent, TrulicRounding.Floor)).ToArray();
        var used = settled.Aggregate(default(PrototypeRational), (a, b) => a + b);
        var left = (amount - used) / cent;
        if (!left.Denominator.IsOne || left.Numerator < 0 || left.Numerator >= weights.Length)
            throw new InvalidOperationException("Allocation remainder is outside its domain.");
        var order = Enumerable.Range(0, weights.Length)
            .OrderByDescending(i => shares[i] - settled[i]).ThenBy(i => i).ToArray();
        for (var i = 0; i < (int)left.Numerator; i++) settled[order[i]] += cent;
        return settled.Select(s => s.ToDecimalExact()).ToArray();
    }
}
