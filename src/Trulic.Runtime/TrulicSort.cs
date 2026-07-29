using System;
using System.Collections.Generic;
using System.Linq;

namespace Trulic.Runtime;

/// <summary>
/// The <c>.sort</c> intrinsic used by generated code. Trulic comparison is
/// ordinal (#375), but LINQ's <c>OrderBy</c> default comparer for a
/// <c>string</c> key is <c>string.CompareTo</c> = CurrentCulture — a sort
/// order that varies by machine locale and disagrees with the ordinal
/// <c>==</c>/<c>&lt;</c>. This helper keys the comparer off the (inferred)
/// key type, so a raw <c>string</c> key sorts ordinally while every other key
/// type keeps <c>Comparer&lt;TKey&gt;.Default</c> — including constrained
/// string aliases, whose <c>CompareTo</c> is already ordinal.
/// </summary>
public static class TrulicSort
{
    /// <summary>
    /// Stable ascending sort by <paramref name="keySelector"/> — ordinal for
    /// <c>string</c> keys, <c>Comparer&lt;TKey&gt;.Default</c> otherwise.
    /// </summary>
    public static IEnumerable<TSource> TrulicSortBy<TSource, TKey>(
        this IEnumerable<TSource> source, Func<TSource, TKey> keySelector)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (keySelector is null) throw new ArgumentNullException(nameof(keySelector));
        return source.OrderBy(keySelector, KeyComparer<TKey>.Instance);
    }

    private static class KeyComparer<TKey>
    {
        internal static readonly IComparer<TKey> Instance =
            typeof(TKey) == typeof(string)
                ? (IComparer<TKey>)(object)StringComparer.Ordinal
                : Comparer<TKey>.Default;
    }
}
