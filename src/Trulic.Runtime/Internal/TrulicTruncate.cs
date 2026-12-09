using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// Compile targets for the bounded-truncation intrinsics `take` and `drop`
/// (#729).
/// <para>
/// LINQ's own <c>Take</c> and <c>Skip</c> count in <see cref="int"/>, and a
/// Trulic `Integer` emits as <see cref="long"/>. Calling them directly would
/// need a narrowing cast at every call site, which either throws on a count
/// past <see cref="int.MaxValue"/> or silently wraps — a defect on a member
/// the language documents as total.
/// </para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicTruncate
{
    /// <summary>
    /// The first <paramref name="count"/> elements. Total: a count at or below
    /// zero yields the empty sequence, and one at or past the length yields the
    /// whole sequence.
    /// </summary>
    public static IEnumerable<TSource> TrulicTake<TSource>(
        this IEnumerable<TSource> source, long count)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (count <= 0) return [];
        return count >= int.MaxValue ? source : source.Take((int)count);
    }

    /// <summary>
    /// Every element after the first <paramref name="count"/>. Total: a count
    /// at or below zero yields the whole sequence, and one at or past the
    /// length yields the empty sequence.
    /// </summary>
    public static IEnumerable<TSource> TrulicDrop<TSource>(
        this IEnumerable<TSource> source, long count)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (count <= 0) return source;
        return count >= int.MaxValue ? [] : source.Skip((int)count);
    }
}
