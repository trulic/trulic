using System.Globalization;
using System.Numerics;

namespace Trulic.Runtime;

/// <summary>An immutable exact fraction. Operations never round or impose a numeric size limit.</summary>
public readonly struct Rational : IComparable<Rational>, IComparable, IEquatable<Rational>
{
    private sealed class BigPayload
    {
        public readonly BigInteger Numerator;
        public readonly BigInteger Denominator;

        public BigPayload(BigInteger numerator, BigInteger denominator)
        {
            Numerator = numerator;
            Denominator = denominator;
        }
    }

    private static readonly long[] Pow10 =
    [
        1L,
        10L,
        100L,
        1_000L,
        10_000L,
        100_000L,
        1_000_000L,
        10_000_000L,
        100_000_000L,
        1_000_000_000L,
        10_000_000_000L,
        100_000_000_000L,
        1_000_000_000_000L,
        10_000_000_000_000L,
        100_000_000_000_000L,
        1_000_000_000_000_000L,
        10_000_000_000_000_000L,
        100_000_000_000_000_000L,
        1_000_000_000_000_000_000L,
    ];

    private static readonly BigInteger MinFastNumerator = new(long.MinValue + 1);
    private static readonly BigInteger MaxFastValue = new(long.MaxValue);

    // Canonical invariant:
    // - When _big is null, the value is _num / (_denMinusOne + 1) in lowest terms,
    //   with _num in [long.MinValue + 1, long.MaxValue] and _denMinusOne in [0, long.MaxValue - 1].
    //   default(Rational) therefore represents 0/1.
    // - When _big is non-null, the reduced fraction does not fit in the fast-path range.
    private readonly long _num;
    private readonly long _denMinusOne;
    private readonly BigPayload? _big;

    public BigInteger Numerator => _big is not null
        ? _big.Numerator
        : _num == 0 ? BigInteger.Zero : _num == 1 ? BigInteger.One : new BigInteger(_num);

    public BigInteger Denominator => _big is not null
        ? _big.Denominator
        : _denMinusOne == 0 ? BigInteger.One : new BigInteger(_denMinusOne + 1);

    private bool IsZero => _big is null && _num == 0;
    private bool IsIntegral => _big is null ? _denMinusOne == 0 : _big.Denominator.IsOne;
    private int Sign => _big is null ? Math.Sign(_num) : _big.Numerator.Sign;

    private Rational(long numerator, long denominatorMinusOne, bool _)
    {
        _num = numerator;
        _denMinusOne = denominatorMinusOne;
        _big = null;
    }

    private Rational(BigPayload big)
    {
        _num = 0;
        _denMinusOne = 0;
        _big = big;
    }

    private static Rational FromLong(long value) => value == long.MinValue
        ? new Rational(new BigPayload(new BigInteger(long.MinValue), BigInteger.One))
        : new Rational(value, 0, true);

    private static Rational FromReduced(BigInteger numerator, BigInteger denominator)
    {
        if (denominator <= MaxFastValue && numerator >= MinFastNumerator && numerator <= MaxFastValue)
            return new Rational((long)numerator, (long)denominator - 1, true);
        return new Rational(new BigPayload(numerator, denominator));
    }

    private static Rational ReduceLong(long numerator, long denominator)
    {
        if (numerator == 0)
            return default;
        if (denominator == 1)
            return new Rational(numerator, 0, true);
        var gcd = (long)Gcd((ulong)(numerator < 0 ? -numerator : numerator), (ulong)denominator);
        return new Rational(numerator / gcd, (denominator / gcd) - 1, true);
    }

    public Rational(BigInteger numerator)
    {
        if (numerator >= MinFastNumerator && numerator <= MaxFastValue)
        {
            _num = (long)numerator;
            _denMinusOne = 0;
            _big = null;
            return;
        }
        _num = 0;
        _denMinusOne = 0;
        _big = new BigPayload(numerator, BigInteger.One);
    }

    public Rational(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.IsZero) throw new DivideByZeroException();
        if (numerator.IsZero)
        {
            _num = 0;
            _denMinusOne = 0;
            _big = null;
            return;
        }
        if (denominator.Sign < 0) (numerator, denominator) = (-numerator, -denominator);
        if (denominator.IsOne)
        {
            if (numerator >= MinFastNumerator && numerator <= MaxFastValue)
            {
                _num = (long)numerator;
                _denMinusOne = 0;
                _big = null;
                return;
            }
            _num = 0;
            _denMinusOne = 0;
            _big = new BigPayload(numerator, BigInteger.One);
            return;
        }
        if (denominator <= MaxFastValue && numerator >= MinFastNumerator && numerator <= MaxFastValue)
        {
            var n = (long)numerator;
            var d = (long)denominator;
            var gcdLong = (long)Gcd((ulong)(n < 0 ? -n : n), (ulong)d);
            _num = n / gcdLong;
            _denMinusOne = (d / gcdLong) - 1;
            _big = null;
            return;
        }
        var gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(numerator), denominator);
        var reducedNum = numerator / gcd;
        var reducedDen = denominator / gcd;
        if (reducedDen <= MaxFastValue && reducedNum >= MinFastNumerator && reducedNum <= MaxFastValue)
        {
            _num = (long)reducedNum;
            _denMinusOne = (long)reducedDen - 1;
            _big = null;
            return;
        }
        _num = 0;
        _denMinusOne = 0;
        _big = new BigPayload(reducedNum, reducedDen);
    }

    public static Rational FromDecimal(decimal value)
    {
        var bits = decimal.GetBits(value);
        var scale = (bits[3] >> 16) & 255;
        if (bits[2] == 0 && scale < Pow10.Length)
        {
            var magnitude = ((ulong)(uint)bits[1] << 32) | (uint)bits[0];
            if (magnitude <= (ulong)long.MaxValue)
            {
                var signed = bits[3] < 0 ? -(long)magnitude : (long)magnitude;
                return ReduceLong(signed, Pow10[scale]);
            }
        }
        var coefficient = (BigInteger)(uint)bits[0]
            + ((BigInteger)(uint)bits[1] << 32) + ((BigInteger)(uint)bits[2] << 64);
        if (bits[3] < 0) coefficient = -coefficient;
        return new(coefficient, BigIntegerAllocation.Power(10, scale));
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
        var scale = point < 0 ? 0 : digits.Length - point - 1;
        if (coefficient.Length <= 18 && scale < Pow10.Length)
        {
            long value = 0;
            for (var i = 0; i < coefficient.Length; i++)
                value = value * 10 + (coefficient[i] - '0');
            var signed = negative ? -value : value;
            return scale == 0 ? FromLong(signed) : ReduceLong(signed, Pow10[scale]);
        }
        var numerator = BigIntegerAllocation.ParseInteger(coefficient);
        if (negative) numerator = -numerator;
        return point < 0
            ? new(numerator)
            : new(numerator, BigIntegerAllocation.Power(10, scale));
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
        var numerator = Numerator;
        if (BigInteger.Abs(numerator) > (BigInteger.One << 96) - 1)
            throw new OverflowException("The exact value exceeds Decimal range.");
        var coefficient = BigInteger.Abs(numerator)
            * BigIntegerAllocation.Power(2, scale - twos) * BigIntegerAllocation.Power(5, scale - fives);
        if (coefficient > (BigInteger.One << 96) - 1)
            throw new OverflowException("The exact value exceeds Decimal range.");
        return new decimal(unchecked((int)(uint)(coefficient & uint.MaxValue)),
            unchecked((int)(uint)((coefficient >> 32) & uint.MaxValue)),
            unchecked((int)(uint)((coefficient >> 64) & uint.MaxValue)),
            numerator.Sign < 0, (byte)scale);
    }

    public static implicit operator Rational(long value) => FromLong(value);
    public static implicit operator Rational(decimal value) => FromDecimal(value);

    public Rational Round(Rational grid, TrulicRounding mode)
    {
        if (grid.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(grid));
        ValidateRoundingMode(mode);
        var units = this / grid;
        if (units._big is null)
        {
            if (units._denMinusOne == 0)
                return this;
            var den = units._denMinusOne + 1;
            var sign = Math.Sign(units._num);
            var absNum = sign < 0 ? -units._num : units._num;
            var quotient = Math.DivRem(absNum, den, out var remainder);
            var midpoint = remainder.CompareTo(den - remainder);
            var increment = remainder != 0 && mode switch
            {
                TrulicRounding.Floor => sign < 0,
                TrulicRounding.Ceiling => sign > 0,
                TrulicRounding.Truncate => false,
                TrulicRounding.Away => true,
                TrulicRounding.HalfUp => midpoint >= 0,
                TrulicRounding.HalfDown => midpoint > 0,
                TrulicRounding.HalfEven => midpoint > 0 || (midpoint == 0 && (quotient & 1) != 0),
                _ => throw new ArgumentOutOfRangeException(nameof(mode)),
            };
            if (increment)
            {
                if (quotient == long.MaxValue)
                    return new Rational(BigIntegerAllocation.Multiply(new BigInteger(quotient) + BigInteger.One, sign)) * grid;
                quotient++;
            }
            return FromLong(sign * quotient) * grid;
        }
        var bigNum = units._big.Numerator;
        var bigDen = units._big.Denominator;
        var bigQuotient = BigInteger.DivRem(BigInteger.Abs(bigNum), bigDen, out var bigRemainder);
        var bigMidpoint = BigIntegerAllocation.Multiply(bigRemainder, 2).CompareTo(bigDen);
        var bigIncrement = !bigRemainder.IsZero && mode switch
        {
            TrulicRounding.Floor => bigNum.Sign < 0,
            TrulicRounding.Ceiling => bigNum.Sign > 0,
            TrulicRounding.Truncate => false,
            TrulicRounding.Away => true,
            TrulicRounding.HalfUp => bigMidpoint >= 0,
            TrulicRounding.HalfDown => bigMidpoint > 0,
            TrulicRounding.HalfEven => bigMidpoint > 0 || (bigMidpoint == 0 && !bigQuotient.IsEven),
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
        if (bigIncrement) bigQuotient = BigIntegerAllocation.Add(bigQuotient, BigInteger.One);
        return new Rational(BigIntegerAllocation.Multiply(bigQuotient, bigNum.Sign)) * grid;
    }

    internal static void ValidateRoundingMode(TrulicRounding mode)
    {
        if (mode < TrulicRounding.HalfUp || mode > TrulicRounding.Away)
            throw new ArgumentOutOfRangeException(nameof(mode));
    }

    public bool IsOnGrid(Rational grid)
    {
        if (grid.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(grid));
        return (this / grid).IsIntegral;
    }

    public override string ToString()
    {
        if (_big is null)
        {
            return _denMinusOne == 0
                ? _num.ToString(CultureInfo.InvariantCulture)
                : _num.ToString(CultureInfo.InvariantCulture) + "/" + (_denMinusOne + 1).ToString(CultureInfo.InvariantCulture);
        }
        return _big.Denominator.IsOne
            ? _big.Numerator.ToString(CultureInfo.InvariantCulture)
            : _big.Numerator.ToString(CultureInfo.InvariantCulture) + "/" + _big.Denominator.ToString(CultureInfo.InvariantCulture);
    }

    public long ToIntegerExact()
    {
        if (!IsIntegral) throw new InvalidOperationException("The fraction is not integral.");
        return _big is null ? _num : (long)_big.Numerator;
    }

    public bool Equals(Rational other)
    {
        if (_big is null && other._big is null)
            return _num == other._num && _denMinusOne == other._denMinusOne;
        if (_big is not null && other._big is not null)
            return _big.Numerator == other._big.Numerator && _big.Denominator == other._big.Denominator;
        return false;
    }

    public override bool Equals(object? obj) => obj is Rational other && Equals(other);

    public override int GetHashCode() => _big is null
        ? unchecked(_num.GetHashCode() * 397 ^ (_denMinusOne + 1).GetHashCode())
        : unchecked(_big.Numerator.GetHashCode() * 397 ^ _big.Denominator.GetHashCode());

    public static bool operator ==(Rational left, Rational right) => left.Equals(right);
    public static bool operator !=(Rational left, Rational right) => !left.Equals(right);

    public int CompareTo(Rational other)
    {
        if (_big is null && other._big is null)
        {
            var s1 = Math.Sign(_num);
            var s2 = Math.Sign(other._num);
            if (s1 != s2) return s1.CompareTo(s2);
            if (s1 == 0) return 0;
            if (_denMinusOne == other._denMinusOne) return _num.CompareTo(other._num);
            if (TryMultiply(_num, other._denMinusOne + 1, out var lhs)
                && TryMultiply(other._num, _denMinusOne + 1, out var rhs))
                return lhs.CompareTo(rhs);
        }
        return BigIntegerAllocation.Multiply(Numerator, other.Denominator)
            .CompareTo(BigIntegerAllocation.Multiply(other.Numerator, Denominator));
    }

    /// <summary>The order against a boxed value, as <see cref="CompareTo(Rational)"/> gives it. An untyped comparer
    /// (<c>Comparer&lt;object&gt;.Default</c>, which <c>TrulicOrdering.Compare</c> takes for an object pair) reaches a
    /// Rational only through this; without it, two boxed Rationals do not order. A null is below every value.</summary>
    public int CompareTo(object? obj) => obj switch
    {
        null => 1,
        Rational other => CompareTo(other),
        _ => throw new ArgumentException($"A Rational does not order against a {obj.GetType().Name}.", nameof(obj)),
    };

    public static Rational operator +(Rational a, Rational b)
    {
        if (a.IsZero) return b;
        if (b.IsZero) return a;
        if (a._big is null && b._big is null)
        {
            if (a._denMinusOne == b._denMinusOne)
            {
                if (TryAdd(a._num, b._num, out var sum))
                    return ReduceLong(sum, a._denMinusOne + 1);
            }
            else
            {
                var da = a._denMinusOne + 1;
                var db = b._denMinusOne + 1;
                var g = (long)Gcd((ulong)da, (ulong)db);
                var daOverG = da / g;
                var dbOverG = db / g;
                if (TryMultiply(a._num, dbOverG, out var termA)
                    && TryMultiply(b._num, daOverG, out var termB)
                    && TryAdd(termA, termB, out var num)
                    && TryMultiply(daOverG, db, out var den))
                {
                    return ReduceLong(num, den);
                }
            }
        }
        var aDen = a.Denominator;
        var bDen = b.Denominator;
        return new(
            BigIntegerAllocation.Add(
                BigIntegerAllocation.Multiply(a.Numerator, bDen),
                BigIntegerAllocation.Multiply(b.Numerator, aDen)),
            BigIntegerAllocation.Multiply(aDen, bDen));
    }

    public static Rational operator -(Rational a, Rational b) => a + -b;

    public static Rational operator -(Rational a)
    {
        if (a._big is null)
            return new Rational(-a._num, a._denMinusOne, true);
        return FromReduced(-a._big.Numerator, a._big.Denominator);
    }

    public static Rational operator *(Rational a, Rational b)
    {
        if (a.IsZero || b.IsZero) return default;
        if (a._big is null && b._big is null)
        {
            var da = a._denMinusOne + 1;
            var db = b._denMinusOne + 1;
            var g1 = (long)Gcd((ulong)(a._num < 0 ? -a._num : a._num), (ulong)db);
            var g2 = (long)Gcd((ulong)(b._num < 0 ? -b._num : b._num), (ulong)da);
            if (TryMultiply(a._num / g1, b._num / g2, out var num)
                && TryMultiply(da / g2, db / g1, out var den))
            {
                return new Rational(num, den - 1, true);
            }
        }
        var aNum = a.Numerator;
        var aDen = a.Denominator;
        var bNum = b.Numerator;
        var bDen = b.Denominator;
        var first = BigInteger.GreatestCommonDivisor(BigInteger.Abs(aNum), bDen);
        var second = BigInteger.GreatestCommonDivisor(BigInteger.Abs(bNum), aDen);
        return FromReduced(
            BigIntegerAllocation.Multiply(aNum / first, bNum / second),
            BigIntegerAllocation.Multiply(aDen / second, bDen / first));
    }

    public static Rational operator /(Rational a, Rational b)
    {
        if (b.IsZero) throw new DivideByZeroException();
        if (a.IsZero) return default;
        if (b._big is null)
        {
            var bDen = b._denMinusOne + 1;
            var reciprocal = b._num < 0
                ? new Rational(-bDen, (-b._num) - 1, true)
                : new Rational(bDen, b._num - 1, true);
            return a * reciprocal;
        }
        return a * new Rational(b._big.Denominator, b._big.Numerator);
    }

    public static bool operator <(Rational a, Rational b) => a.CompareTo(b) < 0;
    public static bool operator >(Rational a, Rational b) => a.CompareTo(b) > 0;
    public static bool operator <=(Rational a, Rational b) => a.CompareTo(b) <= 0;
    public static bool operator >=(Rational a, Rational b) => a.CompareTo(b) >= 0;

    private static ulong Gcd(ulong a, ulong b)
    {
        while (b != 0)
        {
            var r = a % b;
            a = b;
            b = r;
        }
        return a;
    }

    private static bool TryAdd(long a, long b, out long result)
    {
        if (b > 0 && a > long.MaxValue - b)
        {
            result = 0;
            return false;
        }
        if (b < 0 && a < (long.MinValue + 1) - b)
        {
            result = 0;
            return false;
        }
        result = a + b;
        return true;
    }

    private static bool TryMultiply(long a, long b, out long result)
    {
        if (a == 0 || b == 0)
        {
            result = 0;
            return true;
        }
        var absA = (ulong)(a < 0 ? -a : a);
        var absB = (ulong)(b < 0 ? -b : b);
        if (absA > (ulong)long.MaxValue / absB)
        {
            result = 0;
            return false;
        }
        var product = (long)(absA * absB);
        result = (a < 0) ^ (b < 0) ? -product : product;
        return true;
    }
}
