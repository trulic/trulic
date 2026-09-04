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

    /// <summary>
    /// The bag a host receives is a snapshot, and it is read-only. The emitted
    /// code hands the record a <c>List&lt;IDomainIntent&gt;</c> it built; without
    /// the snapshot a host casts the property back to that list and adds to an
    /// outcome it already received, and the producer's own list stays wired to
    /// the value it returned. `README.md`: a value never changes after it
    /// exists.
    /// </summary>
    [Fact]
    public void TheIntentBag_IsNeitherTheCallersListNorWritable()
    {
        var built = new List<IDomainIntent> { new Ev("a") };
        var outcome = new DomainOutcome<int>(1, built);

        Assert.IsNotType<List<IDomainIntent>>(outcome.Intents);
        Assert.Throws<NotSupportedException>(
            () => ((IList<IDomainIntent>)outcome.Intents).Add(new Ev("b")));
        Assert.Throws<NotSupportedException>(
            () => ((IList<IDomainIntent>)outcome.Intents)[0] = new Ev("b"));

        built.Add(new Ev("b"));
        Assert.Single(outcome.Intents);

        var withResult = outcome with { Result = 2 };
        Assert.IsNotType<List<IDomainIntent>>(withResult.Intents);
        Assert.Single(withResult.Intents);

        var rebound = outcome with { Intents = built };
        Assert.IsNotType<List<IDomainIntent>>(rebound.Intents);
        Assert.Equal(2, rebound.Intents.Count);
    }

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
