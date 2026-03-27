using System.Collections;
using System.Collections.Immutable;

namespace Trulic.Runtime;

public readonly struct TrulicList<T> : IEquatable<TrulicList<T>>, IEnumerable<T>
{
    private readonly ImmutableList<T>? _items;

    private ImmutableList<T> Items => _items ?? ImmutableList<T>.Empty;

    private TrulicList(ImmutableList<T> items)
    {
        _items = items;
    }

    public int Length => Items.Count;

    public TrulicList<T> Add(T item) => new(Items.Add(item));

    public T Get(int index) => Items[index];

    public TrulicList<T> SetItem(int index, T value) => new(Items.SetItem(index, value));

    public TrulicList<T> UpdateItem(int index, Func<T, T> update) => SetItem(index, update(Get(index)));

    public bool Contains(T item) => Items.Contains(item);

    public IEnumerator<T> GetEnumerator() => Items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(TrulicList<T> other)
    {
        if (Length != other.Length) return false;
        for (var i = 0; i < Length; i++)
        {
            if (!Equals(Items[i], other.Items[i])) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) =>
        obj is TrulicList<T> other && Equals(other);

    public override int GetHashCode()
    {
        var comparer = EqualityComparer<T>.Default;
        var hash = 17;
        foreach (var item in Items)
            hash = hash * 31 + (item != null ? comparer.GetHashCode(item) : 0);
        return hash;
    }

    public static bool operator ==(TrulicList<T> left, TrulicList<T> right) => left.Equals(right);
    public static bool operator !=(TrulicList<T> left, TrulicList<T> right) => !left.Equals(right);

    public override string ToString() => $"[{string.Join(", ", Items)}]";

    public static implicit operator TrulicList<T>(ImmutableList<T> list) => new(list);

    internal static TrulicList<T> CreateEmpty() => new(ImmutableList<T>.Empty);
    internal static TrulicList<T> CreateFrom(T[] items) => new(ImmutableList.Create(items));
}

public static class TrulicList
{
    public static TrulicList<T> Empty<T>() => TrulicList<T>.CreateEmpty();
    public static TrulicList<T> Of<T>(params T[] items) => TrulicList<T>.CreateFrom(items);
}
