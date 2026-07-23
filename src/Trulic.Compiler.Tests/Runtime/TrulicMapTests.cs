using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

public class TrulicMapTests
{
    [Fact]
    public void Empty_HasZeroLength() =>
        Assert.Equal(0, TrulicMap.Empty<string, int>().Length);

    [Fact]
    public void Of_CreatesMapWithEntries()
    {
        var map = TrulicMap.Of(("a", 1), ("b", 2));
        Assert.Equal(2, map.Length);
    }

    [Fact]
    public void Get_ExistingKey_ReturnsSome()
    {
        var map = TrulicMap.Of(("key", 42));
        var result = map.Get("key");
        Assert.True(result.IsSome);
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public void Get_MissingKey_ReturnsNone()
    {
        var map = TrulicMap.Of(("key", 42));
        Assert.True(map.Get("missing").IsNone);
    }

    [Fact]
    public void ContainsKey_ExistingKey_True() =>
        Assert.True(TrulicMap.Of(("a", 1)).ContainsKey("a"));

    [Fact]
    public void ContainsKey_MissingKey_False() =>
        Assert.False(TrulicMap.Of(("a", 1)).ContainsKey("b"));

    [Fact]
    public void Set_AddsNewEntry()
    {
        var map = TrulicMap.Empty<string, int>().Set("x", 10);
        Assert.Equal(1, map.Length);
        Assert.Equal(10, map.Get("x").Value);
    }

    [Fact]
    public void Set_OverwritesExisting()
    {
        // Regression pin for #475: Set stays last-wins by design — it is the
        // explicit overwrite operation. Of's duplicate-key rejection must not
        // leak into it.
        var map = TrulicMap.Of(("x", 1)).Set("x", 99);
        Assert.Equal(1, map.Length);
        Assert.Equal(99, map.Get("x").Value);
    }

    // --- Duplicate keys rejected in Of (#475) ---

    [Fact]
    public void Of_DuplicateKey_Throws_NamingKeyAndIndex()
    {
        // Silent last-wins in a literal-style constructor hides a data bug;
        // the colliding entry is named by key and index.
        var ex = Assert.Throws<ArgumentException>(
            () => TrulicMap.Of(("US", 1), ("SE", 2), ("US", 3)));
        Assert.Equal("entries", ex.ParamName);
        Assert.Contains("index 2", ex.Message, StringComparison.Ordinal);
        Assert.Contains("\"US\"", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Set", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Of_DistinctKeys_StillConstructs()
    {
        var map = TrulicMap.Of(("a", 1), ("b", 2), ("c", 3));
        Assert.Equal(3, map.Length);
        Assert.Equal(1, map.Get("a").Value);
        Assert.Equal(2, map.Get("b").Value);
        Assert.Equal(3, map.Get("c").Value);
    }

    [Fact]
    public void Remove_ExistingKey_RemovesIt()
    {
        var map = TrulicMap.Of(("a", 1), ("b", 2)).Remove("a");
        Assert.Equal(1, map.Length);
        Assert.False(map.ContainsKey("a"));
        Assert.True(map.ContainsKey("b"));
    }

    [Fact]
    public void Remove_MissingKey_NoChange()
    {
        var map = TrulicMap.Of(("a", 1));
        var result = map.Remove("z");
        Assert.Equal(1, result.Length);
    }

    [Fact]
    public void Set_IsImmutable()
    {
        var original = TrulicMap.Of(("a", 1));
        var modified = original.Set("b", 2);
        Assert.Equal(1, original.Length);
        Assert.Equal(2, modified.Length);
    }

    // --- Equality ---

    [Fact]
    public void Equal_SameEntries_True() =>
        Assert.Equal(TrulicMap.Of(("a", 1), ("b", 2)), TrulicMap.Of(("a", 1), ("b", 2)));

    [Fact]
    public void Equal_DifferentValues_False() =>
        Assert.NotEqual(TrulicMap.Of(("a", 1)), TrulicMap.Of(("a", 2)));

    [Fact]
    public void Equal_DifferentKeys_False() =>
        Assert.NotEqual(TrulicMap.Of(("a", 1)), TrulicMap.Of(("b", 1)));

    [Fact]
    public void Equal_DifferentSizes_False() =>
        Assert.NotEqual(TrulicMap.Of(("a", 1)), TrulicMap.Of(("a", 1), ("b", 2)));

    [Fact]
    public void Empty_Equals_Empty() =>
        Assert.Equal(TrulicMap.Empty<string, int>(), TrulicMap.Empty<string, int>());

    [Fact]
    public void EqualityOperator_Works()
    {
        Assert.True(TrulicMap.Of(("a", 1)) == TrulicMap.Of(("a", 1)));
        Assert.True(TrulicMap.Of(("a", 1)) != TrulicMap.Of(("a", 2)));
    }

    // --- Enumeration ---

    [Fact]
    public void Enumerable_IteratesAllEntries()
    {
        var map = TrulicMap.Of(("x", 10), ("y", 20));
        var keys = map.Select(kvp => kvp.Key).OrderBy(k => k).ToList();
        Assert.Equal(["x", "y"], keys);
    }

    // --- GetHashCode ---

    [Fact]
    public void SameEntries_SameHashCode() =>
        Assert.Equal(
            TrulicMap.Of(("a", 1), ("b", 2)).GetHashCode(),
            TrulicMap.Of(("a", 1), ("b", 2)).GetHashCode());

    // --- Integer keys ---

    [Fact]
    public void IntegerKeys_WorkCorrectly()
    {
        var map = TrulicMap.Of((1, "one"), (2, "two"));
        Assert.Equal("one", map.Get(1).Value);
        Assert.Equal("two", map.Get(2).Value);
    }

    // --- Defensive edge cases ---

    [Fact]
    public void Equals_NonMapObject_ReturnsFalse() =>
        Assert.False(TrulicMap.Of(("a", 1)).Equals("not a map"));

    [Fact]
    public void Equals_Null_ReturnsFalse() =>
        Assert.False(TrulicMap.Of(("a", 1)).Equals(null));

    [Fact]
    public void DefaultStruct_HasZeroLength() =>
        Assert.Equal(0, default(TrulicMap<string, int>).Length);

    [Fact]
    public void ToString_ShowsEntries()
    {
        var map = TrulicMap.Of(("x", 1));
        var str = map.ToString();
        Assert.Contains("x: 1", str);
    }

    [Fact]
    public void NonGenericEnumerator_Works()
    {
        var map = TrulicMap.Of(("a", 1), ("b", 2));
        var enumerable = (System.Collections.IEnumerable)map;
        var count = 0;
        foreach (var _ in enumerable) count++;
        Assert.Equal(2, count);
    }

    [Fact]
    public void Equals_BoxedMap_SameEntries_True()
    {
        var a = TrulicMap.Of(("x", 1));
        var b = TrulicMap.Of(("x", 1));
        Assert.True(a.Equals((object)b));
    }

    // --- No-null value policy (#511) ---

    [Fact]
    public void Set_NullValue_Throws()
    {
        // #511: a stored null read back through Get -> Option.Some crashes with
        // ArgumentNullException, and the entry becomes permanently unreadable
        // (ContainsKey true, Get throws). Reject null at the write boundary
        // instead, matching Option's no-null policy.
        var ex = Assert.Throws<ArgumentNullException>(
            () => TrulicMap.Empty<string, string>().Set("k", null!));
        Assert.Equal("value", ex.ParamName);
    }

    [Fact]
    public void Of_NullValue_Throws_NamingEntriesAndIndex()
    {
        var ex = Assert.Throws<ArgumentException>(
            () => TrulicMap.Of(("a", "x"), ("b", (string?)null!)));
        Assert.Equal("entries", ex.ParamName);
        Assert.Contains("index 1", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Of_NullEntriesArray_ThrowsArgumentNullException() =>
        // Guarded before anything touches the array, matching TrulicList.Of.
        Assert.Equal("entries", Assert.Throws<ArgumentNullException>(
            () => TrulicMap.Of<string, int>(null!)).ParamName);

    [Fact]
    public void Of_NullKey_Throws_NamingEntriesAndIndex()
    {
        // Without the guard the null key leaked ImmutableSortedDictionary's
        // ArgumentNullException("key"), inconsistent with the styled
        // per-index messages for null values and duplicate keys.
        var ex = Assert.Throws<ArgumentException>(
            () => TrulicMap.Of(("a", 1), ((string)null!, 2)));
        Assert.Equal("entries", ex.ParamName);
        Assert.Contains("index 1", ex.Message, StringComparison.Ordinal);
        Assert.Contains("null key", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Set_ThenGet_RoundTripsWithoutCrash()
    {
        // The crash scenario from #511, now impossible: a successful Set is
        // always readable through Get.
        var map = TrulicMap.Empty<string, string>().Set("k", "v");
        Assert.True(map.ContainsKey("k"));
        Assert.True(map.Get("k").IsSome);
        Assert.Equal("v", map.Get("k").Value);
    }

    // --- Deterministic iteration / ToString (#431) ---

    [Fact]
    public void Iteration_IsStableAcrossConstructionOrders_StringKeys()
    {
        // #431: hash-bucket enumeration order is per-process-nondeterministic
        // (String.GetHashCode is randomized per process). Two maps with the same
        // entries built in different orders must enumerate identically.
        var a = TrulicMap.Of(("banana", 2), ("apple", 1), ("cherry", 3));
        var b = TrulicMap.Of(("cherry", 3), ("banana", 2), ("apple", 1));

        Assert.Equal(
            a.Select(kvp => kvp.Key).ToArray(),
            b.Select(kvp => kvp.Key).ToArray());
        // Sorted (ordinal) key order, not insertion or hash order.
        Assert.Equal(new[] { "apple", "banana", "cherry" }, a.Select(kvp => kvp.Key).ToArray());
    }

    [Fact]
    public void ToString_IsStableAcrossConstructionOrders_AndExact()
    {
        var a = TrulicMap.Of(("b", 2), ("a", 1), ("c", 3));
        var b = TrulicMap.Of(("c", 3), ("a", 1), ("b", 2));
        Assert.Equal(a.ToString(), b.ToString());
        Assert.Equal("{a: 1, b: 2, c: 3}", a.ToString());
    }

    [Fact]
    public void StringKeys_OrderedByOrdinal_NotCulture()
    {
        // Ordinal ordering is culture-independent: uppercase sorts before
        // lowercase regardless of the machine locale.
        var map = TrulicMap.Of(("b", 1), ("A", 2), ("a", 3), ("B", 4));
        Assert.Equal(new[] { "A", "B", "a", "b" }, map.Select(kvp => kvp.Key).ToArray());
    }

    [Fact]
    public void IntegerKeys_IterateInSortedOrder()
    {
        var a = TrulicMap.Of((3, "c"), (1, "a"), (2, "b"));
        var b = TrulicMap.Of((2, "b"), (3, "c"), (1, "a"));
        Assert.Equal(new[] { 1, 2, 3 }, a.Select(kvp => kvp.Key).ToArray());
        Assert.Equal(a.ToString(), b.ToString());
    }
}
