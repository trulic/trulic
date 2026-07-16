using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

public class TrulicListTests
{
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

    [Fact]
    public void Get_ReturnsCorrectElement()
    {
        var list = TrulicList.Of(10, 20, 30);
        Assert.Equal(10, list.Get(0));
        Assert.Equal(20, list.Get(1));
        Assert.Equal(30, list.Get(2));
    }

    [Fact]
    public void Get_OutOfBounds_Throws()
    {
        var list = TrulicList.Of(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => list.Get(5));
    }

    // --- Unified out-of-bounds exception (#475) ---

    [Fact]
    public void Get_NegativeIndex_ThrowsArgumentOutOfRange() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => TrulicList.Of(1).Get(-1));

    [Fact]
    public void Get_IndexBeyondIntRange_ThrowsArgumentOutOfRange()
    {
        // #475: `checked((int)index)` split out-of-bounds across two exception
        // types — OverflowException for indices > int.MaxValue. A handler
        // written against ArgumentOutOfRangeException missed it. Unified.
        var list = TrulicList.Of(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => list.Get(long.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => list.Get(long.MinValue));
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
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => TrulicList.Of(1, 2).Get(7));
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
        Assert.Equal("b", list.Get(1));
        Assert.True(list.Contains("c"));
        Assert.False(list.Contains("d"));
    }

    // --- SetItem / UpdateItem ---

    [Fact]
    public void SetItem_ReplacesElement()
    {
        var list = TrulicList.Of(1, 2, 3).SetItem(1, 99);
        Assert.Equal(99, list.Get(1));
        Assert.Equal(3, list.Length);
    }

    [Fact]
    public void UpdateItem_TransformsElement()
    {
        var list = TrulicList.Of(10, 20, 30).UpdateItem(2, x => x * 10);
        Assert.Equal(300, list.Get(2));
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
        TrulicList<int> list = System.Collections.Immutable.ImmutableList.Create(1, 2, 3);
        Assert.Equal(3, list.Length);
        Assert.Equal(2, list.Get(1));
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

    [Fact]
    public void GetHashCode_WithNullItems_DoesNotThrow()
    {
        var list = TrulicList.Of<string?>("a", null, "b");
        var other = TrulicList.Of<string?>("a", null, "b");
        Assert.Equal(list.GetHashCode(), other.GetHashCode());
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
