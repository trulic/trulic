using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Docs;
using Trulic.Verification.Internal;
using Policy = Trulic.Verification.MutationPolicy;

namespace Trulic.Verification.Mutation;

/// <summary>
/// A variant run's classification in the C# vocabulary the report renders.
/// Every value mirrors one <c>MutationPolicy.trulic</c> outcome; the
/// decisions live in the Trulic module, this enum only travels.
/// </summary>
internal enum MutationVariantOutcome
{
    /// <summary>A valid oracle row failed on the variant.</summary>
    DistinguishedByRowFailure,

    /// <summary>The variant introduced a runtime defect an oracle row surfaced.</summary>
    DistinguishedByDefect,

    /// <summary>Semantic analysis rejected the mutated module — reported
    /// separately and excluded from the distinguishing-power denominator.</summary>
    DistinguishedByAnalysis,

    /// <summary>A baseline-Verified proof on the mutated declaration flipped
    /// under re-discharge (the opt-in proof tier).</summary>
    DistinguishedByProof,

    /// <summary>No valid oracle row separated the variant from the original —
    /// concrete under-constraint evidence.</summary>
    Indistinguishable,

    /// <summary>Every entitled row was disqualified by entanglement with the
    /// mutated declaration — the mirroring tautology made visible.</summary>
    NoIndependentOracle,

    /// <summary>The run was lost to infrastructure (host-compile failure, a
    /// row that reported nothing); evidence of nothing.</summary>
    Unassessed,

    /// <summary>The SMT tier proved variant ≡ original over the declared
    /// domain, including equal modeled fault behavior.</summary>
    EquivalentProved,
    EquivalentBySampling,
}

/// <summary>What the lazy equivalence check concluded (C# mirror of the
/// policy's <c>EquivalenceVerdict</c>).</summary>
internal enum EquivalenceVerdict
{
    Proved,
    EquivalentBySampling,
    Disproved,
    Refused,
}

/// <summary>The whole-subject evidence behind an equivalence assessment.</summary>
internal enum EquivalenceEvidenceKind
{
    DistinguishedAtInput,
    SampledEquivalent,
    Inconclusive,
    OperationalLoss,
}

internal enum SurvivorGuidance
{
    OfferRowWithDirection,
    OfferRowNeutral,
    AdviseDeletion,
    ExplainInconclusive,
    ExplainOperationalLoss,
}

/// <summary>
/// Bridges the runtime's C# vocabulary onto the classification functions
/// compiled from <c>MutationPolicy.trulic</c> — the verified single source
/// of truth for the variant-outcome fold (ADR-0019). These methods
/// translate representations only; every decision lives in the Trulic
/// module.
/// </summary>
internal static class MutationOutcomePolicy
{
    public static Policy.RowState ToPolicy(VerificationState state) => state switch
    {
        VerificationState.Verified => Policy.RowState.Verified,
        VerificationState.Failed => Policy.RowState.Failed,
        VerificationState.Unverified => Policy.RowState.Unverified,
        VerificationState.Refused => Policy.RowState.Refused,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "unmapped verification state"),
    };

    /// <summary>
    /// Reason category of one executed variant-run row. Only rows the stage
    /// executed reach this: SMT never runs per variant, so the only
    /// <c>Unverified</c> sources are a runtime defect the variant introduced
    /// (an exception the emitted Run delegate caught) and the harness's
    /// no-outcome sentinel — an infrastructure loss, keyed on the same
    /// constant <see cref="CapturingRunContext"/> writes.
    /// </summary>
    public static Policy.RowReason CategorizeRow(VerificationResult row)
    {
        if (row.State != VerificationState.Unverified) return Policy.RowReason.NotApplicable;
        return Policy.MutationPolicyFunctions.ExecutedRowReason(
            string.Equals(row.Message, CapturingRunContext.NoOutcomeMessage, StringComparison.Ordinal),
            row.Reason == VerificationFailureReason.OperationalResourceFailure);
    }

    /// <summary>The fold's identity: zero executed rows agree with the baseline.</summary>
    public static Policy.RowSignal AgreesSignal => Policy.RowSignal.Agrees;

    /// <summary>The signal a run lost to the harness folds in (host-compile
    /// failure, stage stopped before execution).</summary>
    public static Policy.RowSignal InfrastructureLossSignal =>
        Policy.MutationPolicyFunctions.SignalOf(Policy.RowState.Unverified, Policy.RowReason.Infrastructure);

    /// <summary>Fold the executed rows' evidence, seeded with the identity.</summary>
    public static Policy.RowSignal FoldRows(IEnumerable<VerificationResult> rows)
    {
        var acc = AgreesSignal;
        foreach (var row in rows)
        {
            acc = Policy.MutationPolicyFunctions.CombineSignals(
                acc, Policy.MutationPolicyFunctions.SignalOf(ToPolicy(row.State), CategorizeRow(row)));
        }
        return acc;
    }

    public static Policy.MutationOutcome Classify(
        bool analysisRejected, bool oracleEmpty, Policy.RowSignal folded) =>
        Policy.MutationPolicyFunctions.Classify(analysisRejected, oracleEmpty, folded);

    public static bool ProofFlipDistinguishes(VerificationState variantOutcome) =>
        Policy.MutationPolicyFunctions.ProofFlipDistinguishes(ToPolicy(variantOutcome));

    public static Policy.MutationOutcome ApplyProofTier(
        Policy.MutationOutcome rowOutcome, bool proofDistinguishes) =>
        Policy.MutationPolicyFunctions.ApplyProofTier(rowOutcome, proofDistinguishes);

    public static Policy.MutationOutcome ApplyEquivalence(
        Policy.MutationOutcome rowOutcome, EquivalenceVerdict verdict) =>
        Policy.MutationPolicyFunctions.ApplyEquivalence(rowOutcome, ToPolicy(verdict));

    public static bool CountsInDenominator(Policy.MutationOutcome outcome) =>
        Policy.MutationPolicyFunctions.CountsInDenominator(outcome);

    /// <summary>
    /// What the run lost, if anything — a property of the run, not of the
    /// gate. See
    /// <see cref="Policy.MutationPolicyFunctions.MutateMeasurementLoss"/> for
    /// which shapes report a loss and why. Every output reads this one
    /// value; none re-derives it.
    /// </summary>
    public static Policy.MutationLoss MutateMeasurementLoss(
        int unassessed, int noIndependentOracle, int denominator, int derived) =>
        Policy.MutationPolicyFunctions.MutateMeasurementLoss(
            unassessed, noIndependentOracle, denominator, derived);

    /// <summary>
    /// The one fold over <see cref="Policy.MutationLoss"/>. Every consumer
    /// supplies a value per shape rather than choosing its own fallthrough,
    /// so a fifth shape breaks each call site at compile time instead of
    /// being absorbed by a default arm.
    /// <c>MutationLossPopulation_IsBoundedByTheUnion</c> holds the size.
    /// </summary>
    public static T FoldLoss<T>(
        Policy.MutationLoss loss, T noLoss, T variantsLost, T nothingAssessed, T nothingDerived) => loss switch
    {
        Policy.MutationLoss.Variants.NoLoss => noLoss,
        Policy.MutationLoss.Variants.VariantsLost => variantsLost,
        Policy.MutationLoss.Variants.NothingAssessed => nothingAssessed,
        Policy.MutationLoss.Variants.NothingDerived => nothingDerived,
        _ => throw new ArgumentOutOfRangeException(nameof(loss), loss, "unmapped mutation loss shape"),
    };

    /// <summary>Whether a variant result surfaces the per-declaration
    /// contract diagnostic (an indistinguishable variant on any declaration
    /// but a library-internal extern, <see cref="Visibility.Internal"/>).</summary>
    public static bool SurfacesContractDiagnostic(
        MutationVariantOutcome outcome, Visibility visibility) =>
        Policy.MutationPolicyFunctions.SurfacesContractDiagnostic(
            ToPolicy(outcome), isLibraryInternalExtern: visibility == Visibility.Internal);

    /// <summary>The tally column a variant's result counts in while a build
    /// shows its progress.</summary>
    public static Policy.ProgressTally ProgressTallyOf(MutationVariantOutcome outcome) =>
        Policy.MutationPolicyFunctions.ProgressTallyOf(ToPolicy(outcome));

    /// <summary>The C#-vocabulary outcome translated back onto its policy
    /// value — the inverse of <see cref="FromPolicy(Policy.MutationOutcome)"/>,
    /// used where a rendered result re-enters a policy decision.</summary>
    public static Policy.MutationOutcome ToPolicy(MutationVariantOutcome outcome) => outcome switch
    {
        MutationVariantOutcome.DistinguishedByRowFailure =>
            Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByRowFailure),
        MutationVariantOutcome.DistinguishedByDefect =>
            Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByDefect),
        MutationVariantOutcome.DistinguishedByAnalysis =>
            Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByAnalysis),
        MutationVariantOutcome.DistinguishedByProof =>
            Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByProof),
        MutationVariantOutcome.Indistinguishable => Policy.MutationOutcome.Indistinguishable,
        MutationVariantOutcome.NoIndependentOracle => Policy.MutationOutcome.NoIndependentOracle,
        MutationVariantOutcome.Unassessed => Policy.MutationOutcome.Unassessed,
        MutationVariantOutcome.EquivalentBySampling =>
            Policy.MutationOutcome.Equivalent(Policy.EquivalenceEvidence.Sampled),
        MutationVariantOutcome.EquivalentProved =>
            Policy.MutationOutcome.Equivalent(Policy.EquivalenceEvidence.Proved),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "unmapped variant outcome"),
    };

    public static Policy.EquivalenceVerdict ToPolicy(EquivalenceVerdict verdict) => verdict switch
    {
        EquivalenceVerdict.Proved => Policy.EquivalenceVerdict.Proved,
        EquivalenceVerdict.EquivalentBySampling => Policy.EquivalenceVerdict.EquivalentBySampling,
        EquivalenceVerdict.Disproved => Policy.EquivalenceVerdict.Disproved,
        EquivalenceVerdict.Refused => Policy.EquivalenceVerdict.RefusedCheck,
        _ => throw new ArgumentOutOfRangeException(nameof(verdict), verdict, "unmapped equivalence verdict"),
    };

    public static SurvivorGuidance GuidanceFor(
        DocComparisonEvidence evidence, DocMutationOutcomeKind variant, bool rowPresent)
    {
        var policyEvidence = evidence switch
        {
            DocComparisonEvidence.DistinguishedAtInput => Policy.ComparisonEvidence.DistinguishedAtInput,
            DocComparisonEvidence.SampledEquivalent => Policy.ComparisonEvidence.SampledEquivalent,
            DocComparisonEvidence.Inconclusive => Policy.ComparisonEvidence.Inconclusive,
            DocComparisonEvidence.OperationalLoss => Policy.ComparisonEvidence.OperationalLoss,
            _ => throw new ArgumentOutOfRangeException(nameof(evidence), evidence, "unmapped comparison evidence"),
        };
        Policy.ObservedOutcome Outcome(DocMutationOutcomeKind value) => value switch
        {
            DocMutationOutcomeKind.Returned => Policy.ObservedOutcome.Returned,
            DocMutationOutcomeKind.Rejected => Policy.ObservedOutcome.Rejected,
            DocMutationOutcomeKind.Faulted => Policy.ObservedOutcome.Faulted,
            DocMutationOutcomeKind.Unknown => Policy.ObservedOutcome.Unknown,
            _ => throw new ArgumentOutOfRangeException(nameof(value), value, "unmapped observed outcome"),
        };
        return Policy.MutationPolicyFunctions.GuidanceForComparison(
            policyEvidence, Outcome(variant), rowPresent) switch
        {
            Policy.SurvivorGuidance.Variants.OfferRowWithDirection => SurvivorGuidance.OfferRowWithDirection,
            Policy.SurvivorGuidance.Variants.OfferRowNeutral => SurvivorGuidance.OfferRowNeutral,
            Policy.SurvivorGuidance.Variants.AdviseDeletion => SurvivorGuidance.AdviseDeletion,
            Policy.SurvivorGuidance.Variants.ExplainInconclusive => SurvivorGuidance.ExplainInconclusive,
            Policy.SurvivorGuidance.Variants.ExplainOperationalLoss => SurvivorGuidance.ExplainOperationalLoss,
            _ => throw new InvalidOperationException("unmapped survivor guidance"),
        };
    }

    public static MutationVariantOutcome FromPolicy(Policy.MutationOutcome outcome) => outcome switch
    {
        Policy.MutationOutcome.Variants.Distinguished d => FromPolicy(d.By),
        Policy.MutationOutcome.Variants.Indistinguishable => MutationVariantOutcome.Indistinguishable,
        Policy.MutationOutcome.Variants.NoIndependentOracle => MutationVariantOutcome.NoIndependentOracle,
        Policy.MutationOutcome.Variants.Unassessed => MutationVariantOutcome.Unassessed,
        Policy.MutationOutcome.Variants.Equivalent { Evidence: Policy.EquivalenceEvidence.Variants.Sampled } => MutationVariantOutcome.EquivalentBySampling,
        Policy.MutationOutcome.Variants.Equivalent { Evidence: Policy.EquivalenceEvidence.Variants.Proved } => MutationVariantOutcome.EquivalentProved,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "unmapped mutation outcome"),
    };

    private static MutationVariantOutcome FromPolicy(Policy.DistinguishedBy channel) => channel switch
    {
        Policy.DistinguishedBy.Variants.ByRowFailure => MutationVariantOutcome.DistinguishedByRowFailure,
        Policy.DistinguishedBy.Variants.ByDefect => MutationVariantOutcome.DistinguishedByDefect,
        Policy.DistinguishedBy.Variants.ByAnalysis => MutationVariantOutcome.DistinguishedByAnalysis,
        Policy.DistinguishedBy.Variants.ByProof => MutationVariantOutcome.DistinguishedByProof,
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "unmapped distinguishing channel"),
    };
}
