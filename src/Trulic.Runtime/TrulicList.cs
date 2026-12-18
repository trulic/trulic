using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Trulic.Runtime.Internal;

namespace Trulic.Runtime;

public readonly struct TrulicList<T> : IEquatable<TrulicList<T>>, IEnumerable<T>, IFormattable, IHeldValues
{
    private readonly ImmutableList<T>? _items;

    private ImmutableList<T> Items => _items ?? ImmutableList<T>.Empty;

    private TrulicList(ImmutableList<T> items)
    {
        _items = items;
    }

    public int Length => Items.Count;

    // No-null element policy (#475): list elements are never null, rejected at
    // every write boundary with an exception naming the parameter — the same
    // contract as Option (#511) and TrulicMap (#517).
    public TrulicList<T> Add(T item)
    {
        if (item is null) throw new ArgumentNullException(nameof(item));
        return new(Items.Add(item));
    }

    /// <summary>
    /// Option-returning lookup mirroring <see cref="TrulicMap{TKey, TValue}.Get"/>:
    /// the element at <paramref name="index"/>, or None when the index is
    /// outside <c>[0, Length)</c>. Same verb, same failure mode on both
    /// collection kinds (#393); the checked-throw path is the
    /// <see cref="this[long]">indexer</see>.
    /// </summary>
    public Option<T> Get(long index) =>
        index >= 0 && index < Length
            ? Option.Some(Items[(int)index])
            : Option.None<T>();

    /// <summary>
    /// Direct indexed access — the checked-throw path. Indices are Trulic
    /// `Integer` (64-bit); a list cannot hold more than int.MaxValue elements,
    /// so any index outside <c>[0, Length)</c> — including indices beyond int
    /// range — throws <see cref="ArgumentOutOfRangeException"/> (one failure,
    /// one exception type, #475). An out-of-bounds index is a defect, never a
    /// domain outcome; use <see cref="Get"/> to handle the miss as a value.
    /// </summary>
    public T this[long index] => Items[CheckIndex(index)];

    /// <summary>
    /// Compile target of the `.set` intrinsic: replaces the element at
    /// <paramref name="index"/>, returning a new list. The index must exist —
    /// unlike <see cref="TrulicMap{TKey, TValue}.Set"/>, which inserts an
    /// absent key, a list cannot extend, so an out-of-range index throws
    /// <see cref="ArgumentOutOfRangeException"/> like the
    /// <see cref="this[long]">indexer</see> (a defect, never a domain
    /// outcome; one exception type even beyond int range, #475).
    /// </summary>
    public TrulicList<T> Set(long index, T value) => SetItem(index, value);

    public TrulicList<T> SetItem(long index, T value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        return new(Items.SetItem(CheckIndex(index), value));
    }

    private int CheckIndex(long index)
    {
        if (index < 0 || index >= Length)
            throw new ArgumentOutOfRangeException(
                nameof(index), index,
                $"Index {index} is out of bounds for a list of length {Length}.");
        return (int)index;
    }

    public TrulicList<T> UpdateItem(long index, Func<T, T> update)
    {
        // Guard the public boundary: a null delegate from a caller without
        // nullable-reference-types enabled should fail with a named argument
        // error, not an opaque NullReferenceException.
        if (update is null) throw new ArgumentNullException(nameof(update));
        var result = update(this[index]);
        // Checked before SetItem (#475): a null delegate result is a contract
        // violation of `update`, and must be named as such rather than surface
        // as SetItem's ArgumentNullException("value").
        if (result is null)
            throw new InvalidOperationException(
                "TrulicList.UpdateItem delegate returned null; update must return a non-null value.");
        return SetItem(index, result);
    }

    /// <summary>
    /// Whether the list holds <paramref name="item"/> under the element's
    /// DECLARED equality. The immutable list's own <c>Contains</c> uses
    /// <c>EqualityComparer&lt;T&gt;.Default</c>, which answers reference
    /// identity for a <c>Bytes</c> element and so missed a byte string the
    /// list held.
    /// </summary>
    public bool Contains(T item)
    {
        foreach (var candidate in Items)
        {
            if (TrulicEquality.AreEqual(candidate, item)) return true;
        }
        return false;
    }

    /// <summary>Keeps each element's first occurrence under Trulic declared equality.</summary>
    public TrulicList<T> Distinct()
    {
        if (Items.Count < 2) return this;

        var seen = new HashSet<T>(TrulicEquality.Comparer<T>());
        var result = ImmutableList.CreateBuilder<T>();
        foreach (var item in Items)
        {
            if (seen.Add(item)) result.Add(item);
        }
        return new(result.ToImmutable());
    }

    public IEnumerator<T> GetEnumerator() => Items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    void IHeldValues.ValidateInput(string parameter)
    {
        foreach (var item in Items)
            HostInput.Require(item, parameter);
    }

    void IHeldValues.RecheckHeld()
    {
        var walk = EntryVerify.For<T>();
        if (walk is null) return;
        foreach (var item in Items)
            walk(item);
    }

    public bool Equals(TrulicList<T> other)
    {
        if (Length != other.Length) return false;
        using var left = Items.GetEnumerator();
        using var right = other.Items.GetEnumerator();
        while (left.MoveNext() && right.MoveNext())
        {
            if (!TrulicEquality.AreEqual(left.Current, right.Current)) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) =>
        obj is TrulicList<T> other && Equals(other);

    public override int GetHashCode()
    {
        var hash = 17;
        foreach (var item in Items)
            hash = hash * 31 + TrulicEquality.HashOf(item);
        return hash;
    }

    public static bool operator ==(TrulicList<T> left, TrulicList<T> right) => left.Equals(right);
    public static bool operator !=(TrulicList<T> left, TrulicList<T> right) => !left.Equals(right);

    /// <summary>
    /// Invariant-culture rendering (#471): under a comma-decimal locale the
    /// default rendering of <c>[1.5, 2.5]</c> would be <c>[1,5, 2,5]</c> — the
    /// decimal comma colliding with the element separator, not even
    /// unambiguously parseable.
    /// </summary>
    public override string ToString() => ToString(null, CultureInfo.InvariantCulture);

    /// <inheritdoc cref="ToString()"/>
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        $"[{string.Join(", ", Items.Select(item => InvariantFormat.FormatValue(item, format, formatProvider)))}]";

    public static implicit operator TrulicList<T>(ImmutableList<T> list)
    {
        if (list is null) throw new ArgumentNullException(nameof(list));
        // The conversion is a write boundary too (#475): generated code
        // funnels LINQ results through it. A null element is only
        // representable when default(T) is null, so the scan is skipped
        // entirely for non-nullable value types — this conversion sits on the
        // codegen hot path for every map/filter/sort.
        if (default(T) is null)
        {
            var i = 0;
            foreach (var item in list)
            {
                if (item is null)
                    throw new ArgumentException(
                        $"Item at index {i} is null; TrulicList items must be non-null.",
                        nameof(list));
                i++;
            }
        }
        return new(list);
    }

    internal static TrulicList<T> CreateEmpty() => new(ImmutableList<T>.Empty);

    internal static TrulicList<T> CreateFrom(T[] items)
    {
        if (items is null) throw new ArgumentNullException(nameof(items));
        for (var i = 0; i < items.Length; i++)
        {
            // No-null element policy (#475): ArgumentException naming the real
            // parameter plus the offending index, matching TrulicMap.CreateFrom.
            if (items[i] is null)
                throw new ArgumentException(
                    $"Item at index {i} is null; TrulicList items must be non-null.",
                    nameof(items));
        }
        return new(ImmutableList.Create(items));
    }
}

public static class TrulicList
{
    public static TrulicList<T> Empty<T>() => TrulicList<T>.CreateEmpty();
    public static TrulicList<T> Of<T>(params T[] items) => TrulicList<T>.CreateFrom(items);

    /// <summary>
    /// Materializes a sequence as a list. Compile target of the list-producing
    /// intrinsics (`map`, `filter`, `sort`), whose LINQ lowering yields a
    /// sequence: the result must be the ONE list type the emitted surface uses.
    /// C# generic inference does not consider the implicit conversion from
    /// <see cref="ImmutableList{T}"/>, so an intrinsic helper applied to any
    /// other list type silently loses its <see cref="TrulicList{T}"/> overload
    /// (#728).
    /// <para>
    /// Materializing through that conversion keeps one no-null-element policy,
    /// including its skip for non-nullable value types — this sits on the
    /// codegen hot path for every map/filter/sort.
    /// </para>
    /// </summary>
    public static TrulicList<T> From<T>(IEnumerable<T> items)
    {
        if (items is null) throw new ArgumentNullException(nameof(items));
        return items.ToImmutableList();
    }

    /// <summary>Concatenates one nested list level in outer-then-inner order.</summary>
    public static TrulicList<T> Flatten<T>(TrulicList<TrulicList<T>> lists)
    {
        ImmutableList<T>.Builder? result = null;
        foreach (var list in lists)
        {
            if (list.Length == 0) continue;
            result ??= ImmutableList.CreateBuilder<T>();
            foreach (var item in list)
                result.Add(item);
        }
        return result is null ? Empty<T>() : result.ToImmutable();
    }

    /// <summary>
    /// Builds a list containing <paramref name="item"/> repeated
    /// <paramref name="count"/> times; a non-positive count yields the empty
    /// list. Backs the `List.Repeat(item, count)` intrinsic — the bounded,
    /// total companion to the `[...]` literal for count-driven construction.
    /// </summary>
    public static TrulicList<T> Repeat<T>(T item, long count)
    {
        // No-null element policy (#475): rejected before the count check so
        // the contract is one rule, not a count-dependent one.
        if (item is null) throw new ArgumentNullException(nameof(item));
        if (count <= 0)
            return TrulicList<T>.CreateEmpty();
        var items = new T[checked((int)count)];
        for (var i = 0; i < items.Length; i++)
            items[i] = item;
        return TrulicList<T>.CreateFrom(items);
    }
}
