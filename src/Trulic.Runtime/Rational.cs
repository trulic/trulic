using System.Globalization;
using System.Numerics;

namespace Trulic.Runtime;

/// <summary>An immutable exact fraction. Operations never round or impose a numeric size limit.</summary>
public readonly struct Rational : IComparable<Rational>, IEquatable<Rational>
{
    private readonly BigInteger _denominatorMinusOne;
    public BigInteger Numerator { get; }
    public BigInteger Denominator => BigIntegerAllocation.Add(_denominatorMinusOne, BigInteger.One);

    public Rational(BigInteger numerator)
    {
        Numerator = numerator;
        _denominatorMinusOne = BigInteger.Zero;
    }

    public Rational(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.IsZero) throw new DivideByZeroException();
        if (denominator.Sign < 0) (numerator, denominator) = (-numerator, -denominator);
        if (denominator.IsOne)
        {
            Numerator = numerator;
            _denominatorMinusOne = BigInteger.Zero;
            return;
        }
        var gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(numerator), denominator);
        Numerator = numerator / gcd;
        _denominatorMinusOne = denominator / gcd - BigInteger.One;
    }

    public static Rational FromDecimal(decimal value)
    {
        var bits = decimal.GetBits(value);
        var coefficient = (BigInteger)(uint)bits[0]
            + ((BigInteger)(uint)bits[1] << 32) + ((BigInteger)(uint)bits[2] << 64);
        if (bits[3] < 0) coefficient = -coefficient;
        return new(coefficient, BigIntegerAllocation.Power(10, (bits[3] >> 16) & 255));
    }

    public static Rational ParseExact(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        var slash = text.IndexOf('/');
        if (slash >= 0)
        {
            if (text.LastIndexOf('/') != slash) throw new FormatException("Expected one fraction separator.");
            return ParseExact(text.Substring(0, slash)) / ParseExact(text.Substring(slash + 1));
        }
        var negative = text.StartsWith("-", StringComparison.Ordinal);
        var digits = negative ? text.Substring(1) : text;
        var point = digits.IndexOf('.');
        var coefficient = point < 0 ? digits : digits.Remove(point, 1);
        if (coefficient.Length == 0 || !AllAsciiDigits(coefficient)
            || point == 0 || point == digits.Length - 1)
            throw new FormatException("Expected decimal digits with an optional fractional part.");
        if (point < 0 && coefficient.Length <= 18)
        {
            long value = 0;
            for (var i = 0; i < coefficient.Length; i++)
                value = value * 10 + (coefficient[i] - '0');
            return new(negative ? -value : value);
        }
        var numerator = BigIntegerAllocation.ParseInteger(coefficient);
        if (negative) numerator = -numerator;
        return point < 0
            ? new(numerator)
            : new(numerator, BigIntegerAllocation.Power(10, digits.Length - point - 1));
    }

    private static bool AllAsciiDigits(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is < '0' or > '9')
                return false;
        }
        return true;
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
        if (BigInteger.Abs(Numerator) > (BigInteger.One << 96) - 1)
            throw new OverflowException("The exact value exceeds Decimal range.");
        var coefficient = BigInteger.Abs(Numerator)
            * BigIntegerAllocation.Power(2, scale - twos) * BigIntegerAllocation.Power(5, scale - fives);
        if (coefficient > (BigInteger.One << 96) - 1)
            throw new OverflowException("The exact value exceeds Decimal range.");
        return new decimal(unchecked((int)(uint)(coefficient & uint.MaxValue)),
            unchecked((int)(uint)((coefficient >> 32) & uint.MaxValue)),
            unchecked((int)(uint)((coefficient >> 64) & uint.MaxValue)),
            Numerator.Sign < 0, (byte)scale);
    }

    public static implicit operator Rational(long value) => new(value);
    public static implicit operator Rational(decimal value) => FromDecimal(value);

    public Rational Round(Rational grid, TrulicRounding mode)
    {
        if (grid.Numerator.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(grid));
        ValidateRoundingMode(mode);
        var units = this / grid;
        var quotient = BigInteger.DivRem(BigInteger.Abs(units.Numerator), units.Denominator, out var remainder);
        var midpoint = BigIntegerAllocation.Multiply(remainder, 2).CompareTo(units.Denominator);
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
        if (increment) quotient = BigIntegerAllocation.Add(quotient, BigInteger.One);
        return new Rational(BigIntegerAllocation.Multiply(quotient, units.Numerator.Sign)) * grid;
    }

    internal static void ValidateRoundingMode(TrulicRounding mode)
    {
        if (mode < TrulicRounding.HalfUp || mode > TrulicRounding.Away)
            throw new ArgumentOutOfRangeException(nameof(mode));
    }

    public bool IsOnGrid(Rational grid)
    {
        if (grid.Numerator.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(grid));
        return (this / grid).Denominator.IsOne;
    }

    public override string ToString() => Denominator.IsOne
        ? Numerator.ToString(CultureInfo.InvariantCulture)
        : Numerator.ToString(CultureInfo.InvariantCulture) + "/" + Denominator.ToString(CultureInfo.InvariantCulture);

    public long ToIntegerExact()
    {
        if (!Denominator.IsOne) throw new InvalidOperationException("The fraction is not integral.");
        return (long)Numerator;
    }

    public bool Equals(Rational other) => Numerator == other.Numerator && Denominator == other.Denominator;
    public override bool Equals(object? obj) => obj is Rational other && Equals(other);
    public override int GetHashCode() => unchecked(Numerator.GetHashCode() * 397 ^ Denominator.GetHashCode());
    public static bool operator ==(Rational left, Rational right) => left.Equals(right);
    public static bool operator !=(Rational left, Rational right) => !left.Equals(right);

    public int CompareTo(Rational other) =>
        BigIntegerAllocation.Multiply(Numerator, other.Denominator).CompareTo(BigIntegerAllocation.Multiply(other.Numerator, Denominator));

    public static Rational operator +(Rational a, Rational b) =>
        new(BigIntegerAllocation.Add(BigIntegerAllocation.Multiply(a.Numerator, b.Denominator),
                BigIntegerAllocation.Multiply(b.Numerator, a.Denominator)),
            BigIntegerAllocation.Multiply(a.Denominator, b.Denominator));
    public static Rational operator -(Rational a, Rational b) => a + -b;
    public static Rational operator -(Rational a) => new(-a.Numerator, a.Denominator);
    public static Rational operator *(Rational a, Rational b)
    {
        var first = BigInteger.GreatestCommonDivisor(BigInteger.Abs(a.Numerator), b.Denominator);
        var second = BigInteger.GreatestCommonDivisor(BigInteger.Abs(b.Numerator), a.Denominator);
        return new(BigIntegerAllocation.Multiply(a.Numerator / first, b.Numerator / second),
            BigIntegerAllocation.Multiply(a.Denominator / second, b.Denominator / first));
    }
    public static Rational operator /(Rational a, Rational b) =>
        a * new Rational(b.Denominator, b.Numerator);
    public static bool operator <(Rational a, Rational b) => a.CompareTo(b) < 0;
    public static bool operator >(Rational a, Rational b) => a.CompareTo(b) > 0;
    public static bool operator <=(Rational a, Rational b) => a.CompareTo(b) <= 0;
    public static bool operator >=(Rational a, Rational b) => a.CompareTo(b) >= 0;
}



