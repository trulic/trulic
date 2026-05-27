using System;
using Xunit;

namespace Trulic.Verification.Tests;

public class CapabilityDefaultsTests
{
    [Fact]
    public void Moment_Is_Deterministic_Utc()
    {
        Assert.Equal(DateTimeKind.Utc, CapabilityDefaults.Moment.Kind);
        Assert.Equal(2026, CapabilityDefaults.Moment.Year);
    }

    [Fact]
    public void CauseId_Is_Fixed_Non_Empty_Guid()
    {
        Assert.NotEqual(Guid.Empty, CapabilityDefaults.CauseId);
    }

    [Fact]
    public void Seed_Is_Fixed_Constant()
    {
        Assert.NotEqual(0UL, CapabilityDefaults.Seed);
    }
}
