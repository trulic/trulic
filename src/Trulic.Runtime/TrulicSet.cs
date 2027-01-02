using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Trulic.Runtime.Internal;

namespace Trulic.Runtime;

public readonly struct TrulicSet<T> : IEquatable<TrulicSet<T>>, IReadOnlyCollection<T>, IFormattable, IHeldValues
    where T : notnull
{
    private static readonly ImmutableSortedSet<T> EmptyItems =
        ImmutableSortedSet<T>.Empty.WithComparer(TrulicOrdering.ComparerOf<T>());
    private readonly ImmutableSortedSet<T>? _items;
    private ImmutableSortedSet<T> Items => _items ?? EmptyItems;
    private TrulicSet(ImmutableSortedSet<T> items) => _items = items;

    public int Length => Items.Count;
    int IReadOnlyCollection<T>.Count => Length;
    public TrulicList<T> Values
    {
        get
        {
            var items = Items;
            if (items.Count == 0) return TrulicList<T>.CreateEmpty();
            var array = new T[items.Count];
            var index = 0;
            foreach (var item in items) array[index++] = item;
            return TrulicList<T>.CreateOwned(array);
        }
    }
    public bool Contains(T item) => Items.Contains(Required(item));
    public TrulicSet<T> Add(T item) => new(Items.Add(Required(item)));
    public TrulicSet<T> Remove(T item) => new(Items.Remove(Required(item)));
    public TrulicSet<T> Union(TrulicSet<T> other) => new(Items.Union(other.Items));
    public TrulicSet<T> Intersect(TrulicSet<T> other) => new(Items.Intersect(other.Items));
    public TrulicSet<T> Except(TrulicSet<T> other) => new(Items.Except(other.Items));
    public bool IsSubsetOf(TrulicSet<T> other)
    {
        var left = Items;
        var right = other.Items;
        if (ReferenceEquals(left, right) || left.Count == 0) return true;
        if (left.Count > right.Count) return false;
        return left.IsSubsetOf(right);
    }
    public IEnumerator<T> GetEnumerator() => Items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(TrulicSet<T> other)
    {
        var left = Items;
        var right = other.Items;
        if (ReferenceEquals(left, right)) return true;
        if (left.Count != right.Count) return false;
        return left.SetEquals(right);
    }
    public override bool Equals(object? obj) => obj is TrulicSet<T> other && Equals(other);
    public override int GetHashCode()
    {
        var hash = 17;
        foreach (var item in Items)
            hash = hash * 31 + TrulicEquality.HashOf(item);
        return hash;
    }

    public static bool operator ==(TrulicSet<T> left, TrulicSet<T> right) => left.Equals(right);
    public static bool operator !=(TrulicSet<T> left, TrulicSet<T> right) => !left.Equals(right);

    public override string ToString() => ToString(null, CultureInfo.InvariantCulture);
    public string ToString(string? format, IFormatProvider? formatProvider)
    {
        var items = Items;
        if (items.Count == 0) return "{}";
        var sb = new StringBuilder();
        sb.Append('{');
        var first = true;
        foreach (var item in items)
        {
            if (!first) sb.Append(", ");
            first = false;
            sb.Append(InvariantFormat.Field(item, format, formatProvider));
        }
        sb.Append('}');
        return sb.ToString();
    }

    void IHeldValues.ValidateInput(string parameter)
    {
        foreach (var item in Items) HostInput.Require(item, parameter);
    }

    void IHeldValues.RecheckHeld()
    {
        if (EntryVerify.For<T>() is not { } walk) return;
        foreach (var item in Items) walk(item);
    }

    private static T Required(T item) => item ?? throw new ArgumentNullException(nameof(item));

    internal static TrulicSet<T> Create(IEnumerable<T> items)
    {
        if (items is null) throw new ArgumentNullException(nameof(items));
        var builder = EmptyItems.ToBuilder();
        foreach (var item in items)
        {
            if (item is null) throw new ArgumentException("A set cannot contain null.", nameof(items));
            builder.Add(item);
        }
        return new(builder.ToImmutable());
    }
}

public static class TrulicSet
{
    public static TrulicSet<T> Empty<T>() where T : notnull => default;
    public static TrulicSet<T> Of<T>(params T[] items) where T : notnull => TrulicSet<T>.Create(items);
    public static TrulicSet<T> From<T>(IEnumerable<T> items) where T : notnull => TrulicSet<T>.Create(items);
}
