using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.VerificationPolicy;

namespace Trulic.Verification.Smt;

public static class ProofDischargeEngine
{
    public enum Outcome
    {
        Verified,
        Failed,
        Unverified,
        Refused,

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
        CrossCheck? CrossCheck = null,
        ConfirmedDefect? Defect = null,
        string? UnreadCheck = null);

    internal enum DomainAnswer
    {
        Input,

        Empty,

        Unknown,
    }

    internal readonly record struct DomainInput(DomainAnswer Answer, WitnessModel? Witness, string? Detail, bool Transient = false,
        VerificationFailureReason? Reason = null, bool Concrete = false, string? UnreadCheck = null);

    internal static DomainInput FindDomainInput(
        BoundForall proof, BoundFunctionDecl enclosingFunction, BoundModule hir, int assertion)
    {
        // The input is run, so a record input is read field by field.
        using var encoder = new SmtEncoder(enclosingFunction, hir) { ResolveRecordWitnesses = true };
        var found = encoder.FindDomainInput(proof with { Rows = [proof.Rows[assertion]] });
        return found.Status switch
        {
            SmtEncoder.DischargeStatus.Failed => new DomainInput(DomainAnswer.Input, found.Witness, null, Concrete: found.ConcreteDomain,
                UnreadCheck: found.UnreadCheck),
            SmtEncoder.DischargeStatus.Verified => new DomainInput(DomainAnswer.Empty, null, null),
            _ => new DomainInput(DomainAnswer.Unknown, null, found.Detail,
                Transient: found.Reason is VerificationFailureReason.TimeoutInDischarge or VerificationFailureReason.OperationalResourceFailure,
                Reason: found.Reason),
        };
    }

    internal static Result Discharge(
        BoundForall proof, BoundFunctionDecl enclosingFunction, BoundModule hir,
        ExternTaintAnalyzer? externTaint = null,
        bool collectProofEvidence = false,
        Action<PrimaryProofQuery>? captureVerifiedQuery = null,
        bool resolveRecordWitnesses = false,
        bool compareCalleeRejections = false,
        IReadOnlyList<BoundFunctionDecl>? extraFunctions = null)
    {
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(enclosingFunction);
        ArgumentNullException.ThrowIfNull(hir);
        var analysis = hir.Analysis;

        var checkedRows = extraFunctions is { Count: > 0 }
            ? StripExtraCallRows(proof.Rows, extraFunctions)
            : proof.Rows;
        var refusal = ProofRefusalPredicate.Check(
            proof.Where, checkedRows, enclosingFunction, hir, externTaint, extraFunctions);
        if (refusal is not null)
        {
            var outcome = VerificationDischargePolicy.FromPolicy(refusal.RefusalKind.ToPolicy().RefusalOutcome());
            return new Result(
                outcome, refusal.Reason, refusal.Location,
                refusal.RefusalKind == ProofRefusalPredicate.Kind.ExternTaint ? refusal.ExternFqn : null,
                Reason: refusal.RefusalKind.ReasonFor());
        }

        var returnType = ScopeType.Of(enclosingFunction.ReturnType);
        var fractional = ConjectureSampler.UsesFractional(returnType, analysis)
            || proof.Bindings.Any(binding => hir.RangeOf(binding) is { } type
                && ConjectureSampler.UsesFractional(type, analysis));

        using var encoder = new SmtEncoder(enclosingFunction, hir, extraFunctions)
        {
            ResolveRecordWitnesses = resolveRecordWitnesses || fractional,
            CompareCalleeRejections = compareCalleeRejections,
        };
        var discharge = encoder.Discharge(proof, collectProofEvidence, captureVerifiedQuery);

        CrossCheck? crossCheck = null;
        ConfirmedDefect? confirmed = null;
        // The counterexample can break the check that the solver did not read, so only a run confirms it.
        if (discharge is { Status: SmtEncoder.DischargeStatus.Failed, UnreadCheck: { } unread } && !compareCalleeRejections)
        {
            var replay = ClaimCrossCheck.ReplayCounterexample(proof, enclosingFunction, hir, discharge.Witness, unread);
            if (replay.Check.Kind == CrossCheckKind.NotRun && replay.Reason is null or VerificationFailureReason.SolverIncomplete)
                return new Result(Outcome.Refused, $"Z3 does not read {unread}, and no run confirms its counterexample: "
                    + replay.Check.Detail, null, Reason: VerificationFailureReason.RefusedOperator, UnreadCheck: unread);
            discharge = discharge with { Detail = replay.Told(discharge.Detail) };
        }
        if (discharge.Status == SmtEncoder.DischargeStatus.Failed && fractional && !compareCalleeRejections)
        {
            var replay = ClaimCrossCheck.ReplayCounterexample(proof, enclosingFunction, hir, discharge.Witness);
            crossCheck = replay.Check;
            confirmed = replay.Defect;
            discharge = discharge with { Detail = replay.Told(discharge.Detail) };
            if (crossCheck.Kind != CrossCheckKind.Confirmed)
                return new Result(Outcome.Unverified, crossCheck.Detail, null,
                    Reason: replay.Reason ?? (crossCheck.Kind == CrossCheckKind.Disputed
                        ? VerificationFailureReason.ToolchainDisagreement
                        : VerificationFailureReason.SolverIncomplete),
                    CrossCheck: crossCheck);
        }

        if (discharge is { Status: SmtEncoder.DischargeStatus.Refused, Defect: { } defect } && !compareCalleeRejections)
        {
            var replay = ClaimCrossCheck.ReplayCounterexample(proof, enclosingFunction, hir, defect.Witness);
            if (replay.Defect?.Kind == defect.Kind)
                return new Result(Outcome.Failed, defect.Detail, null,
                    Reason: VerificationFailureReason.ProofDisproven, Witness: defect.Witness, CrossCheck: replay.Check, Defect: replay.Defect);
        }

        return discharge.Status switch
        {
            SmtEncoder.DischargeStatus.Verified => new Result(
                Outcome.Verified, null, null, ProofEvidence: discharge.ProofEvidence),
            SmtEncoder.DischargeStatus.Failed => new Result(
                Outcome.Failed, discharge.Detail, null,
                Reason: discharge.Reason, Witness: discharge.Witness, CrossCheck: crossCheck, Defect: confirmed,
                UnreadCheck: discharge.UnreadCheck),
            SmtEncoder.DischargeStatus.Refused => new Result(
                Outcome.Refused, discharge.Detail, null, Reason: discharge.Reason),
            _ => new Result(Outcome.Unverified, discharge.Detail, null, Reason: discharge.Reason),
        };
    }

    private static System.Collections.Immutable.ImmutableArray<BoundVerifyRow> StripExtraCallRows(
        System.Collections.Immutable.ImmutableArray<BoundVerifyRow> rows,
        IReadOnlyList<BoundFunctionDecl> extraFunctions)
    {
        var extraNames = new HashSet<string>(extraFunctions.Select(fn => fn.Name), StringComparer.Ordinal);
        return
        [
            .. rows.Select(row => row.Expectation.Equality is BoundCall call
                && HirBinder.Unwrap(call.Callee).WrittenName is { } name
                && extraNames.Contains(name)
                    ? row with { Expectation = row.Expectation with { Equality = null } }
                    : row),
        ];
    }
}
