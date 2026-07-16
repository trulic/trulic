using System;
using System.Collections.Generic;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// #474(b): <see cref="DomainOutcome{T}"/> is a <c>sealed record</c> (advertising
/// value equality), but the compiler-generated equality compared
/// <see cref="DomainOutcome{T}.Intents"/> by reference. These tests pin
/// content-based equality/hashing over the intent list, consistent with every
/// other runtime type.
/// </summary>
public class DomainOutcomeTests
{
    private sealed record Ev(string Name) : IDomainEvent;

    [Fact]
    public void EqualResultAndEmptyIntents_AreEqual()
    {
        var a = new DomainOutcome<int>(1, Array.Empty<IDomainIntent>());
        var b = new DomainOutcome<int>(1, Array.Empty<IDomainIntent>());
        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void EqualResultAndEqualIntentContents_AreEqual()
    {
        var a = new DomainOutcome<int>(7, new IDomainIntent[] { new Ev("a"), new Ev("b") });
        var b = new DomainOutcome<int>(7, new List<IDomainIntent> { new Ev("a"), new Ev("b") });
        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void DifferentResult_NotEqual()
    {
        var a = new DomainOutcome<int>(1, Array.Empty<IDomainIntent>());
        var b = new DomainOutcome<int>(2, Array.Empty<IDomainIntent>());
        Assert.NotEqual(a, b);
        Assert.True(a != b);
    }

    [Fact]
    public void DifferentIntentContents_NotEqual()
    {
        var a = new DomainOutcome<int>(1, new IDomainIntent[] { new Ev("a") });
        var b = new DomainOutcome<int>(1, new IDomainIntent[] { new Ev("b") });
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void DifferentIntentOrder_NotEqual()
    {
        // Sequence equality is order-sensitive: the intent bag is committed in
        // order (outbox), so [a,b] and [b,a] are distinct outcomes.
        var a = new DomainOutcome<int>(1, new IDomainIntent[] { new Ev("a"), new Ev("b") });
        var b = new DomainOutcome<int>(1, new IDomainIntent[] { new Ev("b"), new Ev("a") });
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void DifferentIntentCount_NotEqual()
    {
        var a = new DomainOutcome<int>(1, new IDomainIntent[] { new Ev("a") });
        var b = new DomainOutcome<int>(1, new IDomainIntent[] { new Ev("a"), new Ev("a") });
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void NullIntents_EqualityAndHash_DoNotThrow()
    {
        // Intents is declared non-nullable, but the record ctor does not
        // validate and reflection/deserialization can produce null. Equality
        // and hashing must stay total: null == null, null != populated.
        var nullA = new DomainOutcome<int>(1, null!);
        var nullB = new DomainOutcome<int>(1, null!);
        var populated = new DomainOutcome<int>(1, Array.Empty<IDomainIntent>());

        Assert.Equal(nullA, nullB);
        Assert.NotEqual(nullA, populated);
        Assert.NotEqual(populated, nullA);
        Assert.Equal(nullA.GetHashCode(), nullB.GetHashCode());
    }
}
