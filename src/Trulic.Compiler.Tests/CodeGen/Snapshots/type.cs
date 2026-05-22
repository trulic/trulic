// ==========================================================================
// Currency.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Runtime;

namespace Snapshot.Types;

public readonly record struct Currency(
    string Value) : IComparable<Currency>
{
    public static Currency Create(string value)
    {
        return new Currency(value);
    }

    public static bool Validate(string value)
    {
        return true;
    }

    public static implicit operator string(Currency self) => self.Value;

    public int CompareTo(Currency other) => 
        Comparer<string>.Default.Compare(Value, other.Value);

    public static bool operator >(Currency left, Currency right) => left.CompareTo(right) > 0;
    public static bool operator <(Currency left, Currency right) => left.CompareTo(right) < 0;
    public static bool operator >=(Currency left, Currency right) => left.CompareTo(right) >= 0;
    public static bool operator <=(Currency left, Currency right) => left.CompareTo(right) <= 0;

    public override string ToString() => Value.ToString();
}

// ==========================================================================
// Money.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Runtime;

namespace Snapshot.Types;

/// <remarks>
/// <para><strong>Constraints:</strong></para>
/// <list type="bullet">
///   <item><description>value &gt;= 0.0 rejects InvalidMoney(&quot;must be non-negative&quot;)</description></item>
/// </list>
/// </remarks>
public readonly record struct Money(
    decimal Value) : IComparable<Money>
{
    public static Money Create(decimal value)
    {
        if (!((value >= 0.0m)))
            throw new ArgumentException("Validation failed for Money");
        return new Money(value);
    }

    public static bool Validate(decimal value)
    {
        if (!((value >= 0.0m))) return false;
        return true;
    }

    public static implicit operator decimal(Money self) => self.Value;

    public int CompareTo(Money other) => 
        Comparer<decimal>.Default.Compare(Value, other.Value);

    public static bool operator >(Money left, Money right) => left.CompareTo(right) > 0;
    public static bool operator <(Money left, Money right) => left.CompareTo(right) < 0;
    public static bool operator >=(Money left, Money right) => left.CompareTo(right) >= 0;
    public static bool operator <=(Money left, Money right) => left.CompareTo(right) <= 0;

    public override string ToString() => Value.ToString();
}
