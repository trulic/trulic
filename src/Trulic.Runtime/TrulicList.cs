using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Trulic.Runtime.Internal;

namespace Trulic.Runtime;

public readonly struct TrulicList<T> : IEquatable<TrulicList<T>>, IEnumerable<T>, IFormattable, IHeldValues
{
    private static readonly T[] EmptyArray = Array.Empty<T>();
    private readonly T[]? _items;

    private T[] Items => _items ?? EmptyArray;

    internal T[] RawItems => _items ?? EmptyArray;

    private TrulicList(T[] items)
    {
        _items = items;
    }

    public int Length => Items.Length;

    public Option<long> IndexOf(T item)
    {
        if (item is null) throw new ArgumentNullException(nameof(item));
        var index = Array.IndexOf(Items, item);
        return index < 0 ? Option.None<long>() : Option.Some((long)index);
    }

    public TrulicList<T> Concat(TrulicList<T> other)
    {
        if (Length == 0) return other;
        if (other.Length == 0) return this;
        var items = new T[checked(Length + other.Length)];
        Items.CopyTo(items, 0);
        other.Items.CopyTo(items, Length);
        return new(items);
    }

    public Option<TrulicList<TResult>> Zip<TOther, TResult>(
        TrulicList<TOther> other, Func<T, TOther, TResult> selector)
    {
        if (selector is null) throw new ArgumentNullException(nameof(selector));
        if (Length != other.Length) return Option.None<TrulicList<TResult>>();
        var items = new TResult[Length];
        for (var i = 0; i < items.Length; i++)
        {
            var item = selector(Items[i], other.Items[i]);
            if (item is null) throw new InvalidOperationException("Zip selector returned null.");
            items[i] = item;
        }
        return Option.Some(TrulicList<TResult>.CreateOwned(items));
    }

    public TrulicMap<TKey, TrulicList<T>> GroupBy<TKey>(Func<T, TKey> selector) where TKey : notnull
    {
        if (selector is null) throw new ArgumentNullException(nameof(selector));
        var groups = new SortedDictionary<TKey, List<T>>(TrulicOrdering.ComparerOf<TKey>());
        foreach (var item in Items)
        {
            var key = selector(item);
            if (!groups.TryGetValue(key, out var group))
                groups.Add(key, group = new List<T>());
            group.Add(item);
        }
        var result = TrulicMap.Empty<TKey, TrulicList<T>>();
        foreach (var group in groups)
            result = result.Set(group.Key, CreateOwned(group.Value.ToArray()));
        return result;
    }

    // No-null element policy (#475): list elements are never null, rejected at
    // every write boundary with an exception naming the parameter — the same
    // contract as Option (#511) and TrulicMap (#517).
    public TrulicList<T> Add(T item)
    {
        if (item is null) throw new ArgumentNullException(nameof(item));
        var src = Items;
        var copy = new T[src.Length + 1];
        if (src.Length > 0)
            Array.Copy(src, copy, src.Length);
        copy[src.Length] = item;
        return new(copy);
    }

    /// <summary>
    /// Option-returning lookup mirroring <see cref="TrulicMap{TKey, TValue}.Get"/>:
    /// the element at <paramref name="index"/>, or None when the index is
    /// outside <c>[0, Length)</c>. Same verb, same failure mode on both
    /// collection kinds (#393); the checked-throw path is the
    /// <see cref="this[long]">indexer</see>.
    /// </summary>
    public Option<T> Get(long index)
    {
        var items = Items;
        return index >= 0 && index < items.Length
            ? Option.Some(items[(int)index])
            : Option.None<T>();
    }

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
        var idx = CheckIndex(index);
        var src = Items;
        var copy = new T[src.Length];
        Array.Copy(src, copy, src.Length);
        copy[idx] = value;
        return new(copy);
    }

    private int CheckIndex(long index)
    {
        var length = Items.Length;
        if (index < 0 || index >= length)
            throw new ArgumentOutOfRangeException(
                nameof(index),
                FormattableString.Invariant($"Index {index} is out of bounds for a list of length {length}."));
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
    /// declared equality. See <see cref="TrulicEquality"/>.
    /// </summary>
    public bool Contains(T item)
    {
        var items = Items;
        for (var i = 0; i < items.Length; i++)
        {
            if (TrulicEquality.AreEqual(items[i], item)) return true;
        }
        return false;
    }

    /// <summary>Keeps each element's first occurrence under Trulic declared equality.</summary>
    public TrulicList<T> Distinct()
    {
        var items = Items;
        if (items.Length < 2) return this;

        var seen = new HashSet<T>(TrulicEquality.Comparer<T>());
        var dupAt = -1;
        for (var i = 0; i < items.Length; i++)
        {
            if (!seen.Add(items[i]))
            {
                dupAt = i;
                break;
            }
        }
        if (dupAt < 0) return this;

        var result = new List<T>(dupAt);
        for (var i = 0; i < dupAt; i++)
            result.Add(items[i]);
        for (var i = dupAt + 1; i < items.Length; i++)
        {
            var item = items[i];
            if (seen.Add(item)) result.Add(item);
        }
        return new(result.ToArray());
    }

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)Items).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    void IHeldValues.ValidateInput(string parameter)
    {
        var items = Items;
        for (var i = 0; i < items.Length; i++)
            HostInput.Require(items[i], parameter);
    }

    void IHeldValues.RecheckHeld()
    {
        var walk = EntryVerify.For<T>();
        if (walk is null) return;
        var items = Items;
        for (var i = 0; i < items.Length; i++)
            walk(items[i]);
    }

    public bool Equals(TrulicList<T> other)
    {
        var left = Items;
        var right = other.Items;
        if (left.Length != right.Length) return false;
        if (ReferenceEquals(left, right)) return true;
        for (var i = 0; i < left.Length; i++)
        {
            if (!TrulicEquality.AreEqual(left[i], right[i])) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) =>
        obj is TrulicList<T> other && Equals(other);

    public override int GetHashCode()
    {
        var items = Items;
        var hash = 17;
        for (var i = 0; i < items.Length; i++)
            hash = hash * 31 + TrulicEquality.HashOf(items[i]);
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
    public string ToString(string? format, IFormatProvider? formatProvider)
    {
        var items = Items;
        if (items.Length == 0) return "[]";
        var formatted = new string[items.Length];
        for (var i = 0; i < items.Length; i++)
            formatted[i] = InvariantFormat.Field(items[i], format, formatProvider);
        return $"[{string.Join(", ", formatted)}]";
    }

    public static implicit operator TrulicList<T>(ImmutableList<T> list)
    {
        if (list is null) throw new ArgumentNullException(nameof(list));
        if (list.Count == 0) return CreateEmpty();
        var array = new T[list.Count];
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
                array[i++] = item;
            }
        }
        else
        {
            list.CopyTo(array);
        }
        return new(array);
    }

    internal static TrulicList<T> CreateEmpty() => new(EmptyArray);

    internal static TrulicList<T> CreateOwned(T[] items) =>
        items.Length == 0 ? CreateEmpty() : new(items);

    internal static TrulicList<T> CreateFrom(T[] items)
    {
        if (items is null) throw new ArgumentNullException(nameof(items));
        if (items.Length == 0) return CreateEmpty();
        if (default(T) is null)
        {
            for (var i = 0; i < items.Length; i++)
            {
                // No-null element policy (#475): ArgumentException naming the real
                // parameter plus the offending index, matching TrulicMap.CreateFrom.
                if (items[i] is null)
                    throw new ArgumentException(
                        $"Item at index {i} is null; TrulicList items must be non-null.",
                        nameof(items));
            }
        }
        var copy = new T[items.Length];
        Array.Copy(items, copy, items.Length);
        return new(copy);
    }
}

public static class TrulicList
{
    public static Option<TrulicList<long>> Range(long start, long count)
    {
        if (count <= 0) return Option.Some(Empty<long>());
        if (count > 1_000_000 || start > long.MaxValue - (count - 1))
            return Option.None<TrulicList<long>>();
        var items = new long[(int)count];
        for (var i = 0; i < items.Length; i++)
            items[i] = start + i;
        return Option.Some(TrulicList<long>.CreateOwned(items));
    }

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
        if (items is TrulicList<T> existing) return existing;
        T[] array;
        if (items is ICollection<T> collection)
        {
            if (collection.Count == 0) return Empty<T>();
            array = new T[collection.Count];
            collection.CopyTo(array, 0);
        }
        else
        {
            array = items.ToArray();
            if (array.Length == 0) return Empty<T>();
        }
        if (default(T) is null)
        {
            for (var i = 0; i < array.Length; i++)
            {
                if (array[i] is null)
                    throw new ArgumentException(
                        $"Item at index {i} is null; TrulicList items must be non-null.",
                        nameof(items));
            }
        }
        return TrulicList<T>.CreateOwned(array);
    }

    /// <summary>Concatenates one nested list level in outer-then-inner order.</summary>
    public static TrulicList<T> Flatten<T>(TrulicList<TrulicList<T>> lists)
    {
        var outer = lists.RawItems;
        var total = 0;
        var nonEmptyIndex = -1;
        var nonEmptyCount = 0;
        for (var i = 0; i < outer.Length; i++)
        {
            var len = outer[i].Length;
            if (len > 0)
            {
                total = checked(total + len);
                nonEmptyIndex = i;
                nonEmptyCount++;
            }
        }
        if (total == 0) return Empty<T>();
        if (nonEmptyCount == 1) return outer[nonEmptyIndex];

        var result = new T[total];
        var offset = 0;
        for (var i = 0; i < outer.Length; i++)
        {
            var inner = outer[i].RawItems;
            if (inner.Length > 0)
            {
                Array.Copy(inner, 0, result, offset, inner.Length);
                offset += inner.Length;
            }
        }
        return TrulicList<T>.CreateOwned(result);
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
        return TrulicList<T>.CreateOwned(items);
    }
}
