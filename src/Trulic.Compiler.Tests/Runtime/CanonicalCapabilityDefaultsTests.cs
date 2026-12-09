using Trulic.Runtime;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// Pins the exact canonical capability values (ADR-0002 "Capability defaults
/// — centralized"). Every <c>contextual</c> verify row and every conjecture
/// sample observes these, so a changed value silently changes a shipped
/// verification outcome. The expected side is a literal, never a re-read of
/// the subject.
/// </summary>
public class CanonicalCapabilityDefaultsTests
{
    [Fact]
    public void Moment_IsMidnightUtcOnTheFirstOf2026() =>
        Assert.Equal(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            CanonicalCapabilityDefaults.Moment);

    [Fact]
    public void Moment_KeepsTheZeroOffsetAndTheExactInstant()
    {
        Assert.Equal(TimeSpan.Zero, CanonicalCapabilityDefaults.Moment.Offset);
        Assert.Equal(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks,
            CanonicalCapabilityDefaults.Moment.UtcTicks);
    }

    [Fact]
    public void CauseId_IsTheAllZeroGuidEndingInOne() =>
        Assert.Equal(
            new Guid("00000000-0000-0000-0000-000000000001"),
            CanonicalCapabilityDefaults.CauseId);

    [Fact]
    public void Seed_IsTheFixedSixtyFourBitConstant() =>
        Assert.Equal(0xC0DE_DEAD_BEEF_F00DUL, CanonicalCapabilityDefaults.Seed);

    [Fact]
    public void Collation_IsTheOrdinalSingleton() =>
        Assert.Same(Collation.Ordinal, CanonicalCapabilityDefaults.Collation);
}
