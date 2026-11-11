using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Verification.VerificationPolicy;

namespace Trulic.Verification.Smt;

/// <summary>
/// Single entry point for discharging a Trulic <c>verify … forall</c> claim:
/// runs the #268 refusal predicate first, then dispatches surviving proofs
/// to the SMT encoder. Returns one of the four verification states
/// (verified / failed / unverified / refused) plus a human-readable detail.
///
/// <para>The engine is intentionally a thin orchestrator. The interesting
/// invariants (which expressions refuse, how Decimal is encoded) live in
/// <see cref="ProofRefusalPredicate"/> and <see cref="SmtEncoder"/>, where
/// they are testable in isolation.</para>
/// </summary>
public static class ProofDischargeEngine
{
    public enum Outcome
    {
        Verified,
        Failed,
        Unverified,
        Refused,

        /// <summary>
        /// The proof transitively reaches an <c>extern</c>; it can never be
        /// discharged symbolically. Surfaced downstream as <c>Unverified</c>
        /// carrying <c>Reason.ExternTaint</c> and TRULIC3013, kept a separate
        /// engine outcome so the dispatcher can attach the reason and the
        /// reached-extern name without re-deriving them.
        /// </summary>
        ExternTainted,
    }

    public readonly record struct Result(
        Outcome Outcome,
        string? Detail,
        SourceLocation? RefusedAt,
        string? ReachedExtern = null,
        VerificationFailureReason? Reason = null,
        WitnessModel? Witness = null,
        ProofEvidenceReport? ProofEvidence = null,
        CrossCheck? CrossCheck = null);

    /// <summary>What Z3 says about a claim's domain (#1049).</summary>
    internal enum DomainAnswer
    {
        /// <summary>Z3 found an input in the domain: <see cref="DomainInput.Witness"/>.</summary>
        Input,

        /// <summary>No input satisfies the domain, so the claim holds vacuously.</summary>
        Empty,

        /// <summary>Z3 could not tell; <see cref="DomainInput.Detail"/> says why.</summary>
        Unknown,
    }

    /// <summary>Z3's answer about a claim's domain. <c>Transient</c> marks an
    /// <see cref="DomainAnswer.Unknown"/> from a time or resource bound, which
    /// another run may answer.</summary>
    internal readonly record struct DomainInput(DomainAnswer Answer, WitnessModel? Witness, string? Detail, bool Transient = false, VerificationFailureReason? Reason = null);

    /// <summary>
    /// Asks Z3 for one input in the domain of a claim it proved
    /// (<see cref="SmtEncoder.FindDomainInput"/>), for the cross-check when no
    /// sample ran in the domain (#1049).
    /// </summary>
    internal static DomainInput FindDomainInput(
        ForallBlock proof, FunctionDecl enclosingFunction, ModuleDecl module, ModuleAnalysis analysis)
    {
        // The input is run, so a record input is read field by field.
        using var encoder = new SmtEncoder(enclosingFunction, module, analysis) { ResolveRecordWitnesses = true };
        var found = encoder.FindDomainInput(proof);
        return found.Status switch
        {
            SmtEncoder.DischargeStatus.Failed => new DomainInput(DomainAnswer.Input, found.Witness, null),
            SmtEncoder.DischargeStatus.Verified => new DomainInput(DomainAnswer.Empty, null, null),
            _ => new DomainInput(DomainAnswer.Unknown, null, found.Detail,
                Transient: found.Reason is VerificationFailureReason.TimeoutInDischarge or VerificationFailureReason.OperationalResourceFailure,
                Reason: found.Reason),
        };
    }

    public static Result Discharge(
        ForallBlock proof,
        FunctionDecl enclosingFunction,
        ModuleDecl module,
        bool collectProofEvidence = false)
        => Discharge(
            proof, enclosingFunction, module, ModuleAnalysis.Build(module),
            collectProofEvidence: collectProofEvidence,
            captureVerifiedQuery: null);

    /// <summary>
    /// Internal overload that reuses pre-built per-module lookups. Called
    /// from <see cref="ProofConjectureDispatcher"/> so the lookups are built
    /// once per module rather than once per proof. When
    /// <paramref name="externTaint"/> is supplied, a proof reaching an extern
    /// is classified as <see cref="Outcome.ExternTainted"/> (vs the generic
    /// out-of-module <see cref="Outcome.Refused"/> for an imported pure call).
    /// </summary>
    internal static Result Discharge(
        ForallBlock proof, FunctionDecl enclosingFunction, ModuleDecl module, ModuleAnalysis analysis,
        ExternTaintAnalyzer? externTaint = null,
        bool collectProofEvidence = false,
        Action<string>? captureVerifiedQuery = null,
        bool resolveRecordWitnesses = false,
        bool compareCalleeRejections = false)
    {
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(enclosingFunction);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(analysis);

        var refusal = ProofRefusalPredicate.Check(
            proof.Where, proof.Assertions, enclosingFunction, module, analysis, externTaint);
        if (refusal is not null)
        {
            // Refusal-kind classification is dogfooded policy
            // (VerificationPolicy.RefusalOutcome): extern taint keeps its own
            // outcome so it is never masked as a widenable refusal. The
            // ExternFqn payload is keyed on the refusal KIND — the owner of
            // the datum — not the policy-mapped outcome, so a policy
            // reclassification can never drop or misattach it.
            var outcome = VerificationDischargePolicy.FromPolicy(refusal.RefusalKind.ToPolicy().RefusalOutcome());
            return new Result(
                outcome, refusal.Reason, refusal.Location,
                refusal.RefusalKind == ProofRefusalPredicate.Kind.ExternTaint ? refusal.ExternFqn : null,
                // The schema promises a reason on every non-Verified result, and
                // this exit gave none until #897 read the census. Keyed on the
                // refusal KIND, beside the outcome, so the two can never
                // disagree about which refusal a row reports.
                Reason: refusal.RefusalKind.ReasonFor());
        }

        var fractional = ConjectureSampler.UsesFractional(enclosingFunction.ReturnType, analysis)
            || proof.Bindings.Any(binding => ForallBindingTypes.Resolved(binding, analysis.Typed) is { } type
                && ConjectureSampler.UsesFractional(type, analysis));

        using var encoder = new SmtEncoder(enclosingFunction, module, analysis)
        {
            ResolveRecordWitnesses = resolveRecordWitnesses || fractional,
            CompareCalleeRejections = compareCalleeRejections,
        };
        var discharge = encoder.Discharge(proof, collectProofEvidence, captureVerifiedQuery);

        CrossCheck? crossCheck = null;
        if (discharge.Status == SmtEncoder.DischargeStatus.Failed && fractional && !compareCalleeRejections)
        {
            var replay = ClaimCrossCheck.ReplayCounterexample(proof, enclosingFunction, analysis, discharge.Witness);
            crossCheck = replay.Check;
            if (crossCheck.Kind != CrossCheckKind.Confirmed)
                return new Result(Outcome.Unverified, crossCheck.Detail, null,
                    Reason: replay.Reason ?? (crossCheck.Kind == CrossCheckKind.Disputed
                        ? VerificationFailureReason.ToolchainDisagreement
                        : VerificationFailureReason.SolverIncomplete),
                    CrossCheck: crossCheck);
        }

        // Z3's model of a reachable defect fails the claim once the run meets
        // that defect at Z3's input (ADR-0009, #1261). A run that holds there,
        // or cannot answer, leaves the refusal and its sampler route as they were.
        if (discharge is { Status: SmtEncoder.DischargeStatus.Refused, Defect: { } defect } && !compareCalleeRejections)
        {
            var replay = ClaimCrossCheck.ReplayCounterexample(proof, enclosingFunction, analysis, defect.Witness);
            if (MeetsDefect(replay.Check, defect.Kind))
                return new Result(Outcome.Failed, defect.Detail, null,
                    Reason: VerificationFailureReason.ProofDisproven, Witness: defect.Witness, CrossCheck: replay.Check);
        }

        return discharge.Status switch
        {
            SmtEncoder.DischargeStatus.Verified => new Result(
                Outcome.Verified, null, null, ProofEvidence: discharge.ProofEvidence),
            SmtEncoder.DischargeStatus.Failed => new Result(
                Outcome.Failed, discharge.Detail, null,
                Reason: discharge.Reason, Witness: discharge.Witness, CrossCheck: crossCheck),
            // ADR-0009 — the claim holds over ℤ but defect-freedom could not be
            // established; a widenable refusal (TRULIC3016) carrying the
            // bound-the-input hint, distinct from a Decimal-operator refusal.
            SmtEncoder.DischargeStatus.Refused => new Result(
                Outcome.Refused, discharge.Detail, null, Reason: discharge.Reason),
            // Unverified carries the timeout / incomplete / encoder-error reason
            // the encoder classified (#482) so the dispatcher can pick the right
            // diagnostic severity rather than flattening every case to an error.
            _ => new Result(Outcome.Unverified, discharge.Detail, null, Reason: discharge.Reason),
        };
    }

    // The run confirms Z3's defect when it fails at Z3's input on the same
    // defect; `ConjectureSampler.Replay` names a defect by its label. A run
    // that fails there on another ground confirms nothing:
    // RoundingTieGridTests.AZ3DefectWhereTheRunFailsForAnotherReason_IsNotReportedAsThatDefect.
    private static bool MeetsDefect(CrossCheck check, DefectKind kind) =>
        check.Kind == CrossCheckKind.Confirmed
        && check.Detail.StartsWith($"Z3's counterexample fails when run: defect ({kind.Label()}):", StringComparison.Ordinal);
}
