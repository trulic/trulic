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

    /// <summary>
    /// The <see cref="VerificationFailureReason"/> a predicate refusal reports.
    /// </summary>
    /// <remarks>
    /// <para>The schema says a reason is set on every result whose state is not
    /// <c>Verified</c> (<c>docs/spec/verification-result.schema.json</c>), and a
    /// predicate-refused proof used to carry none, so a consumer that groups by
    /// reason lost the row into a null bucket.</para>
    /// <para>One reason per kind, and three different ones, because the three
    /// are closed by different work: an operator the tier cannot state, a body
    /// it cannot read, and an <c>extern</c> it can never read. Collapsing them
    /// would make a count of demand unreadable, which is the whole reason the
    /// field exists.</para>
    /// <para>This stays a C# switch rather than joining
    /// <c>RefusalOutcome</c> in <c>VerificationPolicy.trulic</c>: the answer is
    /// a member of a 19-member published enum, and stating it in Trulic means
    /// declaring that enum a second time as a union with nothing keeping the
    /// two in step. The mapping is pinned member by member instead
    /// (<c>RefusalReasonTests</c>, the AGENTS.md N→M rule).</para>
    /// </remarks>
    public static VerificationFailureReason ReasonFor(this Smt.ProofRefusalPredicate.Kind kind) => kind switch
    {
        Smt.ProofRefusalPredicate.Kind.Operator => VerificationFailureReason.RefusedOperator,
        Smt.ProofRefusalPredicate.Kind.OutOfModule => VerificationFailureReason.OutOfModuleCall,
        Smt.ProofRefusalPredicate.Kind.ExternTaint => VerificationFailureReason.ExternTaint,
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
