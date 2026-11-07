using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Smt;
using Trulic.Verification.VerificationPolicy;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using VerificationState = Trulic.Verification.VerificationState;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Project failed / refused / unverified <see cref="VerificationResult"/>s
/// into compiler <see cref="CompilerDiagnostic"/>s so the existing
/// <c>DiagnosticsPublisher</c> can render them to the Problems panel
/// with the same TRULIC3xxx codes <c>trulic compile</c> emits in CI —
/// both paths take their code + severity from the shared policy in
/// <c>VerificationPolicy.trulic</c>. Verified results produce no
/// diagnostic — they're communicated through the live-decoration channel
/// only, except an opted-in proven forall claim with reportable assumption
/// evidence emits the informational TRULIC3018 (ADR-0004 §LSP wire surface),
/// and a sampled one keeps the TRULIC3006 warning Z3's refusal raised.
/// </summary>
public static class VerifyDiagnosticsConverter
{
    /// <summary>
    /// Convert one result. Returns null when the state is
    /// <see cref="VerificationState.Verified"/> without reportable assumption
    /// evidence, or when the result lacks the source location needed to attach
    /// a diagnostic.
    /// </summary>
    public static CompilerDiagnostic? Convert(VerificationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Line <= 0) return null;

        // An alias landing the gate did not prove (#751) is the locked
        // TRULIC3020 error, and a carried landing that fails on every path is
        // the sure failure TRULIC2173. The policy leaves module-VC rows to
        // their generator, whose diagnostics the editor drops, so the row
        // carries it, with the remedies after its first line.
        if (result.Claim == ModuleVcClaim.AliasLanding)
        {
            return result.State == VerificationState.Verified
                ? null
                : new CompilerDiagnostic(
                    Code: result.Reason == VerificationFailureReason.TypeUninhabited
                        ? DiagnosticCodes.SureLandingFailure
                        : DiagnosticCodes.UnprovenLanding,
                    Message: result.Message ?? "cannot prove this alias landing",
                    Severity: Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                    Location: new SourceLocation(result.Line, result.Column));
        }

        // The (kind, state, extern-taint, transient, sampled) → (code, severity) decision
        // lives in VerificationPolicy.trulic (DiagnosticFor) — the same policy
        // the dispatcher renders in CI, so the Problems panel and `compile
        // verify` can never disagree on a code. Verified rows and module-VC rows
        // come back NoDiagnostic (decoration channel / VC-generator ownership).
        // A transient Z3 timeout (#482) surfaces as a warning, not a hard error.
        var choice = VerificationStatePolicy.ClaimKindOf(result).DiagnosticFor(
            result.State.ToPolicy(),
            result.Reason == VerificationFailureReason.ExternTaint,
            result.Reason == VerificationFailureReason.TimeoutInDischarge,
            result.Reason == VerificationFailureReason.DefectFreedomUnproven,
            result.ProofEvidence is { } evidence
                && (evidence.Availability == ProofEvidenceAvailability.Unavailable
                    || evidence.Obligations.Any(e =>
                        e.IsVacuous || e.UnusedAssumptions.Count > 0)),
            // A claim Z3 refused and the sampler answered (#922): sampled,
            // not proven, so it still warns.
            result.SampledCases is not null,
            ProofConjectureDispatcher.CrossCheckFindingOf(result));
        if (choice is not DiagnosticChoice.Variants.Emit emit) return null;

        return new CompilerDiagnostic(
            Code: emit.Code,
            Message: MessageFor(result),
            Severity: VerificationDischargePolicy.FromPolicy(emit.Severity),
            Location: new SourceLocation(result.Line, result.Column));
    }

    /// <summary>
    /// Convert a batch of results, dropping the Verified ones.
    /// </summary>
    public static IReadOnlyList<CompilerDiagnostic> Convert(IEnumerable<VerificationResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var list = new List<CompilerDiagnostic>();
        foreach (var result in results)
        {
            var diag = Convert(result);
            if (diag is not null) list.Add(diag);
        }
        return list;
    }

    private static string MessageFor(VerificationResult result)
    {
        if (result.CrossCheck?.Kind == CrossCheckKind.Disputed)
            return $"Forall claim {ProofConjectureDispatcher.DisagreementText(result)}";
        if (result.CrossCheck?.Kind == CrossCheckKind.EmptyDomain)
            return $"Forall claim {ProofConjectureDispatcher.EmptyDomainText(result)}";
        var message = result.Message ?? $"verification {result.State}";
        if (result.State == VerificationState.Failed &&
            (result.Actual is not null || result.Expected is not null))
        {
            var summary = WitnessPrettyPrinter.FormatActualExpected(result.Expected, result.Actual)
                .ReplaceLineEndings(" — ");
            return $"{message}: {summary}";
        }
        return message;
    }
}
