using Xunit;

namespace Trulic.Verification.Tests;

public class VerificationResultTests
{
    [Fact]
    public void Equals_ReturnsTrue_WhenTraceHashesAreSequenceEqual_InDifferentInstances()
    {
        // The whole point of the override: two results carrying identical
        // trace-hash sequences in separate list instances must compare equal.
        // The compiler-generated record equality would fall back to reference
        // equality on the lists and incorrectly report inequality.
        var a = new VerificationResult(
            "F.entry", "F.trulic", 10, 1,
            VerificationState.Verified,
            TraceHashes: new ulong[] { 1, 2, 3 });
        var b = new VerificationResult(
            "F.entry", "F.trulic", 10, 1,
            VerificationState.Verified,
            TraceHashes: new ulong[] { 1, 2, 3 });

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Equals_ReturnsFalse_WhenTraceHashesDiffer()
    {
        var a = new VerificationResult(
            "F.entry", "F.trulic", 10, 1,
            VerificationState.Verified,
            TraceHashes: new ulong[] { 1, 2, 3 });
        var b = new VerificationResult(
            "F.entry", "F.trulic", 10, 1,
            VerificationState.Verified,
            TraceHashes: new ulong[] { 1, 2, 4 });

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Equals_HandlesNullTraceHashes_OnBothSides()
    {
        var a = new VerificationResult(
            "F.entry", "F.trulic", 10, 1, VerificationState.Verified);
        var b = new VerificationResult(
            "F.entry", "F.trulic", 10, 1, VerificationState.Verified);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Equals_ReturnsFalse_WhenOneSideHasTraceHashesAndOtherDoesNot()
    {
        var a = new VerificationResult(
            "F.entry", "F.trulic", 10, 1,
            VerificationState.Verified,
            TraceHashes: new ulong[] { 1 });
        var b = new VerificationResult(
            "F.entry", "F.trulic", 10, 1, VerificationState.Verified);

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Equals_RespectsOtherProperties()
    {
        var a = new VerificationResult(
            "F.entry", "F.trulic", 10, 1, VerificationState.Verified);
        var stateDiff = a with { State = VerificationState.Failed };

        Assert.NotEqual(a, stateDiff);
    }
}
