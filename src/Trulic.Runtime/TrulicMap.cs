using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using Trulic.Runtime.Internal;

namespace Trulic.Runtime;

public readonly struct TrulicMap<TKey, TValue> : IEquatable<TrulicMap<TKey, TValue>>, IEnumerable<KeyValuePair<TKey, TValue>>, IFormattable, IHeldValues
    where TKey : notnull
{
    // #431: an ImmutableDictionary (hash-bucket order, per-process-randomized for
    // String keys) makes iteration and ToString nondeterministic across
    // processes/platforms, colliding with Trulic's determinism guarantee. A sorted
    // store gives a stable key order independent of insertion or hash, and
    // TrulicOrdering gives that order without a culture. Non-comparable key
    // types are unsupported by design — deterministic iteration requires an
    // ordering.
    private static readonly IComparer<TKey> KeyComparer = TrulicOrdering.ComparerOf<TKey>();

    private static readonly ImmutableSortedDictionary<TKey, TValue> EmptyItems =
        ImmutableSortedDictionary<TKey, TValue>.Empty.WithComparers(KeyComparer);

    private readonly ImmutableSortedDictionary<TKey, TValue>? _items;

    private ImmutableSortedDictionary<TKey, TValue> Items => _items ?? EmptyItems;

    private TrulicMap(ImmutableSortedDictionary<TKey, TValue> items)
    {
        _items = items;
    }

    public int Length => Items.Count;

    public TrulicList<KeyValuePair<TKey, TValue>> Entries => TrulicList.From(this);

    public Option<TValue> Get(TKey key) =>
        Items.TryGetValue(key, out var value) ? Option.Some(value) : Option.None<TValue>();

    public bool ContainsKey(TKey key) => Items.ContainsKey(key);

    public TrulicMap<TKey, TValue> Set(TKey key, TValue value)
    {
        // No-null value policy (#511): Get routes every hit through Option.Some,
        // which rejects null — a stored null would make the entry permanently
        // unreadable (ContainsKey true, Get throws). Reject at the write boundary
        // so a successful Set is always readable, matching Option's policy.
        if (value is null) throw new ArgumentNullException(nameof(value));
        return new(Items.SetItem(key, value));
    }

    public TrulicMap<TKey, TValue> Remove(TKey key) => new(Items.Remove(key));

    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => Items.GetEnumerator();

    void IHeldValues.ValidateInput(string parameter)
    {
        foreach (var entry in Items)
        {
            HostInput.Require(entry.Key, parameter);
            HostInput.Require(entry.Value, parameter);
        }
    }

    void IHeldValues.RecheckHeld()
    {
        var keyWalk = EntryVerify.For<TKey>();
        var valueWalk = EntryVerify.For<TValue>();
        if (keyWalk is null && valueWalk is null) return;
        foreach (var entry in Items)
        {
            keyWalk?.Invoke(entry.Key);
            valueWalk?.Invoke(entry.Value);
        }
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(TrulicMap<TKey, TValue> other)
    {
        if (Length != other.Length) return false;
        foreach (var kvp in Items)
        {
            if (!other.Items.TryGetValue(kvp.Key, out var otherValue)) return false;
            if (!TrulicEquality.AreEqual(kvp.Value, otherValue)) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) =>
        obj is TrulicMap<TKey, TValue> other && Equals(other);

    public override int GetHashCode()
    {
        var hash = 0;
        foreach (var kvp in Items)
        {
            // XOR is commutative, so iteration order doesn't matter
            hash ^= TrulicEquality.HashOf(kvp.Key) * 397
                   ^ TrulicEquality.HashOf(kvp.Value);
        }
        return hash;
    }

    public static bool operator ==(TrulicMap<TKey, TValue> left, TrulicMap<TKey, TValue> right) => left.Equals(right);
    public static bool operator !=(TrulicMap<TKey, TValue> left, TrulicMap<TKey, TValue> right) => !left.Equals(right);

    /// <summary>
    /// Deterministic rendering: entries appear in the stable sorted key order
    /// (#431) and keys/values format with invariant culture (#471), so the same
    /// map renders identically across processes, platforms, and locales.
    /// </summary>
    public override string ToString() => ToString(null, CultureInfo.InvariantCulture);

    /// <inheritdoc cref="ToString()"/>
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        $"{{{string.Join(", ", Items.Select(kvp => $"{InvariantFormat.Field(kvp.Key, format, formatProvider)}: {InvariantFormat.Field(kvp.Value, format, formatProvider)}"))}}}";

    internal static TrulicMap<TKey, TValue> CreateEmpty() => new(EmptyItems);
    internal static TrulicMap<TKey, TValue> CreateFrom((TKey, TValue)[] entries)
    {
        if (entries is null) throw new ArgumentNullException(nameof(entries));
        var builder = ImmutableSortedDictionary.CreateBuilder<TKey, TValue>(KeyComparer);
        for (var i = 0; i < entries.Length; i++)
        {
            var (key, value) = entries[i];
            // Guarded here rather than leaking the sorted dictionary's
            // ArgumentNullException("key"), so a null key reports in the same
            // per-index style as null values and duplicate keys.
            if (key is null)
                throw new ArgumentException(
                    $"Entry at index {i} has a null key; TrulicMap keys must be non-null.",
                    nameof(entries));
            // No-null value policy (#511): same rationale as Set — a null value
            // would be permanently unreadable through Get. ArgumentException
            // naming the real parameter plus the offending index, matching the
            // ParseResult/ValidationResult null-entry pattern.
            if (value is null)
                throw new ArgumentException(
                    $"Entry at index {i} has a null value; TrulicMap values must be non-null.",
                    nameof(entries));
            // Duplicate keys are rejected (#475): silent last-wins in a
            // literal-style constructor hides a data bug. Set is the explicit
            // overwrite operation and stays last-wins.
            if (builder.ContainsKey(key))
                throw new ArgumentException(
                    $"Entry at index {i} has duplicate key \"{key}\"; TrulicMap.Of requires distinct keys — use Set to overwrite.",
                    nameof(entries));
            builder[key] = value;
        }
        return new(builder.ToImmutable());
    }
}

public static class TrulicMap
{
    internal static (object? Key, object? Value)? EntryOf(object value)
    {
        var type = value.GetType();
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(KeyValuePair<,>))
            return null;
        return (type.GetProperty("Key")!.GetValue(value), type.GetProperty("Value")!.GetValue(value));
    }

    public static TrulicMap<TKey, TValue> Empty<TKey, TValue>() where TKey : notnull =>
        TrulicMap<TKey, TValue>.CreateEmpty();

    public static TrulicMap<TKey, TValue> Of<TKey, TValue>(params (TKey, TValue)[] entries) where TKey : notnull =>
        TrulicMap<TKey, TValue>.CreateFrom(entries);
}
