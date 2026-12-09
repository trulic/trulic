using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// The <c>.sum</c>, <c>.count</c>, <c>.min</c> and <c>.max</c> intrinsics
/// used by generated code (§3.12). They are here rather than LINQ's own so
/// that a whole-number total is the 64-bit checked <c>Integer</c> the language
/// declares — LINQ's <c>Sum</c> infers <c>int</c> from a small literal — and
/// so that a key orders through <see cref="TrulicOrdering"/>, which is also
/// what <c>sort</c>, <c>&lt;</c> and a map's key order use. Extension
/// methods, as <see cref="TrulicSort.TrulicSortBy{TSource, TKey}"/> is, so a
/// receiver that is no sequence meets the host's own "no such member".
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicAggregate
{
    /// <summary>The checked total of a whole-number selector; zero over an
    /// empty sequence.</summary>
    public static long TrulicSum<TSource>(this IEnumerable<TSource> source, Func<TSource, long> selector)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (selector is null) throw new ArgumentNullException(nameof(selector));
        long total = 0;
        foreach (var item in source)
            total = checked(total + selector(item));
        return total;
    }

    /// <summary>The total of a decimal selector; zero over an empty sequence.</summary>
    public static Rational TrulicSum<TSource>(this IEnumerable<TSource> source, Func<TSource, decimal> selector)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (selector is null) throw new ArgumentNullException(nameof(selector));
        Rational total = default;
        foreach (var item in source)
            total += selector(item);
        return total;
    }

    public static Rational TrulicSum<TSource>(this IEnumerable<TSource> source, Func<TSource, Rational> selector)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (selector is null) throw new ArgumentNullException(nameof(selector));
        Rational total = default;
        foreach (var item in source) total += selector(item);
        return total;
    }

    /// <summary>The number of elements the predicate accepts.</summary>
    public static long TrulicCount<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (predicate is null) throw new ArgumentNullException(nameof(predicate));
        long count = 0;
        foreach (var item in source)
        {
            if (predicate(item)) count++;
        }
        return count;
    }

    /// <summary>The first element whose key is below every other's, or
    /// <c>None</c> over an empty sequence.</summary>
    public static Option<TSource> TrulicMinBy<TSource, TKey>(
        this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) =>
        Extremum(source, keySelector, below: true);

    /// <summary>The first element whose key is above every other's, or
    /// <c>None</c> over an empty sequence.</summary>
    public static Option<TSource> TrulicMaxBy<TSource, TKey>(
        this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) =>
        Extremum(source, keySelector, below: false);

    // A strict comparison keeps the FIRST of equal keys, in sequence order,
    // for `min` and `max` alike.
    private static Option<TSource> Extremum<TSource, TKey>(
        IEnumerable<TSource> source, Func<TSource, TKey> keySelector, bool below)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (keySelector is null) throw new ArgumentNullException(nameof(keySelector));
        var found = false;
        TSource best = default!;
        TKey bestKey = default!;
        foreach (var item in source)
        {
            var key = keySelector(item);
            if (!found)
            {
                found = true;
                best = item;
                bestKey = key;
                continue;
            }
            var order = TrulicOrdering.Compare(key, bestKey);
            if (below ? order < 0 : order > 0)
            {
                best = item;
                bestKey = key;
            }
        }
        return found ? Option.Some(best) : Option<TSource>.CreateNone();
    }
}
