using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

public class TrulicListTests
{
    [Fact]
    public void Range_AdmitsTheExactLimitsAndNoPartialResult()
    {
        var full = TrulicList.Range(long.MaxValue - 999_999, 1_000_000).Value;
        Assert.Equal(1_000_000, full.Length);
        Assert.Equal(long.MaxValue - 999_999, full[0]);
        Assert.Equal(long.MaxValue, full[999_999]);
        Assert.True(TrulicList.Range(long.MaxValue - 999_998, 1_000_000).IsNone);
        Assert.True(TrulicList.Range(long.MinValue, 1_000_001).IsNone);
        Assert.Equal(TrulicList.Empty<long>(), TrulicList.Range(long.MinValue, long.MinValue).Value);
    }

    [Fact]
    public void Zip_ChecksBothLengthsBeforeCallingTheSelector()
    {
        var left = TrulicList.Of(1, 2);
        Assert.True(left.Zip<string, int>(TrulicList.Of("x"), (_, _) => throw new InvalidOperationException()).IsNone);
    }

    [Fact]
    public void GroupBy_UsesTheMapOrderAndKeepsTheOrderOfEqualKeys()
    {
        var groups = TrulicList.Of(1.0m, 0m, 1.00m).GroupBy(x => x);
        Assert.Equal(2, groups.Length);
        Assert.Equal(TrulicList.Of(1m, 1m), groups.Get(1m).Value);
        var text = TrulicList.Of("🚚", "\uE000", "Z").GroupBy(x => x);
        Assert.Equal(["Z", "\uE000", "🚚"], text.Entries.Select(row => row.Key));
    }

    [Fact]
    public void Empty_HasZeroLength() =>
        Assert.Equal(0, TrulicList.Empty<int>().Length);

    [Fact]
    public void Of_CreatesListWithElements()
    {
        var list = TrulicList.Of(1, 2, 3);
        Assert.Equal(3, list.Length);
    }

    [Fact]
    public void Add_IncreasesLength()
    {
        var list = TrulicList.Empty<int>().Add(1).Add(2);
        Assert.Equal(2, list.Length);
    }

    // --- Get: Option-returning lookup mirroring TrulicMap.Get (#393) ---

    [Fact]
    public void Get_InRange_ReturnsSome()
    {
        var list = TrulicList.Of(10, 20, 30);
        Assert.Equal(Option.Some(10), list.Get(0));
        Assert.Equal(Option.Some(20), list.Get(1));
        Assert.Equal(Option.Some(30), list.Get(2));
    }

    [Fact]
    public void Get_OutOfBounds_ReturnsNone()
    {
        var list = TrulicList.Of(1);
        Assert.True(list.Get(1).IsNone);
        Assert.True(list.Get(5).IsNone);
        Assert.True(list.Get(-1).IsNone);
    }

    [Fact]
    public void Get_IndexBeyondIntRange_ReturnsNone()
    {
        // Indices are Trulic `Integer` (64-bit); any index outside [0, Length)
        // is the same miss — including indices beyond int range.
        var list = TrulicList.Of(1);
        Assert.True(list.Get(long.MaxValue).IsNone);
        Assert.True(list.Get(long.MinValue).IsNone);
    }

    [Fact]
    public void Get_OnEmptyList_ReturnsNone() =>
        Assert.True(TrulicList.Empty<int>().Get(0).IsNone);

    // --- Indexer: the checked-throw defect path (#393, §3.11) ---

    [Fact]
    public void Indexer_InRange_ReturnsElement()
    {
        var list = TrulicList.Of(10, 20, 30);
        Assert.Equal(10, list[0]);
        Assert.Equal(20, list[1]);
        Assert.Equal(30, list[2]);
    }

    [Fact]
    public void Indexer_OutOfBounds_ThrowsArgumentOutOfRange()
    {
        var list = TrulicList.Of(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => list[5]);
        Assert.Throws<ArgumentOutOfRangeException>(() => list[-1]);
    }

    [Fact]
    public void Indexer_IndexBeyondIntRange_ThrowsArgumentOutOfRange()
    {
        // #475: `checked((int)index)` split out-of-bounds across two exception
        // types — OverflowException for indices > int.MaxValue. A handler
        // written against ArgumentOutOfRangeException missed it. Unified.
        var list = TrulicList.Of(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => list[long.MaxValue]);
        Assert.Throws<ArgumentOutOfRangeException>(() => list[long.MinValue]);
    }

    [Fact]
    public void SetItem_OutOfBounds_ThrowsArgumentOutOfRange()
    {
        var list = TrulicList.Of(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => list.SetItem(5, 9));
        Assert.Throws<ArgumentOutOfRangeException>(() => list.SetItem(long.MaxValue, 9));
    }

    [Fact]
    public void UpdateItem_OutOfBounds_ThrowsArgumentOutOfRange() =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => TrulicList.Of(1).UpdateItem(long.MaxValue, v => v));

    [Fact]
    public void OutOfBounds_Message_NamesIndexAndLength()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => TrulicList.Of(1, 2)[7]);
        Assert.Equal("index", ex.ParamName);
        Assert.Contains("7", ex.Message, StringComparison.Ordinal);
        Assert.Contains("2", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Contains_ExistingElement_True() =>
        Assert.True(TrulicList.Of(1, 2, 3).Contains(2));

    [Fact]
    public void Contains_MissingElement_False() =>
        Assert.False(TrulicList.Of(1, 2, 3).Contains(99));

    [Fact]
    public void Distinct_KeepsFirstOccurrenceOrder()
    {
        var original = TrulicList.Of(3, 1, 3, 2, 1);
        Assert.Equal(TrulicList.Of(3, 1, 2), original.Distinct());
        Assert.Equal(TrulicList.Of(3, 1, 3, 2, 1), original);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(256)]
    public void Distinct_NoncollidingValues_UseLinearEqualityWork(int count)
    {
        var counters = new EqualityWork();
        var values = Enumerable.Range(0, count)
            .Select(key => new CountedValue(key, counters)).ToArray();

        var actual = TrulicList.Of(values).Distinct();

        Assert.Equal(Enumerable.Range(0, count), actual.Select(value => value.Key));
        Assert.InRange(counters.EqualityCalls, 0, count * 2);
        Assert.InRange(counters.HashCalls, 0, count * 2);
    }

    [Fact]
    public void Distinct_HashCollisions_PreserveFirstInstancesAndOrder()
    {
        var first = new CollidingValue(2, "first");
        var second = new CollidingValue(1, "second");
        var third = new CollidingValue(3, "third");
        var original = TrulicList.Of(first, second, new CollidingValue(2, "later"),
            third, new CollidingValue(1, "later"));

        var actual = original.Distinct();

        Assert.Equal(3, actual.Length);
        Assert.Same(first, actual[0]);
        Assert.Same(second, actual[1]);
        Assert.Same(third, actual[2]);
        Assert.Equal(["first", "second", "later", "third", "later"],
            original.Select(value => value.Label));
    }

    [Fact]
    public void Distinct_BytesAndNestedLists_UseValueEquality()
    {
        var one = TrulicBytes.From(new byte[] { 1 });
        var two = TrulicBytes.From(new byte[] { 2 });
        Assert.Equal(TrulicList.Of(two, one), TrulicList.Of(two, one,
            TrulicBytes.From(new byte[] { 2 }), TrulicBytes.From(new byte[] { 1 })).Distinct());
        Assert.Equal(TrulicList.Of(TrulicList.Of(two), TrulicList.Of(one)),
            TrulicList.Of(TrulicList.Of(two), TrulicList.Of(one),
                TrulicList.Of(TrulicBytes.From(new byte[] { 2 }))).Distinct());
        Assert.Equal(TrulicList.Empty<string>(), default(TrulicList<string>).Distinct());
        Assert.Equal(TrulicList.Of("only"), TrulicList.Of("only").Distinct());
    }

    private sealed class EqualityWork
    {
        internal int EqualityCalls;
        internal int HashCalls;
    }

    private sealed class CountedValue(int key, EqualityWork counters) : IEquatable<CountedValue>
    {
        internal int Key => key;

        public bool Equals(CountedValue? other)
        {
            counters.EqualityCalls++;
            return other is not null && key == other.Key;
        }

        public override bool Equals(object? obj) => obj is CountedValue other && Equals(other);

        public override int GetHashCode()
        {
            counters.HashCalls++;
            return key;
        }
    }

    private sealed class CollidingValue(int key, string label) : IEquatable<CollidingValue>
    {
        internal string Label => label;
        private int Key => key;
        public bool Equals(CollidingValue? other) => other is not null && key == other.Key;
        public override bool Equals(object? obj) => obj is CollidingValue other && Equals(other);
        public override int GetHashCode() => 1;
    }

    [Fact]
    public void Flatten_CollapsesExactlyOneLevelInOrder()
    {
        var nested = TrulicList.Of(
            TrulicList.Of(TrulicList.Of(1), TrulicList.Of(2)),
            TrulicList.Of(TrulicList.Of(3)));
        Assert.Equal(
            TrulicList.Of(TrulicList.Of(1), TrulicList.Of(2), TrulicList.Of(3)),
            TrulicList.Flatten(nested));
        Assert.Equal(
            TrulicList.Empty<int>(),
            TrulicList.Flatten(TrulicList.Of(TrulicList.Empty<int>())));
    }

    [Fact]
    public void Flatten_LargeInput_UsesBoundedAllocationWork()
    {
        const int count = 4096;
        var batches = TrulicList.From(Enumerable.Range(0, 64)
            .Select(batch => TrulicList.From(Enumerable.Range(batch * 64, 64))));
        _ = TrulicList.Flatten(batches);
        var before = GC.GetAllocatedBytesForCurrentThread();

        var actual = TrulicList.Flatten(batches);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(Enumerable.Range(0, count), actual);
        Assert.InRange(allocated, 0, count * 128L);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(64)]
    public void Flatten_EmptyBatches_UseBoundedAllocationWork(int count)
    {
        var batches = TrulicList.From(Enumerable.Repeat(default(TrulicList<long>), count));
        _ = TrulicList.Flatten(batches);
        var before = GC.GetAllocatedBytesForCurrentThread();

        var actual = TrulicList.Flatten(batches);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(TrulicList.Empty<long>(), actual);
        Assert.InRange(allocated, 0, 128L);
    }

    [Fact]
    public void Flatten_DefaultListsAndReferences_PreservePopulationAndInputs()
    {
        var first = new object();
        var second = new object();
        var initial = TrulicList.Of(first, second);
        var batches = TrulicList.Of(default(TrulicList<object>), initial,
            TrulicList.Of(first), TrulicList.Empty<object>());

        var actual = TrulicList.Flatten(batches);

        Assert.Equal(3, actual.Length);
        Assert.Same(first, actual[0]);
        Assert.Same(second, actual[1]);
        Assert.Same(first, actual[2]);
        Assert.Equal(TrulicList.Of(first, second), initial);
        Assert.Equal(4, batches.Length);
        Assert.Equal(TrulicList.Empty<object>(),
            TrulicList.Flatten(default(TrulicList<TrulicList<object>>)));
    }

    [Fact]
    public void Add_IsImmutable()
    {
        var original = TrulicList.Of(1, 2);
        var modified = original.Add(3);
        Assert.Equal(2, original.Length);
        Assert.Equal(3, modified.Length);
    }

    // --- Equality ---

    [Fact]
    public void Equal_SameElements_True() =>
        Assert.Equal(TrulicList.Of(1, 2, 3), TrulicList.Of(1, 2, 3));

    [Fact]
    public void Equal_DifferentElements_False() =>
        Assert.NotEqual(TrulicList.Of(1, 2, 3), TrulicList.Of(1, 2, 4));

    [Fact]
    public void Equal_DifferentLengths_False() =>
        Assert.NotEqual(TrulicList.Of(1, 2), TrulicList.Of(1, 2, 3));

    [Fact]
    public void Empty_Equals_Empty() =>
        Assert.Equal(TrulicList.Empty<int>(), TrulicList.Empty<int>());

    [Fact]
    public void EqualityOperator_Works()
    {
        Assert.True(TrulicList.Of(1) == TrulicList.Of(1));
        Assert.True(TrulicList.Of(1) != TrulicList.Of(2));
    }

    // --- Enumeration ---

    [Fact]
    public void Enumerable_IteratesAllElements()
    {
        var list = TrulicList.Of(10, 20, 30);
        var items = list.ToList();
        Assert.Equal([10, 20, 30], items);
    }

    [Fact]
    public void Empty_Enumerable_YieldsNothing() =>
        Assert.Empty(TrulicList.Empty<int>());

    // --- ToString ---

    [Fact]
    public void ToString_ShowsElements() =>
        Assert.Equal("[1, 2, 3]", TrulicList.Of(1, 2, 3).ToString());

    [Fact]
    public void ToString_Empty() =>
        Assert.Equal("[]", TrulicList.Empty<int>().ToString());

    // --- GetHashCode ---

    [Fact]
    public void SameElements_SameHashCode() =>
        Assert.Equal(TrulicList.Of(1, 2).GetHashCode(), TrulicList.Of(1, 2).GetHashCode());

    // --- String lists ---

    [Fact]
    public void StringList_WorksCorrectly()
    {
        var list = TrulicList.Of("a", "b", "c");
        Assert.Equal(3, list.Length);
        Assert.Equal("b", list[1]);
        Assert.True(list.Contains("c"));
        Assert.False(list.Contains("d"));
    }

    // --- Set / SetItem / UpdateItem ---

    [Fact]
    public void SetItem_ReplacesElement()
    {
        var list = TrulicList.Of(1, 2, 3).SetItem(1, 99);
        Assert.Equal(99, list[1]);
        Assert.Equal(3, list.Length);
    }

    [Fact]
    public void Set_ReplacesElement_OriginalUntouched()
    {
        // `Set` is the compile target of the `.set` intrinsic (#577): replace
        // at an index that must exist, returning a new list.
        var original = TrulicList.Of(1, 2, 3);
        var modified = original.Set(1, 99);
        Assert.Equal(TrulicList.Of(1, 99, 3), modified);
        Assert.Equal(TrulicList.Of(1, 2, 3), original);
    }

    [Fact]
    public void Set_OutOfBounds_ThrowsArgumentOutOfRange()
    {
        // Unlike Map.Set, which inserts an absent key, a list cannot extend:
        // an out-of-range index is a defect (§3.11) — one exception type even
        // beyond int range (#475).
        var list = TrulicList.Of(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => list.Set(5, 9));
        Assert.Throws<ArgumentOutOfRangeException>(() => list.Set(-1, 9));
        Assert.Throws<ArgumentOutOfRangeException>(() => list.Set(long.MaxValue, 9));
        Assert.Throws<ArgumentOutOfRangeException>(() => list.Set(long.MinValue, 9));
    }

    [Fact]
    public void Set_OutOfBounds_Message_NamesIndexAndLength()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => TrulicList.Of(1, 2).Set(7, 9));
        Assert.Equal("index", ex.ParamName);
        Assert.Contains("7", ex.Message, StringComparison.Ordinal);
        Assert.Contains("2", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateItem_TransformsElement()
    {
        var list = TrulicList.Of(10, 20, 30).UpdateItem(2, x => x * 10);
        Assert.Equal(300, list[2]);
    }

    [Fact]
    public void UpdateItem_NullUpdate_ThrowsArgumentNullException()
    {
        var ex = Assert.Throws<ArgumentNullException>(
            () => TrulicList.Of(1, 2, 3).UpdateItem(0, null!));
        Assert.Equal("update", ex.ParamName);
    }

    // --- Defensive edge cases ---

    [Fact]
    public void Equals_NonListObject_ReturnsFalse() =>
        Assert.False(TrulicList.Of(1).Equals("not a list"));

    [Fact]
    public void Equals_Null_ReturnsFalse() =>
        Assert.False(TrulicList.Of(1).Equals((object?)null));

    [Fact]
    public void DefaultStruct_HasZeroLength() =>
        Assert.Equal(0, default(TrulicList<int>).Length);

    [Fact]
    public void ImplicitConversion_FromImmutableList()
    {
        // Value-type happy path: the conversion's null-element scan is skipped
        // entirely for non-nullable value types (codegen hot path).
        TrulicList<int> list = System.Collections.Immutable.ImmutableList.Create(1, 2, 3);
        Assert.Equal(3, list.Length);
        Assert.Equal(2, list[1]);
    }

    [Fact]
    public void ImplicitConversion_NullImmutableList_ThrowsArgumentNullException()
    {
        var ex = Assert.Throws<ArgumentNullException>(() =>
        {
            TrulicList<int> _ = (System.Collections.Immutable.ImmutableList<int>)null!;
        });
        Assert.Equal("list", ex.ParamName);
    }

    [Fact]
    public void ImplicitConversion_NullElement_Throws_NamingListAndIndex()
    {
        // The conversion is a write boundary too (#475): generated code
        // funnels LINQ results through it, so a null element must be rejected
        // here as it is in Of.
        var source = System.Collections.Immutable.ImmutableList.Create<string?>("a", null, "b");
        var ex = Assert.Throws<ArgumentException>(() =>
        {
            TrulicList<string?> _ = source;
        });
        Assert.Equal("list", ex.ParamName);
        Assert.Contains("index 1", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NonGenericEnumerator_Works()
    {
        var list = TrulicList.Of(1, 2);
        var enumerable = (System.Collections.IEnumerable)list;
        var count = 0;
        foreach (var _ in enumerable) count++;
        Assert.Equal(2, count);
    }

    // --- No-null element policy (#475) ---

    [Fact]
    public void Add_NullItem_ThrowsArgumentNullException() =>
        Assert.Equal("item", Assert.Throws<ArgumentNullException>(
            () => TrulicList.Of("a").Add(null!)).ParamName);

    [Fact]
    public void SetItem_NullValue_ThrowsArgumentNullException() =>
        Assert.Equal("value", Assert.Throws<ArgumentNullException>(
            () => TrulicList.Of("a").SetItem(0, null!)).ParamName);

    [Fact]
    public void Set_NullValue_ThrowsArgumentNullException() =>
        Assert.Equal("value", Assert.Throws<ArgumentNullException>(
            () => TrulicList.Of("a").Set(0, null!)).ParamName);

    [Fact]
    public void Repeat_NullItem_ThrowsArgumentNullException_ForAnyCount()
    {
        // One contract: a null item is rejected even for count <= 0, where the
        // result would otherwise have been the empty list.
        foreach (var count in new long[] { 2, 0, -5 })
        {
            var ex = Assert.Throws<ArgumentNullException>(
                () => TrulicList.Repeat<string>(null!, count));
            Assert.Equal("item", ex.ParamName);
        }
    }

    [Fact]
    public void Of_NullElement_Throws_NamingItemsAndIndex()
    {
        // Replaces the pre-#475 null-element equality scenario: a list can no
        // longer be constructed around a null element at all.
        var ex = Assert.Throws<ArgumentException>(() => TrulicList.Of("a", null!, "b"));
        Assert.Equal("items", ex.ParamName);
        Assert.Contains("index 1", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Of_NullArray_ThrowsArgumentNullException() =>
        Assert.Equal("items", Assert.Throws<ArgumentNullException>(
            () => TrulicList.Of<string>(null!)).ParamName);

    [Fact]
    public void UpdateItem_UpdateReturnsNull_ThrowsInvalidOperationException()
    {
        // Checked before SetItem so the delegate contract violation is named,
        // instead of surfacing as SetItem's ArgumentNullException("value").
        var ex = Assert.Throws<InvalidOperationException>(
            () => TrulicList.Of("a").UpdateItem(0, _ => null!));
        Assert.Contains("UpdateItem", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InequalityOperator_Works()
    {
        Assert.True(TrulicList.Of(1, 2) != TrulicList.Of(1, 3));
        Assert.False(TrulicList.Of(1, 2) != TrulicList.Of(1, 2));
    }

    [Fact]
    public void Repeat_BuildsCountSizedListOfItem()
    {
        var list = TrulicList.Repeat(7, 3);
        Assert.Equal(TrulicList.Of(7, 7, 7), list);
    }

    [Fact]
    public void Repeat_ZeroCount_IsEmpty() =>
        Assert.Equal(0, TrulicList.Repeat("x", 0).Length);

    [Fact]
    public void Repeat_NegativeCount_IsEmpty() =>
        Assert.Equal(0, TrulicList.Repeat("x", -5).Length);

    [Fact]
    public void Repeat_EqualsListBuiltOtherWays() =>
        Assert.Equal(TrulicList.Empty<decimal>().Add(1.0m).Add(1.0m), TrulicList.Repeat(1.0m, 2));
}
