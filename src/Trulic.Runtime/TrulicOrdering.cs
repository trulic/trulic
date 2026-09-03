using System.Collections.Generic;

namespace Trulic.Runtime;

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
/// and stays refused (TRULIC2055, ADR-0020); a <c>Bytes</c> value reaching
/// <see cref="Compare{T}"/> takes the host default, which throws.</para>
/// </summary>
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
    /// The order above, as a comparer — for a host API that takes one
    /// (a sorted map, an <c>OrderBy</c>). It calls
    /// <see cref="Compare{T}"/>, so a comparer and a direct comparison
    /// cannot answer one pair differently.
    /// </summary>
    public static IComparer<T> ComparerOf<T>() => OrderingComparer<T>.Instance;

    /// <summary>
    /// How two <c>String</c> values order: by the Unicode code point, which is
    /// the unit §3.1.2 of <c>docs/language-reference.md</c> states and the unit
    /// <c>.length</c> counts (ADR-0032). The result is the lexicographic order
    /// of the two code-point sequences.
    ///
    /// <para>The host offers no such comparison on netstandard2.0:
    /// <c>string.CompareOrdinal</c> reads the UTF-16 code unit, so it puts
    /// every supplementary character below <c>U+E000</c>–<c>U+FFFF</c> — a
    /// lead surrogate is <c>D800</c>–<c>DBFF</c>. The two answers agree on all
    /// other text. <c>Rune</c> and <c>CommonPrefixLength</c> are net-core
    /// members this target does not have, so the scan below is by hand: it
    /// runs over code UNITS, which costs one comparison per character, and
    /// decodes only where the two strings differ.
    /// <c>TextOrderingBenchmarks</c> measures it against the host's own
    /// comparison, and ADR-0032 carries the numbers.</para>
    ///
    /// <para>Ill-formed UTF-16 has no code point, and a lone surrogate orders
    /// by its own code unit — inside <c>D800</c>–<c>DFFF</c>, so below the BMP
    /// tail and below every supplementary character. That keeps the order
    /// total over every <c>string</c> the host can hold. The boundary parsers
    /// reject ill-formed input rather than order it, but a source literal and
    /// a host-side constructor both still reach here (ADR-0032).</para>
    ///
    /// <para>Zero means the two strings are ordinally equal, which
    /// <see cref="TrulicMap{TKey,TValue}"/> key identity depends on: the scan
    /// returns zero only after it has read equal units to the end of both, so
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

        // `index` is where the UNITS differ, which need not be where a code
        // point starts. It does not when the shared unit before it is a high
        // surrogate: that unit opens the code point the difference falls
        // inside. Reading from `index` would then compare halves of different
        // characters -- "\uD83D\uDE00" against "\uD83D\uFFFF" gives DE00
        // (56,832) below FFFF (65,535), while the code points are 1F600
        // (128,512) above D83D (55,357).
        //
        // Backing up one unit fixes it, and `index - 1` is a decode boundary
        // on BOTH sides: a high surrogate is never the second half of a pair,
        // and the prefix is shared, so the same unit sits there on each. Four
        // continuations follow from there, and the two reads below cover all
        // of them:
        //
        //   both close the pair   -> two supplementary code points, ordered by
        //                            their trails, which is monotone in the
        //                            code point;
        //   one closes, one not   -> a value >= 0x10000 against a lone lead in
        //                            D800-DBFF, so the pair wins;
        //   neither closes        -> both decode to the SAME lone lead, which
        //                            is the only case that reads equal, and
        //                            the block below advances past it.
        if (index > 0 && char.IsHighSurrogate(left[index - 1])) index--;

        var leftPoint = CodePointAt(left, index);
        var rightPoint = CodePointAt(right, index);
        if (leftPoint == rightPoint)
        {
            // The fourth continuation: both sides left that surrogate
            // unpaired, so it is one code point on each and the difference is
            // the unit after it. Reachable only after the back-up, since two
            // distinct starting units cannot decode to one scalar.
            index++;
            leftPoint = CodePointAt(left, index);
            rightPoint = CodePointAt(right, index);
        }
        return leftPoint < rightPoint ? -1 : 1;
    }

    /// <summary>
    /// The code point <paramref name="index"/> begins, or the code unit itself
    /// where that unit starts no well-formed pair.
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
