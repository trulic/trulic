using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Internal;
using Policy = Trulic.Verification.MutationPolicy;

namespace Trulic.Verification.Mutation;

internal enum MutationVariantOutcome
{
    DistinguishedByRowFailure,

    DistinguishedByDefect,

    DistinguishedByAnalysis,

    DistinguishedByProof,

    Indistinguishable,

    NoIndependentOracle,

    Unassessed,

    EquivalentProved,
    EquivalentBySampling,
}

internal enum EquivalenceVerdict
{
    Proved,
    EquivalentBySampling,
    Disproved,
    Refused,
}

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

    public static Policy.RowReason CategorizeRow(VerificationResult row)
    {
        if (row.State != VerificationState.Unverified) return Policy.RowReason.NotApplicable;
        return Policy.MutationPolicyFunctions.ExecutedRowReason(
            string.Equals(row.Message, CapturingRunContext.NoOutcomeMessage, StringComparison.Ordinal),
            row.Reason == VerificationFailureReason.OperationalResourceFailure);
    }

    public static Policy.RowSignal AgreesSignal => Policy.RowSignal.Agrees;

    public static Policy.RowSignal InfrastructureLossSignal =>
        Policy.MutationPolicyFunctions.SignalOf(Policy.RowState.Unverified, Policy.RowReason.Infrastructure);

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

    public static Policy.MutationLoss MutateMeasurementLoss(
        int unassessed, int noIndependentOracle, int denominator, int derived) =>
        Policy.MutationPolicyFunctions.MutateMeasurementLoss(
            unassessed, noIndependentOracle, denominator, derived);

    public static T FoldLoss<T>(
        Policy.MutationLoss loss, T noLoss, T variantsLost, T nothingAssessed, T nothingDerived) => loss switch
    {
        Policy.MutationLoss.Variants.NoLoss => noLoss,
        Policy.MutationLoss.Variants.VariantsLost => variantsLost,
        Policy.MutationLoss.Variants.NothingAssessed => nothingAssessed,
        Policy.MutationLoss.Variants.NothingDerived => nothingDerived,
        _ => throw new ArgumentOutOfRangeException(nameof(loss), loss, "unmapped mutation loss shape"),
    };

    public static bool SurfacesContractDiagnostic(
        MutationVariantOutcome outcome, Visibility visibility) =>
        Policy.MutationPolicyFunctions.SurfacesContractDiagnostic(
            ToPolicy(outcome), isLibraryInternalExtern: visibility == Visibility.Internal);

    public static Policy.ProgressTally ProgressTallyOf(MutationVariantOutcome outcome) =>
        Policy.MutationPolicyFunctions.ProgressTallyOf(ToPolicy(outcome));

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
