using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// #482 — an <c>Unverified</c> proof caused by a transient Z3 resource/time
/// abort (<see cref="VerificationFailureReason.TimeoutInDischarge"/>) is
/// reported at warning severity (TRULIC3015), distinct from a genuinely
/// undischarged proof (TRULIC3007, error) or a solver-incomplete result. The
/// split is decided by the dogfooded <c>DiagnosticFor</c> policy; these tests
/// pin the C# seam that feeds it the transient flag.
/// </summary>
public class DiagnosticSeveritySplitTests
{
    private static VerificationResult ProofResult(VerificationFailureReason? reason) =>
        new(
            EntryName: "proof_F_p",
            SourceFile: "f.trulic",
            Line: 3,
            Column: 1,
            State: VerificationState.Unverified,
            Message: "solver returned unknown",
            TargetFunction: "M.F",
            Reason: reason);

    [Fact]
    public void TransientTimeout_IsAWarning_WithTimedOutCode()
    {
        var diag = ProofConjectureDispatcher.DiagnosticFor(
            ProofResult(VerificationFailureReason.TimeoutInDischarge), "p");

        Assert.NotNull(diag);
        Assert.Equal(DiagnosticCodes.ProofDischargeTimedOut, diag!.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("timed out", diag.Message);
    }

    [Fact]
    public void SolverIncomplete_IsAHardUndischargedError()
    {
        var diag = ProofConjectureDispatcher.DiagnosticFor(
            ProofResult(VerificationFailureReason.SolverIncomplete), "p");

        Assert.NotNull(diag);
        Assert.Equal(DiagnosticCodes.ProofUndischarged, diag!.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    [Fact]
    public void UnclassifiedUnverified_StaysAnUndischargedError()
    {
        // A reasonless Unverified (e.g. an encoder path that set no reason)
        // must not be excused as a transient timeout — it stays a hard error.
        var diag = ProofConjectureDispatcher.DiagnosticFor(ProofResult(null), "p");

        Assert.NotNull(diag);
        Assert.Equal(DiagnosticCodes.ProofUndischarged, diag!.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }
}
