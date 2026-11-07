using Trulic.Compiler.Diagnostics;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

public class VerifyDiagnosticsConverterTests
{
    [Fact]
    public void Convert_VerifiedRow_ReturnsNull()
    {
        var result = new VerificationResult(
            "F_basic", "src.trulic", 5, 1, VerificationState.Verified);

        Assert.Null(VerifyDiagnosticsConverter.Convert(result));
    }

    [Fact]
    public void Convert_FailedVerify_ProducesTrulic3010Error()
    {
        var result = new VerificationResult(
            "F_basic", "src.trulic", 5, 1, VerificationState.Failed,
            Message: "expected 4 got 5", Actual: "5", Expected: "4");

        var diag = VerifyDiagnosticsConverter.Convert(result);

        Assert.NotNull(diag);
        // TRULIC3010 (VerifyFailed = executed assertion failed), NOT TRULIC3001
        // (MissingHappyPathVerification = a static-coverage finding).
        Assert.Equal("TRULIC3010", diag.Code);
        Assert.NotEqual("TRULIC3001", diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("expected 4 got 5", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Convert_RefusedForallClaim_ProducesTrulic3006Warning()
    {
        var result = new VerificationResult(
            "forall_F_p", "src.trulic", 7, 1, VerificationState.Refused,
            Message: "Decimal rounding refused");

        var diag = VerifyDiagnosticsConverter.Convert(result);

        Assert.NotNull(diag);
        Assert.Equal("TRULIC3006", diag.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
    }

    /// <summary>
    /// Z3 refused and the sampler held the claim (#922): Verified, but a
    /// sample is not a proof, so the refusal still warns in the Problems
    /// panel exactly as it does in CI.
    /// </summary>
    [Fact]
    public void Convert_SampledForallClaim_KeepsTheTrulic3006Warning()
    {
        var result = new VerificationResult(
            "forall_F_p", "src.trulic", 7, 1, VerificationState.Verified,
            Message: "sampled 200 cases, no counter-example (Z3 refused to prove it: Decimal rounding refused)",
            Reason: VerificationFailureReason.RefusedOperator,
            SampledCases: 200);

        var diag = VerifyDiagnosticsConverter.Convert(result);

        Assert.NotNull(diag);
        Assert.Equal("TRULIC3006", diag.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
    }

    /// <summary>
    /// The run contradicts Z3 (#1049): the Problems panel shows the same
    /// locked TRULIC3024 error as <c>trulic compile</c>, with the run's detail.
    /// </summary>
    [Fact]
    public void Convert_DisputedForallClaim_ProducesTrulic3024Error()
    {
        var result = new VerificationResult(
            "forall_F_p", "src.trulic", 7, 1, VerificationState.Failed,
            Message: "Z3 proved the claim, and the run falsifies it: counter-example at case 3: n = 1",
            Reason: VerificationFailureReason.ToolchainDisagreement,
            TargetFunction: "M.F",
            CrossCheck: new CrossCheck(CrossCheckKind.Disputed, "Z3 proved the claim, and the run falsifies it: counter-example at case 3: n = 1"));

        var diag = VerifyDiagnosticsConverter.Convert(result);

        Assert.NotNull(diag);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(
            "Forall claim on `M.F`: Z3 and the run disagree, so the toolchain is wrong here: "
            + "Z3 proved the claim, and the run falsifies it: counter-example at case 3: n = 1. "
            + "Report it with this claim; trulic.json cannot lower it",
            diag.Message);
    }

    /// <summary>
    /// A proof over a domain no input satisfies (#1049): Verified, but it
    /// holds vacuously, so the editor shows the TRULIC3025 error.
    /// </summary>
    [Fact]
    public void Convert_VacuousForallClaim_ProducesTrulic3025Error()
    {
        var result = new VerificationResult(
            "forall_F_p", "src.trulic", 7, 1, VerificationState.Verified,
            TargetFunction: "M.F",
            CrossCheck: new CrossCheck(CrossCheckKind.EmptyDomain, "no input satisfies the claim's domain"));

        var diag = VerifyDiagnosticsConverter.Convert(result);

        Assert.NotNull(diag);
        Assert.Equal(DiagnosticCodes.EmptyClaimDomain, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(
            "Forall claim on `M.F` holds vacuously: no input satisfies the claim's domain. "
            + "Widen the `where` clause or the checks so that some input reaches a row",
            diag.Message);
    }

    [Fact]
    public void Convert_UnverifiedForallClaim_ProducesTrulic3007Error()
    {
        var result = new VerificationResult(
            "forall_F_c", "src.trulic", 9, 1, VerificationState.Unverified,
            Message: "no counter-example sampled");

        var diag = VerifyDiagnosticsConverter.Convert(result);

        Assert.NotNull(diag);
        Assert.Equal("TRULIC3007", diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    /// <summary>
    /// Z3 refused and the sampler could not answer either: the claim stays
    /// Refused, and TRULIC3008 says both tiers refused.
    /// </summary>
    [Fact]
    public void Convert_ForallClaimNeitherTierAnswers_ProducesTrulic3008Warning()
    {
        var result = new VerificationResult(
            "forall_F_c", "src.trulic", 9, 1, VerificationState.Refused,
            Message: "Decimal rounding refused; the sampler did not answer either: raw String domain refused",
            Reason: VerificationFailureReason.RefusedOperator,
            SampledCases: 0);

        var diag = VerifyDiagnosticsConverter.Convert(result);

        Assert.NotNull(diag);
        Assert.Equal("TRULIC3008", diag.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
    }

    [Fact]
    public void Convert_UnverifiedForallClaim_FromZ3_ProducesTrulic3007Error()
    {
        var result = new VerificationResult(
            "forall_F_p", "src.trulic", 7, 1, VerificationState.Unverified,
            Message: "solver returned unknown");

        var diag = VerifyDiagnosticsConverter.Convert(result);

        Assert.NotNull(diag);
        Assert.Equal("TRULIC3007", diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    [Fact]
    public void Convert_ExternTaintedForallClaim_ProducesTrulic3013Error()
    {
        // Extern taint is a permanent can't-ever, reported distinctly from an
        // ordinary undischarged claim (TRULIC3007). The code choice comes from
        // the shared VerificationPolicy.trulic, so the Problems panel shows the
        // same TRULIC3013 the dispatcher emits in CI.
        var result = new VerificationResult(
            "forall_F_p", "src.trulic", 7, 1, VerificationState.Unverified,
            Message: "reaches extern Standard.Security.Sha256",
            Reason: VerificationFailureReason.ExternTaint);

        var diag = VerifyDiagnosticsConverter.Convert(result);

        Assert.NotNull(diag);
        Assert.Equal("TRULIC3013", diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    [Fact]
    public void Convert_FailedForallClaim_ReturnsNull_RenderedViaResult()
    {
        // Mirrors ProofConjectureDispatcher.DiagnosticFor: a failed claim's
        // counter-example renders through the result/decoration, not a
        // Problems-panel diagnostic.
        var result = new VerificationResult(
            "forall_F_p", "src.trulic", 7, 1, VerificationState.Failed,
            Message: "counter-example: n = -1");

        Assert.Null(VerifyDiagnosticsConverter.Convert(result));
    }

    [Fact]
    public void Convert_ModuleVcRow_ReturnsNull_NotTheSamplingRefusedCode()
    {
        // Module-VC rows surface as decorations; their diagnostics (encoder
        // failures → TRULIC8001) come from ModuleVcGenerator. The converter
        // must not remap them onto TRULIC3008 (ForallSamplingRefused).
        var result = new VerificationResult(
            "F_RejCompleteness_FundsError",
            "src.trulic", 12, 1,
            VerificationState.Failed,
            Claim: ModuleVcClaim.RejectionCompleteness,
            Message: "variant unreachable");

        Assert.Null(VerifyDiagnosticsConverter.Convert(result));
    }

    [Fact]
    public void Convert_ProvenForallClaimWithAssumptionEvidence_ReturnsInfoDiagnostic()
    {
        var result = new VerificationResult(
            "forall_F_domain",
            "src.trulic", 12, 1,
            VerificationState.Verified,
            Message: "obligation at line 13 is vacuously verified",
            TargetFunction: "M.F",
            ProofEvidence: new ProofEvidenceReport(
                ProofEvidenceAvailability.Available,
                [
                    new ProofObligationEvidence(
                        13, 3, true,
                        [new ProofAssumption("where clause", 12, 20)],
                        [])
                ]));

        var diagnostic = Assert.IsType<Diagnostic>(VerifyDiagnosticsConverter.Convert(result));
        Assert.Equal(DiagnosticCodes.ProofAssumptionEvidence, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Info, diagnostic.Severity);
        Assert.Equal(result.Message, diagnostic.Message);
    }

    [Fact]
    public void Convert_BatchFilters_VerifiedRowsOut()
    {
        var results = new[]
        {
            new VerificationResult("a", "f.trulic", 1, 1, VerificationState.Verified),
            new VerificationResult("b", "f.trulic", 2, 1, VerificationState.Failed),
            new VerificationResult("c", "f.trulic", 3, 1, VerificationState.Refused),
        };

        var diags = VerifyDiagnosticsConverter.Convert(results);

        Assert.Equal(2, diags.Count);
    }

    // Invariant guard (not example-based): an *executed* verification outcome
    // must never be reported with a CONTRACT code. TRULIC3001–3005 are
    // findings about the contract, not one row's result (missing happy-path
    // verify, missing rejection verify, dead member, closed-set violation, an
    // outcome no row took); reusing one for a runtime Failed/Unverified
    // /Refused row makes the two indistinguishable in the Problems panel and in
    // trulic.json severity overrides. This is the assertion that would have
    // caught failed-verify → TRULIC3001 regardless of any one example's baked-in
    // expected value.
    [Theory]
    [InlineData("F_basic", VerificationState.Failed)]      // hand-written verify
    [InlineData("F_basic", VerificationState.Unverified)]
    [InlineData("forall_F_p", VerificationState.Unverified)]
    [InlineData("forall_F_p", VerificationState.Refused)]
    [InlineData("forall_F_c", VerificationState.Refused)]
    public void Convert_ExecutedOutcome_NeverUsesAStaticAnalysisCode(
        string entryName, VerificationState state)
    {
        var result = new VerificationResult(
            entryName, "src.trulic", 5, 1, state, Message: "x", TargetFunction: "M.F");

        var diag = VerifyDiagnosticsConverter.Convert(result);
        if (diag is null) return; // rendered via decoration only — also fine

        string[] staticAnalysisCodes =
        {
            DiagnosticCodes.MissingHappyPathVerification,        // TRULIC3001
            DiagnosticCodes.MissingRejectionVerification,        // TRULIC3002
            DiagnosticCodes.DeadContractMember,                  // TRULIC3003
            DiagnosticCodes.ClosedRejectionSetViolation,         // TRULIC3004
            DiagnosticCodes.UntakenOutcome, // TRULIC3005
        };
        Assert.DoesNotContain(diag.Code, staticAnalysisCodes);
    }

    /// <summary>
    /// An alias landing the gate did not prove (#751) is the locked
    /// TRULIC3020 error in the editor, as in the build, whatever the reason:
    /// a refused operator never falls onto the TRULIC3006 warning that a
    /// refused forall claim gets.
    /// </summary>
    [Theory]
    [InlineData(VerificationState.Failed, VerificationFailureReason.ProofDisproven)]
    [InlineData(VerificationState.Refused, VerificationFailureReason.RefusedOperator)]
    [InlineData(VerificationState.Unverified, VerificationFailureReason.EncoderError)]
    public void Convert_AnUnprovenAliasLanding_IsTheLockedTrulic3020Error(
        VerificationState state, VerificationFailureReason reason)
    {
        const string message = "cannot prove that `x` is a valid WireId: Z3 does not read the condition that leads here.";
        var result = new VerificationResult(
            "vc.landing.F.WireId.9.12", "src.trulic", 9, 12, state,
            Message: message, Claim: ModuleVcClaim.AliasLanding, Reason: reason);

        var diag = VerifyDiagnosticsConverter.Convert(result);

        Assert.NotNull(diag);
        Assert.Equal("TRULIC3020", diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(message, diag.Message);
        Assert.Equal((9, 12), (diag.Location.Line, diag.Location.Column));
    }

    [Fact]
    public void Convert_ACarriedLandingThatFailsOnEveryPath_IsTheSureFailureTrulic2173()
    {
        // The gate's row names the reason; the remedies after the first line
        // reach the editor with the message.
        const string message =
            "`-Magnitude(i) - 1` is never a valid WireId: it fails `value >= 0` (WireId.OutOfRange) wherever the code reaches it. "
            + "The value fails on every path, so a declared rejection does not make it valid.\n"
            + "write `reject WireId.OutOfRange` where the code means to reject, or land a value the checks accept.";
        var result = new VerificationResult(
            "vc.landing.F.WireId.9.12", "src.trulic", 9, 12, VerificationState.Failed,
            Message: message, Claim: ModuleVcClaim.AliasLanding, Reason: VerificationFailureReason.TypeUninhabited);

        var diag = VerifyDiagnosticsConverter.Convert(result);

        Assert.NotNull(diag);
        Assert.Equal("TRULIC2173", diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(message, diag.Message);
    }
}
