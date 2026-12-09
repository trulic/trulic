using System.Collections.Generic;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// Ordering for a Trulic value, at every emitted call site.
///
/// <para>The host default is culture-sensitive: <c>Comparer&lt;string&gt;.Default</c>
/// is <c>string.CompareTo</c>, which reads <c>CurrentCulture</c>. It puts
/// <c>"a"</c> below <c>"B"</c> under <c>en-US</c> and above it under an ordinal
/// order, so a rule — and the <c>verify</c> row that evidences it — answers by
/// the machine's locale. That contradicts the determinism guarantee in
/// <c>README.md</c> ("What Trulic Guarantees") and §3.1.2 of
/// <c>docs/language-reference.md</c>.</para>
///
/// <para>This is the one place that knows how text orders, the way
/// <see cref="TrulicEquality"/> is the one place that knows how
/// <c>Bytes</c> compares equal. Every emitted ordering — a constrained alias's
/// <c>CompareTo</c>, a raw <c>String</c> <c>&lt;</c>, a <c>verify</c> row's
/// four ordering operators, a map's key order and a <c>.sort</c> key — routes
/// here, so no caller re-derives the rule.
/// <c>OrderingSeamConvergenceTests</c> holds that line.</para>
///
/// <para>The seam answers <c>String</c> ordering. <c>Bytes</c> has no order
/// and stays refused (TRULIC2117, ADR-0020); a <c>Bytes</c> value reaching
/// <see cref="Compare{T}"/> takes the host default, which throws.</para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicOrdering
{
    /// <summary>
    /// The order of two values: negative when <paramref name="left"/> is below
    /// <paramref name="right"/>, zero when neither is below the other, positive
    /// otherwise. Text orders by <see cref="CompareText"/>; every other type
    /// takes the host's default order, which for a type of its own is that
    /// type's <c>CompareTo</c>.
    /// </summary>
    public static int Compare<T>(T? left, T? right)
    {
        if (left is string leftText && right is string rightText)
            return CompareText(leftText, rightText);
        // A null on one side of a text comparison: `is string` cannot see the
        // pair, so the type argument answers instead.
        if (typeof(T) == typeof(string))
            return CompareTextOrNull(left as string, right as string);
        return Comparer<T?>.Default.Compare(left, right);
    }

    /// <summary>
    /// The order of two <see cref="Option{T}"/> values (#1148): <c>None</c> is
    /// below every <c>Some</c>, and two <c>Some</c> values order by
    /// <see cref="Compare{T}"/> over their payloads. Analysis admits the
    /// comparison only over a payload type that orders (TRULIC2126).
    /// </summary>
    internal static int CompareOptions<T>(Option<T> left, Option<T> right)
    {
        if (left.IsNone) return right.IsSome ? -1 : 0;
        if (right.IsNone) return 1;
        return Compare(left.Value, right.Value);
    }

    /// <summary>
    /// The order above, as a comparer — for a host API that takes one
    /// (a sorted map, an <c>OrderBy</c>). It calls
    /// <see cref="Compare{T}"/>, so a comparer and a direct comparison
    /// cannot answer one pair differently.
    /// </summary>
    public static IComparer<T> ComparerOf<T>() => OrderingComparer<T>.Instance;

    /// <summary>
    /// How two <c>String</c> values order: the lexicographic order of their
    /// Unicode code-point sequences (§3.1.2, ADR-0032, which also gives the
    /// rule for ill-formed UTF-16 and why the scan walks code units).
    ///
    /// <para>Zero means the two strings are ordinally equal, which
    /// <see cref="TrulicMap{TKey,TValue}"/> key identity depends on: the scan
    /// returns zero only after reading equal units to the end of both, so
    /// code-point equality and code-unit equality are one answer.
    /// <c>TextCodePointOrderTests</c> states that property and the rest.</para>
    /// </summary>
    private static int CompareText(string left, string right)
    {
        var shorter = left.Length < right.Length ? left.Length : right.Length;
        var index = 0;
        while (index < shorter && left[index] == right[index]) index++;
        if (index == shorter)
        {
            if (left.Length == right.Length) return 0;
            return left.Length < right.Length ? -1 : 1;
        }

        // A high surrogate before the difference opens the code point the
        // difference falls inside, so `index` is not a decode boundary and
        // reading from it compares halves of different characters. ADR-0032
        // enumerates the four continuations this back-up covers.
        if (index > 0 && char.IsHighSurrogate(left[index - 1])) index--;

        var leftPoint = CodePointAt(left, index);
        var rightPoint = CodePointAt(right, index);
        if (leftPoint == rightPoint)
        {
            // Both sides left that surrogate unpaired, so the difference is
            // the unit after it.
            index++;
            leftPoint = CodePointAt(left, index);
            rightPoint = CodePointAt(right, index);
        }
        return leftPoint < rightPoint ? -1 : 1;
    }

    /// <summary>
    /// The code point that starts at <paramref name="index"/>, or that unit's
    /// own value when it starts no well-formed surrogate pair.
    /// </summary>
    private static int CodePointAt(string text, int index)
    {
        var unit = text[index];
        return char.IsHighSurrogate(unit)
            && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1])
            ? char.ConvertToUtf32(unit, text[index + 1])
            : unit;
    }

    /// <summary>The order above with a null on either side: a null sorts below
    /// every string, the rule a sorted host collection needs.</summary>
    private static int CompareTextOrNull(string? left, string? right) =>
        left is null ? (right is null ? 0 : -1)
        : right is null ? 1
        : CompareText(left, right);

    private sealed class OrderingComparer<T> : IComparer<T>
    {
        internal static readonly OrderingComparer<T> Instance = new OrderingComparer<T>();

        public int Compare(T? x, T? y) => TrulicOrdering.Compare(x, y);
    }
}
