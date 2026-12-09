using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// The runtime half of the §3.12 aggregates (#750). Generated code reaches
/// these helpers rather than LINQ's own, so the width of a whole-number total
/// and the order of a key are the language's and not the host's.
/// </summary>
public class TrulicAggregateTests
{
    [Fact]
    public void Sum_OfWholeNumbers_IsCheckedAtSixtyFourBits()
    {
        var list = TrulicList.Of(1L, 2L, 3L);

        Assert.Equal(6L, TrulicAggregate.TrulicSum(list, x => x));
        Assert.Equal(0L, TrulicAggregate.TrulicSum(TrulicList.Empty<long>(), x => x));
        Assert.Throws<OverflowException>(() =>
            TrulicAggregate.TrulicSum(TrulicList.Of(long.MaxValue, 1L), x => x));
    }

    [Fact]
    public void Sum_OfDecimals_IsExact()
    {
        var list = TrulicList.Of(0.1m, 0.2m);

        Assert.Equal(0.3m, TrulicAggregate.TrulicSum(list, x => x));
        Assert.Equal(0m, TrulicAggregate.TrulicSum(TrulicList.Empty<decimal>(), x => x));
    }

    [Fact]
    public void Count_CountsTheMatchingElements()
    {
        var list = TrulicList.Of(1L, 2L, 3L);

        Assert.Equal(2L, TrulicAggregate.TrulicCount(list, x => x > 1));
        Assert.Equal(0L, TrulicAggregate.TrulicCount(TrulicList.Empty<long>(), x => x > 1));
    }

    [Fact]
    public void MinBy_IsNoneOnEmpty_AndKeepsTheFirstOfEqualKeys()
    {
        Assert.True(TrulicAggregate.TrulicMinBy(TrulicList.Empty<string>(), x => x.Length).IsNone);

        var list = TrulicList.Of("bb", "a", "c", "dd");
        Assert.Equal(Option.Some("a"), TrulicAggregate.TrulicMinBy(list, x => x.Length));
        Assert.Equal(Option.Some("bb"), TrulicAggregate.TrulicMaxBy(list, x => x.Length));
    }

    [Fact]
    public void MinBy_OverATextKey_OrdersByCodePoint()
    {
        var list = TrulicList.Of("a", "B");

        Assert.Equal(Option.Some("B"), TrulicAggregate.TrulicMinBy(list, x => x));
        Assert.Equal(Option.Some("a"), TrulicAggregate.TrulicMaxBy(list, x => x));
    }
}
