using System;
using PolicySeverity = Trulic.Verification.VerificationPolicy.DiagnosticSeverity;

namespace Trulic.Verification;

/// <summary>
/// The half of the policy bridge that names a type the execution core cannot
/// see. Two vocabularies qualify. The SMT discharge vocabularies live under
/// <c>Smt/</c>. The compiler's
/// <see cref="Trulic.Compiler.Diagnostics.DiagnosticSeverity"/> gives the
/// severity of a policy-selected diagnostic. The state and claim-kind
/// vocabularies stay in <see cref="VerificationStatePolicy"/>, which moved
/// down to <c>Trulic.Verification.Execution</c> (ADR-0023).
/// <para>
/// These methods translate representations only; every decision lives in
/// <c>VerificationPolicy.trulic</c>.
/// </para>
/// </summary>
public static class VerificationDischargePolicy
{
    public static Trulic.Compiler.Diagnostics.DiagnosticSeverity FromPolicy(PolicySeverity severity) => severity switch
    {
        PolicySeverity.Variants.Info => Trulic.Compiler.Diagnostics.DiagnosticSeverity.Info,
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
}
