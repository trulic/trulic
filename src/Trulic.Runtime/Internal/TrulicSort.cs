using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// The <c>.sort</c> intrinsic used by generated code. LINQ's <c>OrderBy</c>
/// default comparer for a <c>string</c> key is <c>string.CompareTo</c> =
/// CurrentCulture, a sort order that varies by machine locale. The key sorts
/// through <see cref="TrulicOrdering"/> instead, which is also what
/// <c>&lt;</c> and a map's key order use.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicSort
{
    /// <summary>
    /// Stable ascending sort by <paramref name="keySelector"/>, in the order
    /// <see cref="TrulicOrdering.ComparerOf{T}"/> gives the key type.
    /// </summary>
    public static IEnumerable<TSource> TrulicSortBy<TSource, TKey>(
        this IEnumerable<TSource> source, Func<TSource, TKey> keySelector)
        where TKey : IComparable<TKey>
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (keySelector is null) throw new ArgumentNullException(nameof(keySelector));
        return source.OrderBy(keySelector, TrulicOrdering.ComparerOf<TKey>());
    }

    /// <summary>Stable ascending sort by a text key in the supplied linguistic order.</summary>
    public static IEnumerable<TSource> TrulicSortBy<TSource>(
        this IEnumerable<TSource> source,
        Func<TSource, string> keySelector,
        Collation collation)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (keySelector is null) throw new ArgumentNullException(nameof(keySelector));
        if (collation is null) throw new ArgumentNullException(nameof(collation));
        return collation.Apply(source, keySelector);
    }
}
