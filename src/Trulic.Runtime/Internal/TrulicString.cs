using System;
using System.Collections.Generic;
using System.Text;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// Canonical string semantics used by generated code (#375): <c>.Length</c>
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
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicString
{
    /// <summary>
    /// The Trulic <c>.Length</c> of a string: the number of Unicode code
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
        return CountCodePoints(value, value.Length);
    }

    private static long CountCodePoints(string value, int end)
    {
        var count = 0;
        for (var i = 0; i < end; i++)
        {
            count++;
            // netstandard2.0 has no Rune/EnumerateRunes; a surrogate-pair-aware
            // scan is equivalent for counting code points (a lone surrogate
            // counts as one).
            if (char.IsHighSurrogate(value[i]) && i + 1 < end && char.IsLowSurrogate(value[i + 1]))
                i++;
        }
        return count;
    }

    public static Option<long> IndexOf(string value, string part)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (part is null) throw new ArgumentNullException(nameof(part));
        if (part.Length == 0) return Option.Some(0L);
        var offset = FindPart(value, part, 0);
        return offset < 0 ? Option.None<long>() : Option.Some(CountCodePoints(value, offset));
    }

    private static int FindPart(string value, string part, int from)
    {
        while (from <= value.Length - part.Length)
        {
            var at = value.IndexOf(part, from, StringComparison.Ordinal);
            if (at < 0) return -1;
            var end = at + part.Length;
            if ((at == 0 || !SplitsPair(value, at)) && (end == value.Length || !SplitsPair(value, end)))
                return at;
            from = at + 1;
        }
        return -1;
    }

    public static bool IsAsciiDigit(string value) =>
        value.Length == 1 && value[0] is >= '0' and <= '9';

    public static bool IsAsciiLetter(string value) =>
        value.Length == 1 && value[0] is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    public static bool IsAsciiLetterOrDigit(string value) => IsAsciiLetter(value) || IsAsciiDigit(value);

    public static bool IsAsciiHexDigit(string value) =>
        IsAsciiDigit(value) || value.Length == 1 && value[0] is >= 'A' and <= 'F' or >= 'a' and <= 'f';

    public static Option<long> TryParseInteger(string value)
    {
        var start = DigitsStart(value);
        if (start == value.Length) return Option.None<long>();
        for (var i = start; i < value.Length; i++)
            if (value[i] is < '0' or > '9') return Option.None<long>();
        return long.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out var result)
            ? Option.Some(result) : Option.None<long>();
    }

    public static Option<decimal> TryParseDecimal(string value)
    {
        var start = DigitsStart(value);
        var end = value.Length;
        var point = value.IndexOf('.');
        if (start == end || point == start || point == end - 1)
            return Option.None<decimal>();
        if (point >= 0)
            while (end > point + 1 && value[end - 1] == '0') end--;
        var scale = point < 0 ? 0 : end - point - 1;
        if (scale > 28) return Option.None<decimal>();

        // Build the coefficient at scale zero. Decimal.TryParse can round away significant digits.
        decimal coefficient = 0;
        for (var i = start; i < end; i++)
        {
            if (i == point) continue;
            var digit = value[i] - '0';
            if (digit is < 0 or > 9 || coefficient > (decimal.MaxValue - digit) / 10m)
                return Option.None<decimal>();
            coefficient = coefficient * 10m + digit;
        }
        var bits = decimal.GetBits(coefficient);
        return Option.Some(new decimal(bits[0], bits[1], bits[2], value[0] == '-', (byte)scale));
    }

    private static int DigitsStart(string value) =>
        value.Length > 0 && value[0] is '+' or '-' ? 1 : 0;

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

    /// <summary>
    /// Removes the leading and trailing code points of the Unicode
    /// <c>White_Space</c> property (<see cref="IsWhiteSpace"/>). Every other
    /// code point stays, so U+200B and U+FEFF are kept.
    /// </summary>
    public static string Trim(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        var first = 0;
        while (first < value.Length && IsWhiteSpace(value[first])) first++;
        var last = value.Length;
        while (last > first && IsWhiteSpace(value[last - 1])) last--;
        return value.Substring(first, last - first);
    }

    /// <summary>
    /// The 25 code points of the Unicode <c>White_Space</c> property, stated
    /// here rather than read from the host so a host Unicode version cannot
    /// move <see cref="Trim"/>. All are in the Basic Multilingual Plane, so a
    /// surrogate is never one.
    /// </summary>
    private static bool IsWhiteSpace(char c) => (int)c switch
    {
        >= 0x0009 and <= 0x000D => true,
        0x0020 or 0x0085 or 0x00A0 or 0x1680 => true,
        >= 0x2000 and <= 0x200A => true,
        0x2028 or 0x2029 or 0x202F or 0x205F or 0x3000 => true,
        _ => false,
    };

    /// <summary>
    /// Replaces every non-overlapping ordinal occurrence of
    /// <paramref name="old"/>, left to right. An empty <paramref name="old"/>
    /// returns <paramref name="value"/> unchanged, and a match never starts or
    /// ends inside a surrogate pair.
    /// </summary>
    public static string Replace(string value, string old, string replacement)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (old is null) throw new ArgumentNullException(nameof(old));
        if (replacement is null) throw new ArgumentNullException(nameof(replacement));
        if (old.Length == 0) return value;
        var result = new StringBuilder(value.Length);
        var copied = 0;
        while (true)
        {
            var at = FindPart(value, old, copied);
            if (at < 0) break;
            result.Append(value, copied, at - copied).Append(replacement);
            copied = at + old.Length;
        }
        return copied == 0 ? value : result.Append(value, copied, value.Length - copied).ToString();
    }

    /// <summary>Concatenates <paramref name="parts"/> in order with
    /// <paramref name="separator"/> between each two. An empty part keeps its
    /// place, so <c>["", "b"]</c> joins to <c>"|b"</c>.</summary>
    public static string Join(IEnumerable<string> parts, string separator)
    {
        if (parts is null) throw new ArgumentNullException(nameof(parts));
        if (separator is null) throw new ArgumentNullException(nameof(separator));
        return string.Join(separator, parts);
    }

    /// <summary>Whether <paramref name="value"/> and <paramref name="other"/>
    /// are equal after the invariant uppercase mapping, by definition
    /// <c>a.toUpper(Locale.Invariant) == b.toUpper(Locale.Invariant)</c>.</summary>
    public static bool EqualsIgnoringCase(string value, string other) =>
        string.Equals(
            TrulicCase.ToUpper(value, Locale.Invariant),
            TrulicCase.ToUpper(other, Locale.Invariant),
            StringComparison.Ordinal);

    private static int CodePointWidthAt(string value, int index) =>
        char.IsHighSurrogate(value[index])
        && index + 1 < value.Length
        && char.IsLowSurrogate(value[index + 1])
            ? 2
            : 1;

    private static bool SplitsPair(string value, int boundary) =>
        char.IsHighSurrogate(value[boundary - 1])
        && char.IsLowSurrogate(value[boundary]);

    /// <summary>The Trulic <c>.Length</c> of a list: its element count. This
    /// overload lets one emitted call form dispatch by receiver type.</summary>
    public static long Length<T>(TrulicList<T> list) => list.Length;

    /// <summary>The Trulic <c>.Length</c> of a map: its entry count.</summary>
    public static long Length<TKey, TValue>(TrulicMap<TKey, TValue> map)
        where TKey : notnull => map.Length;

    /// <summary>The Trulic <c>.Length</c> of a byte string: its byte
    /// count.</summary>
    public static long Length(TrulicBytes bytes) => bytes.Length;

    /// <summary>The Trulic <c>.Length</c> of an array (e.g. a <c>.split</c>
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
