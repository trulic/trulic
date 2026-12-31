using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests;

public class VerificationResultContractTests
{
    [Fact]
    public void VerificationResult_EqualsAndHashCode_CoverTraceCallsSubjectAndStructuredFields()
    {
        var baseline = new VerificationResult(
            EntryName: "row_1",
            SourceFile: "Domain.trulic",
            Line: 10,
            Column: 5,
            State: VerificationState.Failed,
            Message: "mismatch",
            TargetFunction: "Domain.Compute",
            BranchPath: [new BranchStep(1, 0)],
            Trace: new ExecutionTrace([new BindingValue(1, "x", "42", ["Public", "Owner"])], [new BranchStep(1, 0)]),
            Calls: [new CallRecord("Domain.Compute", ["42"], [], 1, true, 12, CallExit.Returned, "0", 0, 1)],
            Subject: new CallSpan(0, 1),
            Help: "adjust input",
            ClaimKind: ClaimKind.Verify,
            SolverRefusal: null,
            ThrownValidation: new ThrownValidation("Money", "Domain.Money.NonNegative", "positive"));

        var identical = new VerificationResult(
            EntryName: "row_1",
            SourceFile: "Domain.trulic",
            Line: 10,
            Column: 5,
            State: VerificationState.Failed,
            Message: "mismatch",
            TargetFunction: "Domain.Compute",
            BranchPath: [new BranchStep(1, 0)],
            Trace: new ExecutionTrace([new BindingValue(1, "x", "42", ["Public", "Owner"])], [new BranchStep(1, 0)]),
            Calls: [new CallRecord("Domain.Compute", ["42"], [], 1, true, 12, CallExit.Returned, "0", 0, 1)],
            Subject: new CallSpan(0, 1),
            Help: "adjust input",
            ClaimKind: ClaimKind.Verify,
            SolverRefusal: null,
            ThrownValidation: new ThrownValidation("Money", "Domain.Money.NonNegative", "positive"));

        Assert.Equal(baseline, identical);
        Assert.Equal(baseline.GetHashCode(), identical.GetHashCode());

        Assert.NotEqual(baseline, baseline with { BranchPath = [new BranchStep(1, 1)] });
        Assert.NotEqual(baseline, baseline with { Trace = new ExecutionTrace([new BindingValue(1, "x", "99", ["Public", "Owner"])], [new BranchStep(1, 0)]) });
        Assert.NotEqual(baseline, baseline with { Trace = new ExecutionTrace([new BindingValue(1, "x", "42", ["Public"])], [new BranchStep(1, 0)]) });
        Assert.NotEqual(baseline, baseline with { Calls = [new CallRecord("Domain.Compute", ["99"], [], 1, true, 12, CallExit.Returned, "0", 0, 1)] });
        Assert.NotEqual(baseline, baseline with { Subject = new CallSpan(0, 2) });
        Assert.NotEqual(baseline, baseline with { Help = "different help" });
        Assert.NotEqual(baseline, baseline with { ClaimKind = ClaimKind.Forall });
        Assert.NotEqual(baseline, baseline with { SolverRefusal = "timeout" });
        Assert.NotEqual(baseline, baseline with { ThrownValidation = new ThrownValidation("Rate", "Domain.Rate.Positive") });
    }

    [Fact]
    public void ClaimKindAndSolverRefusal_WorkWithoutStringPrefixOrMarkerScraping()
    {
        var result = new VerificationResult(
            EntryName: "custom_claim_name",
            SourceFile: "Domain.trulic",
            Line: 12,
            Column: 3,
            State: VerificationState.Verified,
            Message: "held on 200 cases",
            TargetFunction: "Domain.Compute",
            SampledCases: 200,
            ClaimKind: ClaimKind.Forall,
            SolverRefusal: "non-linear arithmetic refused");

        Assert.True(VerificationStatePolicy.IsForall(result));
        var diagnostic = ProofConjectureDispatcher.DiagnosticFor(result, "my claim");
        Assert.NotNull(diagnostic);
        Assert.Contains("Z3 refused to prove it: non-linear arithmetic refused; it held on 200 sampled case(s)", diagnostic!.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ExtractThrownValidation_UnwrapsComputedRefusalException()
    {
        var aliasEx = new Trulic.Runtime.AliasValidationException(
            new Trulic.Runtime.ValidationError("Radius", "must be positive"),
            "ProbeError.NotPositive",
            "positive");
        var direct = Trulic.Verification.Internal.CapturingRunContext.ExtractThrownValidation(
            new ComputedRefusalException(aliasEx));
        var nested = Trulic.Verification.Internal.CapturingRunContext.ExtractThrownValidation(
            new ComputedRefusalException(new Trulic.Runtime.LandingRejectionException("NotPositive", aliasEx)));

        Assert.NotNull(direct);
        Assert.Equal("ProbeError.NotPositive", direct!.RejectionKind);
        Assert.Equal("positive", direct.CheckLabel);
        Assert.Equal(direct, nested);
    }
}
