using System;
using System.Globalization;
using System.Numerics;

namespace Trulic.Verification.Smt.Ir;

/// <summary>
/// Exact arbitrary-precision rational number with a compact 24-byte zero-allocation <see cref="long"/>
/// fast path (backed by <see cref="Int128"/> intermediates) and boxed <see cref="BigInteger"/> fallback.
/// Invariants: <see cref="Denominator"/> is always strictly positive and coprime with <see cref="Numerator"/>.
/// </summary>
internal readonly struct BigRational : IEquatable<BigRational>, IComparable<BigRational>
{
    public static readonly BigRational Zero = new(0, 1);
    public static readonly BigRational One = new(1, 1);
    public static readonly BigRational MinusOne = new(-1, 1);

    private static readonly BigInteger DecimalMaxMantissa = new(79228162514264337593543950335m);
    private static readonly Int128 DecimalMaxMantissaInt128 = (Int128)79228162514264337593543950335m;
    private static readonly Int128[] Pow5Table = BuildPow5Table();

    private static Int128[] BuildPow5Table()
    {
        var table = new Int128[29];
        table[0] = 1;
        for (var i = 1; i < table.Length; i++)
            table[i] = table[i - 1] * 5;
        return table;
    }

    private sealed class BigPayload(BigInteger num, BigInteger den)
    {
        public readonly BigInteger Num = num;
        public readonly BigInteger Den = den;
    }

    // When _big is null, the value is _numSmall / _denSmall with _denSmall > 0.
    // When _big is non-null, the value is _big.Num / _big.Den with _big.Den > 0.
    private readonly long _numSmall;
    private readonly long _denSmall;
    private readonly BigPayload? _big;

    private BigRational(long num, long den)
    {
        _numSmall = num;
        _denSmall = den;
        _big = null;
    }

    private BigRational(BigInteger num, BigInteger den)
    {
        if (num >= long.MinValue + 1 && num <= long.MaxValue && den <= long.MaxValue)
        {
            _numSmall = (long)num;
            _denSmall = (long)den;
            _big = null;
        }
        else
        {
            _numSmall = 0;
            _denSmall = 0;
            _big = new BigPayload(num, den);
        }
    }

    public static BigRational FromInt64(long value)
    {
        if (value == long.MinValue)
            return new BigRational(new BigInteger(value), BigInteger.One);
        return new BigRational(value, 1);
    }

    public static BigRational FromBigInteger(BigInteger value) =>
        Create(value, BigInteger.One);

    public static BigRational Create(long num, long den)
    {
        if (den == 0) throw new DivideByZeroException();
        if (num == 0) return Zero;
        if (num == long.MinValue || den == long.MinValue)
            return Create(new BigInteger(num), new BigInteger(den));
        if (den < 0)
        {
            num = -num;
            den = -den;
        }
        if (den == 1) return new BigRational(num, 1);
        var g = Gcd(num < 0 ? -num : num, den);
        return new BigRational(num / g, den / g);
    }

    public static BigRational Create(BigInteger num, BigInteger den)
    {
        if (den.IsZero) throw new DivideByZeroException();
        if (num.IsZero) return Zero;
        if (den.Sign < 0)
        {
            num = -num;
            den = -den;
        }
        if (den.IsOne) return new BigRational(num, BigInteger.One);
        var g = BigInteger.GreatestCommonDivisor(BigInteger.Abs(num), den);
        if (!g.IsOne)
        {
            num /= g;
            den /= g;
        }
        return new BigRational(num, den);
    }

    private static BigRational CreateFromInt128(Int128 num, Int128 den)
    {
        if (den == 0) throw new DivideByZeroException();
        if (num == 0) return Zero;
        if (den < 0)
        {
            if (num == Int128.MinValue || den == Int128.MinValue)
                return Create((BigInteger)num, (BigInteger)den);
            num = -num;
            den = -den;
        }
        if (den != 1)
        {
            if (num == Int128.MinValue)
                return Create((BigInteger)num, (BigInteger)den);
            var absNum = num < 0 ? -num : num;
            var g = Gcd128(absNum, den);
            if (g > 1)
            {
                num /= g;
                den /= g;
            }
        }
        if (num >= long.MinValue + 1 && num <= long.MaxValue && den <= long.MaxValue)
            return new BigRational((long)num, (long)den);
        return new BigRational((BigInteger)num, (BigInteger)den);
    }

    public bool IsZero => _big is not null ? _big.Num.IsZero : _numSmall == 0;
    public bool IsOne => _big is null && _numSmall == 1 && _denSmall == 1;
    public bool IsInteger => _big is not null ? _big.Den.IsOne : _denSmall == 1;
    public int Sign => _big is not null ? _big.Num.Sign : Math.Sign(_numSmall);

    public BigInteger Numerator => _big is not null ? _big.Num : new BigInteger(_numSmall);
    public BigInteger Denominator => _big is not null ? _big.Den : new BigInteger(_denSmall);

    public static BigRational Parse(string text)
    {
        if (TryParse(text, out var value)) return value;
        throw new FormatException($"Cannot parse rational numeral '{text}'.");
    }

    public static bool TryParse(string text, out BigRational value)
    {
        value = Zero;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var span = text.AsSpan().Trim();
        var negative = false;
        if (span.Length > 0 && span[0] == '-')
        {
            negative = true;
            span = span[1..].Trim();
        }
        var slash = span.IndexOf('/');
        if (slash >= 0)
        {
            if (!TryParse(span[..slash].ToString(), out var top)
                || !TryParse(span[(slash + 1)..].ToString(), out var bottom)
                || bottom.IsZero)
                return false;
            value = top / bottom;
            if (negative) value = -value;
            return true;
        }
        var dot = span.IndexOf('.');
        if (dot < 0)
        {
            if (long.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out var small))
            {
                value = negative ? FromInt64(-small) : FromInt64(small);
                return true;
            }
            if (BigInteger.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out var big))
            {
                value = FromBigInteger(negative ? -big : big);
                return true;
            }
            return false;
        }
        var intPart = span[..dot];
        var fracPart = span[(dot + 1)..];
        var digits = string.Concat(intPart, fracPart);
        if (!BigInteger.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var num))
            return false;
        if (negative) num = -num;
        var den = BigInteger.Pow(10, fracPart.Length);
        value = Create(num, den);
        return true;
    }

    public bool TryGetInt64(out long value)
    {
        if (_big is null && _denSmall == 1)
        {
            value = _numSmall;
            return true;
        }
        value = 0;
        return false;
    }

    public static BigRational operator -(BigRational a) =>
        a._big is not null
            ? new BigRational(-a._big.Num, a._big.Den)
            : new BigRational(-a._numSmall, a._denSmall);

    public static BigRational operator +(BigRational a, BigRational b)
    {
        if (a.IsZero) return b;
        if (b.IsZero) return a;
        if (a._big is null && b._big is null)
        {
            if (a._denSmall == b._denSmall)
            {
                var n = (Int128)a._numSmall + b._numSmall;
                if (a._denSmall == 1 && n >= long.MinValue + 1 && n <= long.MaxValue)
                    return new BigRational((long)n, 1);
                return CreateFromInt128(n, a._denSmall);
            }
            if (a._denSmall == 1)
            {
                var num = (Int128)a._numSmall * b._denSmall + b._numSmall;
                return CreateFromInt128(num, b._denSmall);
            }
            if (b._denSmall == 1)
            {
                var num = (Int128)b._numSmall * a._denSmall + a._numSmall;
                return CreateFromInt128(num, a._denSmall);
            }
            var g = Gcd(a._denSmall, b._denSmall);
            var aDen = a._denSmall / g;
            var bDen = b._denSmall / g;
            var num2 = (Int128)a._numSmall * bDen + (Int128)b._numSmall * aDen;
            var den = (Int128)aDen * b._denSmall;
            return CreateFromInt128(num2, den);
        }
        return Create(a.Numerator * b.Denominator + b.Numerator * a.Denominator, a.Denominator * b.Denominator);
    }

    public static BigRational operator -(BigRational a, BigRational b) => a + (-b);

    public static BigRational operator *(BigRational a, BigRational b)
    {
        if (a.IsZero || b.IsZero) return Zero;
        if (a.IsOne) return b;
        if (b.IsOne) return a;
        if (a._big is null && b._big is null)
        {
            if (a._denSmall == 1 && b._denSmall == 1)
            {
                var p = (Int128)a._numSmall * b._numSmall;
                if (p >= long.MinValue + 1 && p <= long.MaxValue)
                    return new BigRational((long)p, 1);
                return new BigRational((BigInteger)p, BigInteger.One);
            }
            var g1 = b._denSmall == 1 ? 1 : Gcd(a._numSmall < 0 ? -a._numSmall : a._numSmall, b._denSmall);
            var g2 = a._denSmall == 1 ? 1 : Gcd(b._numSmall < 0 ? -b._numSmall : b._numSmall, a._denSmall);
            var num = (Int128)(a._numSmall / g1) * (b._numSmall / g2);
            var den = (Int128)(a._denSmall / g2) * (b._denSmall / g1);
            return CreateFromInt128(num, den);
        }
        return Create(a.Numerator * b.Numerator, a.Denominator * b.Denominator);
    }

    public static BigRational operator /(BigRational a, BigRational b)
    {
        if (b.IsZero) throw new DivideByZeroException();
        if (a.IsZero) return Zero;
        if (b.IsOne) return a;
        if (a._big is null && b._big is null)
        {
            var bNum = b._numSmall;
            var bDen = b._denSmall;
            if (bNum < 0)
            {
                bNum = -bNum;
                bDen = -bDen;
            }
            var g1 = bNum == 1 ? 1 : Gcd(a._numSmall < 0 ? -a._numSmall : a._numSmall, bNum);
            var g2 = a._denSmall == 1 ? 1 : Gcd(bDen < 0 ? -bDen : bDen, a._denSmall);
            var num = (Int128)(a._numSmall / g1) * (bDen / g2);
            var den = (Int128)(a._denSmall / g2) * (bNum / g1);
            return CreateFromInt128(num, den);
        }
        return Create(a.Numerator * b.Denominator, a.Denominator * b.Numerator);
    }

    public BigRational Abs() => Sign < 0 ? -this : this;

    public BigRational FloorRational()
    {
        if (_big is null)
        {
            if (_denSmall == 1) return this;
            var q = _numSmall / _denSmall;
            var r = _numSmall % _denSmall;
            return new BigRational(r < 0 ? q - 1 : q, 1);
        }
        return FromBigInteger(Floor());
    }

    public BigRational CeilingRational()
    {
        if (_big is null)
        {
            if (_denSmall == 1) return this;
            var q = _numSmall / _denSmall;
            var r = _numSmall % _denSmall;
            return new BigRational(r > 0 ? q + 1 : q, 1);
        }
        return FromBigInteger(Ceiling());
    }

    public BigInteger Floor()
    {
        if (_big is null)
        {
            if (_denSmall == 1) return _numSmall;
            var q = _numSmall / _denSmall;
            var r = _numSmall % _denSmall;
            return r < 0 ? q - 1 : q;
        }
        if (_big.Den.IsOne) return _big.Num;
        var qb = BigInteger.DivRem(_big.Num, _big.Den, out var rb);
        return rb.Sign < 0 ? qb - 1 : qb;
    }

    public BigInteger Ceiling()
    {
        if (_big is null)
        {
            if (_denSmall == 1) return _numSmall;
            var q = _numSmall / _denSmall;
            var r = _numSmall % _denSmall;
            return r > 0 ? q + 1 : q;
        }
        if (_big.Den.IsOne) return _big.Num;
        var qb = BigInteger.DivRem(_big.Num, _big.Den, out var rb);
        return rb.Sign > 0 ? qb + 1 : qb;
    }

    /// <summary>
    /// Returns true iff this exact rational is representable as a .NET <see cref="decimal"/>
    /// (i.e. matches Trulic's <c>HeldExactly</c> axiom: <c>value * 10^k</c> is an integer in
    /// <c>[-DecimalMaxMantissa, DecimalMaxMantissa]</c> for some <c>k in 0..28</c>).
    /// </summary>
    public bool IsExactDecimal()
    {
        if (_big is null)
        {
            if (_denSmall == 1) return true;
            var restSmall = _denSmall;
            var twosSmall = (int)long.TrailingZeroCount(restSmall);
            restSmall >>= twosSmall;
            var fivesSmall = 0;
            while (restSmall % 5 == 0) { restSmall /= 5; fivesSmall++; }
            if (restSmall != 1) return false;
            var scaleSmall = Math.Max(twosSmall, fivesSmall);
            if (scaleSmall > 28) return false;
            var factor = twosSmall >= fivesSmall
                ? Pow5Table[twosSmall - fivesSmall]
                : (Int128)1 << (fivesSmall - twosSmall);
            var absSmall = _numSmall < 0 ? -_numSmall : _numSmall;
            return (Int128)absSmall <= DecimalMaxMantissaInt128 / factor;
        }

        var num = _big.Num;
        var den = _big.Den;
        var twos = 0;
        var fives = 0;
        var rest = den;
        while ((rest & 1) == 0) { rest >>= 1; twos++; }
        while (rest % 5 == 0) { rest /= 5; fives++; }
        if (!rest.IsOne) return false;
        var minScale = Math.Max(twos, fives);
        if (minScale > 28) return false;
        var absNum = BigInteger.Abs(num);
        if (den.IsOne) return absNum <= DecimalMaxMantissa;
        var scaled = absNum * BigInteger.Pow(10, minScale) / den;
        return scaled <= DecimalMaxMantissa;
    }

    public int CompareTo(BigRational other)
    {
        if (_big is null && other._big is null)
        {
            if (_denSmall == other._denSmall) return _numSmall.CompareTo(other._numSmall);
            var lhs = (Int128)_numSmall * other._denSmall;
            var rhs = (Int128)other._numSmall * _denSmall;
            return lhs.CompareTo(rhs);
        }
        return (Numerator * other.Denominator).CompareTo(other.Numerator * Denominator);
    }

    public bool Equals(BigRational other) =>
        _big is null && other._big is null
            ? _numSmall == other._numSmall && _denSmall == other._denSmall
            : Numerator == other.Numerator && Denominator == other.Denominator;

    public override bool Equals(object? obj) => obj is BigRational other && Equals(other);

    public override int GetHashCode() =>
        _big is null
            ? HashCode.Combine(_numSmall, _denSmall)
            : HashCode.Combine(_big.Num, _big.Den);

    public static bool operator ==(BigRational a, BigRational b) => a.Equals(b);
    public static bool operator !=(BigRational a, BigRational b) => !a.Equals(b);
    public static bool operator <(BigRational a, BigRational b) => a.CompareTo(b) < 0;
    public static bool operator <=(BigRational a, BigRational b) => a.CompareTo(b) <= 0;
    public static bool operator >(BigRational a, BigRational b) => a.CompareTo(b) > 0;
    public static bool operator >=(BigRational a, BigRational b) => a.CompareTo(b) >= 0;

    public string ToSmtLib2Int()
    {
        if (_big is null)
        {
            return _numSmall < 0
                ? string.Create(CultureInfo.InvariantCulture, $"(- {-_numSmall})")
                : _numSmall.ToString(CultureInfo.InvariantCulture);
        }
        var n = _big.Num;
        return n.Sign < 0
            ? $"(- {BigInteger.Abs(n).ToString(CultureInfo.InvariantCulture)})"
            : n.ToString(CultureInfo.InvariantCulture);
    }

    public string ToSmtLib2Real()
    {
        if (_big is null)
        {
            if (_denSmall == 1)
            {
                return _numSmall < 0
                    ? string.Create(CultureInfo.InvariantCulture, $"(- {-_numSmall}.0)")
                    : string.Create(CultureInfo.InvariantCulture, $"{_numSmall}.0");
            }
            return _numSmall < 0
                ? string.Create(CultureInfo.InvariantCulture, $"(/ (- {-_numSmall}.0) {_denSmall}.0)")
                : string.Create(CultureInfo.InvariantCulture, $"(/ {_numSmall}.0 {_denSmall}.0)");
        }
        var n = _big.Num;
        var d = _big.Den;
        if (d.IsOne)
        {
            return n.Sign < 0
                ? $"(- {BigInteger.Abs(n).ToString(CultureInfo.InvariantCulture)}.0)"
                : $"{n.ToString(CultureInfo.InvariantCulture)}.0";
        }
        var numText = n.Sign < 0
            ? $"(- {BigInteger.Abs(n).ToString(CultureInfo.InvariantCulture)}.0)"
            : $"{n.ToString(CultureInfo.InvariantCulture)}.0";
        return $"(/ {numText} {d.ToString(CultureInfo.InvariantCulture)}.0)";
    }

    /// <summary>Renders in Z3's model output format accepted by <c>Z3Values.Render</c> and <c>Z3Values.Rational</c>.</summary>
    public string ToModelString()
    {
        if (_big is null)
        {
            return _denSmall == 1
                ? _numSmall.ToString(CultureInfo.InvariantCulture)
                : string.Create(CultureInfo.InvariantCulture, $"{_numSmall}/{_denSmall}");
        }
        var n = _big.Num;
        var d = _big.Den;
        if (d.IsOne)
            return n.ToString(CultureInfo.InvariantCulture);
        return $"{n.ToString(CultureInfo.InvariantCulture)}/{d.ToString(CultureInfo.InvariantCulture)}";
    }

    public override string ToString() => ToModelString();

    private static long Gcd(long a, long b)
    {
        while (b != 0)
        {
            var t = a % b;
            a = b;
            b = t;
        }
        return a;
    }

    private static Int128 Gcd128(Int128 a, Int128 b)
    {
        while (b != 0)
        {
            var t = a % b;
            a = b;
            b = t;
        }
        return a;
    }
}

/// <summary>
/// Infinitesimal rational pair <c>Real + Eps * δ</c> (with <c>0 &lt; δ ≪ 1</c>)
/// for exact strict inequalities in Dual Simplex (Dutertre &amp; de Moura 2006).
/// </summary>
internal readonly struct DeltaRational : IEquatable<DeltaRational>, IComparable<DeltaRational>
{
    public static readonly DeltaRational Zero = new(BigRational.Zero, BigRational.Zero);

    public BigRational Real { get; }
    public BigRational Eps { get; }

    public DeltaRational(BigRational real, BigRational eps)
    {
        Real = real;
        Eps = eps;
    }

    public DeltaRational(BigRational real) : this(real, BigRational.Zero) { }

    public static DeltaRational StrictUpper(BigRational bound) => new(bound, BigRational.MinusOne);
    public static DeltaRational StrictLower(BigRational bound) => new(bound, BigRational.One);

    public static DeltaRational operator +(DeltaRational a, DeltaRational b) =>
        new(a.Real + b.Real, a.Eps + b.Eps);

    public static DeltaRational operator -(DeltaRational a, DeltaRational b) =>
        new(a.Real - b.Real, a.Eps - b.Eps);

    public static DeltaRational operator *(BigRational c, DeltaRational a) =>
        new(c * a.Real, c * a.Eps);

    public int CompareTo(DeltaRational other)
    {
        var cmp = Real.CompareTo(other.Real);
        return cmp != 0 ? cmp : Eps.CompareTo(other.Eps);
    }

    public bool Equals(DeltaRational other) => Real == other.Real && Eps == other.Eps;
    public override bool Equals(object? obj) => obj is DeltaRational other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Real, Eps);

    public static bool operator ==(DeltaRational a, DeltaRational b) => a.Equals(b);
    public static bool operator !=(DeltaRational a, DeltaRational b) => !a.Equals(b);
    public static bool operator <(DeltaRational a, DeltaRational b) => a.CompareTo(b) < 0;
    public static bool operator <=(DeltaRational a, DeltaRational b) => a.CompareTo(b) <= 0;
    public static bool operator >(DeltaRational a, DeltaRational b) => a.CompareTo(b) > 0;
    public static bool operator >=(DeltaRational a, DeltaRational b) => a.CompareTo(b) >= 0;

    public override string ToString() => Eps.IsZero ? Real.ToString() : $"{Real}+{Eps}δ";
}
