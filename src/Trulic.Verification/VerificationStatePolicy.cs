using System;
using PolicySeverity = Trulic.Verification.VerificationPolicy.DiagnosticSeverity;
using PolicyState = Trulic.Verification.VerificationPolicy.VerificationState;

namespace Trulic.Verification;

/// <summary>
/// Bridges the runtime's C# vocabulary onto the policy functions compiled
/// from <c>VerificationPolicy.trulic</c> — the verified single source of
/// truth for outcome folding, export mapping, diagnostic selection, and the
/// exit-code decision. These methods translate representations only; every
/// decision lives in the Trulic module.
/// </summary>
public static class VerificationStatePolicy
{
    public static PolicyState ToPolicy(this VerificationState state) => state switch
    {
        VerificationState.Verified => PolicyState.Verified,
        VerificationState.Failed => PolicyState.Failed,
        VerificationState.Unverified => PolicyState.Unverified,
        VerificationState.Refused => PolicyState.Refused,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "unmapped verification state"),
    };

    public static VerificationState FromPolicy(PolicyState state) => state switch
    {
        PolicyState.Variants.Verified => VerificationState.Verified,
        PolicyState.Variants.Failed => VerificationState.Failed,
        PolicyState.Variants.Unverified => VerificationState.Unverified,
        PolicyState.Variants.Refused => VerificationState.Refused,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "unmapped policy state"),
    };

    public static Trulic.Compiler.Diagnostics.DiagnosticSeverity FromPolicy(PolicySeverity severity) => severity switch
    {
        PolicySeverity.Variants.Warning => Trulic.Compiler.Diagnostics.DiagnosticSeverity.Warning,
        PolicySeverity.Variants.Error => Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
        _ => throw new ArgumentOutOfRangeException(nameof(severity), severity, "unmapped policy severity"),
    };

    public static VerificationPolicy.RefusalKind ToPolicy(this Smt.ProofRefusalPredicate.Kind kind) => kind switch
    {
        Smt.ProofRefusalPredicate.Kind.Operator => VerificationPolicy.RefusalKind.Operator,
        Smt.ProofRefusalPredicate.Kind.OutOfModule => VerificationPolicy.RefusalKind.OutOfModule,
        Smt.ProofRefusalPredicate.Kind.ExternTaint => VerificationPolicy.RefusalKind.ExternTaint,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unmapped refusal kind"),
    };

    public static Smt.ProofDischargeEngine.Outcome FromPolicy(VerificationPolicy.ProofEngineOutcome outcome) => outcome switch
    {
        VerificationPolicy.ProofEngineOutcome.Variants.Verified => Smt.ProofDischargeEngine.Outcome.Verified,
        VerificationPolicy.ProofEngineOutcome.Variants.Failed => Smt.ProofDischargeEngine.Outcome.Failed,
        VerificationPolicy.ProofEngineOutcome.Variants.Refused => Smt.ProofDischargeEngine.Outcome.Refused,
        VerificationPolicy.ProofEngineOutcome.Variants.Unverified => Smt.ProofDischargeEngine.Outcome.Unverified,
        VerificationPolicy.ProofEngineOutcome.Variants.ExternTainted => Smt.ProofDischargeEngine.Outcome.ExternTainted,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "unmapped proof engine outcome"),
    };

    internal static VerificationPolicy.Producibility ToPolicy(this Smt.RejectionProducibility.Verdict verdict) => verdict switch
    {
        Smt.RejectionProducibility.Verdict.Producible => VerificationPolicy.Producibility.Producible,
        Smt.RejectionProducibility.Verdict.Dead => VerificationPolicy.Producibility.Dead,
        Smt.RejectionProducibility.Verdict.Unknown => VerificationPolicy.Producibility.Unknown,
        _ => throw new ArgumentOutOfRangeException(nameof(verdict), verdict, "unmapped producibility verdict"),
    };

    /// <summary>
    /// The policy claim kind of a result row: module-VC rows are flagged by
    /// <see cref="VerificationResult.Claim"/>; proof and conjecture rows by
    /// their manifest entry-name prefix; everything else is a verify row.
    /// </summary>
    public static VerificationPolicy.ClaimKind ClaimKindOf(VerificationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Claim != ModuleVcClaim.None) return VerificationPolicy.ClaimKind.ModuleVc;
        if (result.EntryName.StartsWith("proof_", StringComparison.Ordinal)) return VerificationPolicy.ClaimKind.Proof;
        if (result.EntryName.StartsWith("conjecture_", StringComparison.Ordinal)) return VerificationPolicy.ClaimKind.Conjecture;
        return VerificationPolicy.ClaimKind.Verify;
    }
}
