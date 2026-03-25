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
}
