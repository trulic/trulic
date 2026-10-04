using System;
using System.Text;

namespace Trulic.Runtime;

/// <summary>
/// Canonical string semantics used by generated code (#375): <c>.length</c>
/// counts Unicode code points, and NFC normalization happens at the ingest
/// boundary. Centralizing the semantics here keeps every emitted call site on
/// one verified implementation instead of inheriting the host default, UTF-16
/// <c>string.Length</c>. Every <c>Length</c> overload returns a <c>long</c>,
/// the C# type of <c>Integer</c>: the host infers a lambda's result type from
/// it, so an <c>int</c> built a list no <c>List&lt;Integer&gt;</c> accepts.
/// <para>Ordering is the same rule under a second name, and it lives in
/// <see cref="TrulicOrdering"/> — the seam a <c>verify</c> row and a
/// <c>Comparer&lt;T&gt;</c> both reach, which a <c>string</c> helper cannot
/// serve.</para>
/// </summary>
public static class TrulicString
{
    /// <summary>
    /// The Trulic <c>.length</c> of a string: the number of Unicode code
    /// points, not UTF-16 code units — <c>"👍"</c> has length
    /// 1. A surrogate pair counts as one; a lone (ill-formed) surrogate counts
    /// as one code point rather than throwing, so length is total. Combining
    /// marks count individually (length is code points, not grapheme
    /// clusters): the NFD spelling of <c>"café"</c> has length 5, the NFC
    /// spelling 4 — which is why ingest normalizes to NFC (<see cref="TryNfc"/>).
    /// </summary>
    public static long Length(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        var count = 0;
        for (var i = 0; i < value.Length; i++)
        {
            count++;
            // netstandard2.0 has no Rune/EnumerateRunes; a surrogate-pair-aware
            // scan is equivalent for counting code points (a lone surrogate
            // counts as one).
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                i++;
        }
        return count;
    }

    /// <summary>Tests an ordinal prefix. An empty prefix matches.</summary>
    public static bool StartsWith(string value, string prefix)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (prefix is null) throw new ArgumentNullException(nameof(prefix));
        if (!value.StartsWith(prefix, StringComparison.Ordinal)) return false;
        return prefix.Length == 0
            || prefix.Length == value.Length
            || !SplitsPair(value, prefix.Length);
    }

    /// <summary>Tests an ordinal suffix. An empty suffix matches.</summary>
    public static bool EndsWith(string value, string suffix)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (suffix is null) throw new ArgumentNullException(nameof(suffix));
        if (!value.EndsWith(suffix, StringComparison.Ordinal)) return false;
        var start = value.Length - suffix.Length;
        return start == 0 || start == value.Length || !SplitsPair(value, start);
    }

    /// <summary>Returns at most <paramref name="count"/> Unicode code points
    /// from the clamped <paramref name="start"/> position.</summary>
    public static string Slice(string value, long start, long count)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (count <= 0 || value.Length == 0) return string.Empty;

        var remainingStart = Math.Max(0, start);
        var first = 0;
        while (first < value.Length && remainingStart > 0)
        {
            first += CodePointWidthAt(value, first);
            remainingStart--;
        }
        if (remainingStart > 0 || first == value.Length) return string.Empty;

        var last = first;
        while (last < value.Length && count > 0)
        {
            last += CodePointWidthAt(value, last);
            count--;
        }
        return value.Substring(first, last - first);
    }

    private static int CodePointWidthAt(string value, int index) =>
        char.IsHighSurrogate(value[index])
        && index + 1 < value.Length
        && char.IsLowSurrogate(value[index + 1])
            ? 2
            : 1;

    private static bool SplitsPair(string value, int boundary) =>
        char.IsHighSurrogate(value[boundary - 1])
        && char.IsLowSurrogate(value[boundary]);

    /// <summary>The Trulic <c>.length</c> of a list: its element count. This
    /// overload lets one emitted call form dispatch by receiver type.</summary>
    public static long Length<T>(TrulicList<T> list) => list.Length;

    /// <summary>The Trulic <c>.length</c> of a map: its entry count.</summary>
    public static long Length<TKey, TValue>(TrulicMap<TKey, TValue> map)
        where TKey : notnull => map.Length;

    /// <summary>The Trulic <c>.length</c> of a byte string: its byte
    /// count.</summary>
    public static long Length(TrulicBytes bytes) => bytes.Length;

    /// <summary>The Trulic <c>.length</c> of an array (e.g. a <c>.split</c>
    /// result): its element count.</summary>
    public static long Length<T>(T[] array)
    {
        if (array is null) throw new ArgumentNullException(nameof(array));
        return array.Length;
    }

    /// <summary>
    /// Normalizes <paramref name="value"/> to Unicode NFC, the canonical form
    /// of every Trulic string value at the sanctioned ingest seams (boundary
    /// parsers and source literals). Ill-formed UTF-16 (a lone surrogate)
    /// cannot be normalized and is returned unchanged — use
    /// <see cref="TryNfc"/> where such input must be rejected instead.
    /// </summary>
    public static string Nfc(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        try
        {
            return value.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return value;
        }
    }

    /// <summary>
    /// Normalizes <paramref name="value"/> to Unicode NFC. Returns
    /// <c>false</c> (with the original value) when the input is ill-formed
    /// UTF-16 and cannot be normalized, so boundary parsers can reject it as
    /// <c>InvalidFormat</c> rather than crash or admit an unnormalizable value.
    /// </summary>
    public static bool TryNfc(string value, out string normalized)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        try
        {
            normalized = value.Normalize(NormalizationForm.FormC);
            return true;
        }
        catch (ArgumentException)
        {
            normalized = value;
            return false;
        }
    }
}
