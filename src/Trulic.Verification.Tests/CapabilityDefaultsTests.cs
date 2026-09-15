using System;
using Trulic.Runtime.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Pins that <see cref="CapabilityDefaults"/> forwards to the canonical
/// values and never re-declares them. The values themselves are pinned by
/// <c>Trulic.Compiler.Tests.Runtime.CanonicalCapabilityDefaultsTests</c>, so
/// a drift on either side fails exactly one of the two classes.
/// </summary>
public class CapabilityDefaultsTests
{
    [Fact]
    public void Moment_ForwardsToTheCanonicalValue() =>
        Assert.Equal(CanonicalCapabilityDefaults.Moment, CapabilityDefaults.Moment);

    [Fact]
    public void CauseId_ForwardsToTheCanonicalValue() =>
        Assert.Equal(CanonicalCapabilityDefaults.CauseId, CapabilityDefaults.CauseId);

    [Fact]
    public void Seed_ForwardsToTheCanonicalValue() =>
        Assert.Equal(CanonicalCapabilityDefaults.Seed, CapabilityDefaults.Seed);

    [Fact]
    public void Collation_ForwardsToTheCanonicalValue() =>
        Assert.Same(CanonicalCapabilityDefaults.Collation, CapabilityDefaults.Collation);

    [Fact]
    public void Moment_IsDeterministicUtc()
    {
        Assert.Equal(TimeSpan.Zero, CapabilityDefaults.Moment.Offset);
        Assert.Equal(2026, CapabilityDefaults.Moment.Year);
    }

    [Fact]
    public void CauseId_IsFixedNonEmptyGuid() =>
        Assert.NotEqual(Guid.Empty, CapabilityDefaults.CauseId);

    [Fact]
    public void Seed_IsFixedConstant() =>
        Assert.NotEqual(0UL, CapabilityDefaults.Seed);
}
