using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A claim Z3 fails on a reachable defect (ADR-0009, #1261): the failure leads
/// with the defect and gives Z3's input, and the run meets the same defect
/// there.
/// </summary>
internal static class ReachableDefect
{
    public static void IsFailedByZ3(ProofDischargeEngine.Result result, DefectKind kind)
    {
        Assert.True(result.Outcome == ProofDischargeEngine.Outcome.Failed, $"{result.Outcome} {result.Reason}: {result.Detail}");
        Assert.Equal(VerificationFailureReason.ProofDisproven, result.Reason);
        Assert.StartsWith($"{kind.Label()} is reachable — counter-example", result.Detail, StringComparison.Ordinal);
        HasWitnessIfNamed(result.Detail!, result.Witness);
        IsConfirmed(result.CrossCheck, kind);
    }

    public static void IsFailedByZ3(VerificationResult result, DefectKind kind)
    {
        Assert.True(result.State == VerificationState.Failed, $"{result.State} {result.Reason}: {result.Message}");
        Assert.Equal(VerificationFailureReason.ProofDisproven, result.Reason);
        Assert.Null(result.SampledCases);
        Assert.StartsWith($"{kind.Label()} is reachable — counter-example", result.Message, StringComparison.Ordinal);
        HasWitnessIfNamed(result.Message!, result.Witness);
        IsConfirmed(result.CrossCheck, kind);
    }

    // A defect no input decides (a body that converts a literal) names none.
    private static void HasWitnessIfNamed(string detail, WitnessModel? witness)
    {
        if (detail.EndsWith("counter-example (no named witnesses)", StringComparison.Ordinal))
            Assert.Null(witness);
        else
            Assert.NotNull(witness);
    }

    private static void IsConfirmed(CrossCheck? crossCheck, DefectKind kind)
    {
        var check = Assert.IsType<CrossCheck>(crossCheck);
        Assert.Equal(CrossCheckKind.Confirmed, check.Kind);
        Assert.Equal(1, check.Cases);
        Assert.StartsWith($"Z3's counterexample fails when run: defect ({kind.Label()}): ", check.Detail, StringComparison.Ordinal);
    }
}
