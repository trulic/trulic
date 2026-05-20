using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// Guards load-bearing behavioral invariants of the hand-written
/// <c>Trulic.Runtime</c> ABI that the <c>PublicAPI.Shipped.txt</c> baseline
/// cannot catch. The baseline pins <em>signatures</em>; these tests pin
/// <em>behavior</em> — most importantly that the value types stay structs
/// whose <c>default</c> is the empty / <c>None</c> case. A silent
/// struct → class/record migration would keep the signature identical yet
/// break every host that relies on <c>default(...)</c>.
/// </summary>
public class RuntimeAbiTests
{
    [Fact]
    public void DefaultOption_IsNone() =>
        Assert.True(default(Option<int>).IsNone);

    [Fact]
    public void DefaultOption_IsNotSome() =>
        Assert.False(default(Option<string>).IsSome);

    [Fact]
    public void DefaultResult_IsError() =>
        Assert.True(default(Result<int, string>).IsError);

    [Fact]
    public void DefaultResult_IsNotOk() =>
        Assert.False(default(Result<int, string>).IsOk);

    [Fact]
    public void DefaultTrulicList_BehavesAsEmpty()
    {
        var list = default(TrulicList<int>);
        Assert.Equal(0, list.Length);
        Assert.Empty(list);
    }

    [Fact]
    public void DefaultTrulicMap_BehavesAsEmpty()
    {
        var map = default(TrulicMap<string, int>);
        Assert.Equal(0, map.Length);
        Assert.False(map.ContainsKey("absent"));
    }

    [Fact]
    public void DomainOutcome_Events_ReturnsOnlyDomainEvents()
    {
        var intents = new IDomainIntent[]
        {
            new TestEvent("first"),
            new TestNonEventIntent(),
            new TestEvent("second"),
        };

        var outcome = new DomainOutcome<int>(42, intents);

        Assert.Equal(42, outcome.Result);
        Assert.Equal(
            new[] { "first", "second" },
            outcome.Events.Cast<TestEvent>().Select(e => e.Name).ToArray());
    }

    private sealed record TestEvent(string Name) : IDomainEvent;

    private sealed class TestNonEventIntent : IDomainIntent;
}
