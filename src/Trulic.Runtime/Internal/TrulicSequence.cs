using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// Compile targets for the sequence members whose result is their receiver:
/// <c>take</c>, <c>drop</c> and <c>Reverse</c> (#1084). One emitted call form
/// dispatches by the receiver's C# type, as <see cref="TrulicString.Length(string)"/>
/// does. A <c>string</c> gives a <c>string</c>, counted in Unicode code
/// points as <c>.Length</c> counts it, so a surrogate pair stays whole. Every
/// other sequence gives a <c>TrulicList</c>.
/// <para>
/// <c>take</c> and <c>drop</c> are total: a count at or below zero keeps none
/// or all, and a count at or past the length keeps all or none.
/// </para>
/// <para>
/// <c>Elements</c> is the sequence a member hands its callback (#1103). A
/// <c>string</c> walks as one-code-point strings, so a surrogate pair is one
/// element, as it is one unit of <c>.Length</c>. Every other sequence walks as
/// itself: a map as its entries.
/// </para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicSequence
{
    /// <summary>The code points of <paramref name="value"/>, each a
    /// string.</summary>
    public static IEnumerable<string> Elements(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        return Walk(value);

        static IEnumerable<string> Walk(string text)
        {
            var index = 0;
            while (index < text.Length)
            {
                var width = char.IsHighSurrogate(text[index])
                            && index + 1 < text.Length
                            && char.IsLowSurrogate(text[index + 1])
                    ? 2
                    : 1;
                yield return text.Substring(index, width);
                index += width;
            }
        }
    }

    /// <summary>The elements of <paramref name="source"/>, unchanged.</summary>
    public static IEnumerable<T> Elements<T>(IEnumerable<T> source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        return source;
    }

    /// <summary>The first <paramref name="count"/> code points.</summary>
    public static string Take(string value, long count)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        return value.Substring(0, Boundary(value, count));
    }

    /// <summary>Every code point after the first <paramref name="count"/>.</summary>
    public static string Drop(string value, long count)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        return value.Substring(Boundary(value, count));
    }

    /// <summary>The code points in reverse order.</summary>
    public static string Reverse(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        var reversed = new StringBuilder(value.Length);
        var end = value.Length;
        while (end > 0)
        {
            var start = end - 1;
            if (start > 0 && char.IsLowSurrogate(value[start]) && char.IsHighSurrogate(value[start - 1]))
                start--;
            reversed.Append(value, start, end - start);
            end = start;
        }
        return reversed.ToString();
    }

    /// <summary>The first <paramref name="count"/> elements.</summary>
    public static TrulicList<T> Take<T>(IEnumerable<T> source, long count) =>
        TrulicList.From(source.TrulicTake(count));

    /// <summary>Every element after the first <paramref name="count"/>.</summary>
    public static TrulicList<T> Drop<T>(IEnumerable<T> source, long count) =>
        TrulicList.From(source.TrulicDrop(count));

    /// <summary>The elements in reverse order.</summary>
    public static TrulicList<T> Reverse<T>(IEnumerable<T> source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        return TrulicList.From(Enumerable.Reverse(source));
    }

    /// <summary>The UTF-16 index after the first <paramref name="count"/>
    /// code points, clamped to the string.</summary>
    private static int Boundary(string value, long count)
    {
        var index = 0;
        for (var taken = 0L; taken < count && index < value.Length; taken++)
        {
            index += char.IsHighSurrogate(value[index])
                     && index + 1 < value.Length
                     && char.IsLowSurrogate(value[index + 1])
                ? 2
                : 1;
        }
        return index;
    }
}
