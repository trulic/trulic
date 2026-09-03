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
/// <see cref="Compare{T}"/> takes the host default, which throws, exactly as
/// it did before the seam.</para>
/// </summary>
public static class TrulicOrdering
{
    /// <summary>
    /// The order of two values: negative when <paramref name="left"/> is below
    /// <paramref name="right"/>, zero when neither is below the other, positive
    /// otherwise. Text orders by <see cref="CompareText"/>; every other type
    /// takes the host's default order, which carries no culture.
    /// </summary>
    public static int Compare<T>(T? left, T? right)
    {
        if (left is string leftText && right is string rightText)
            return CompareText(leftText, rightText);
        // A null on one side of a text comparison: `is string` cannot see the
        // pair, so the type argument answers instead.
        if (typeof(T) == typeof(string))
            return Text.Compare(left as string, right as string);
        return Comparer<T?>.Default.Compare(left, right);
    }

    /// <summary>
    /// The order above, as a comparer — for a host API that takes one
    /// (a sorted map, an <c>OrderBy</c>).
    /// </summary>
    public static IComparer<T> ComparerOf<T>() => KeyComparer<T>.Instance;

    private static readonly TextComparer Text = new TextComparer();

    /// <summary>
    /// The unit two <c>String</c> values order by: the UTF-16 code unit.
    /// §3.1.2 of <c>docs/language-reference.md</c> states the unit; this
    /// function is where it lives.
    /// </summary>
    private static int CompareText(string left, string right) =>
        string.CompareOrdinal(left, right);

    private sealed class TextComparer : IComparer<string>
    {
        // A null sorts below every string, the rule a sorted host collection
        // needs and the one `StringComparer.Ordinal` follows.
        public int Compare(string? x, string? y) =>
            x is null ? (y is null ? 0 : -1)
            : y is null ? 1
            : CompareText(x, y);
    }

    private static class KeyComparer<T>
    {
        internal static readonly IComparer<T> Instance =
            typeof(T) == typeof(string)
                ? (IComparer<T>)(object)Text
                : Comparer<T>.Default;
    }
}
