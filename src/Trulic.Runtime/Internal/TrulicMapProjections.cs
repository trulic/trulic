using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// Compile targets for the map read-back intrinsics `Keys` and `Values`
/// (#729).
/// <para>
/// Both enumerate in ascending key order, which is the order
/// <see cref="TrulicMap{TKey, TValue}"/> stores in — a sorted dictionary
/// keyed by <see cref="TrulicOrdering"/>, which orders a string by code point
/// (ADR-0032), chosen under #431 so iteration is not hash-ordered. §3.12
/// promises that order, so the store cannot become hash-ordered without
/// breaking a documented one.
/// </para>
/// <para>
/// `entries` has no counterpart here. An entry is a key beside a value, and
/// Trulic has no tuple type to carry the pair (ADR-0027).
/// </para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicMapProjections
{
    /// <summary>The keys, in ascending key order.</summary>
    public static IEnumerable<TKey> TrulicKeys<TKey, TValue>(this TrulicMap<TKey, TValue> map)
        where TKey : notnull =>
        map.Select(entry => entry.Key);

    /// <summary>The values, ordered by their keys.</summary>
    public static IEnumerable<TValue> TrulicValues<TKey, TValue>(this TrulicMap<TKey, TValue> map)
        where TKey : notnull =>
        map.Select(entry => entry.Value);
}
