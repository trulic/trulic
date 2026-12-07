using System;
using Policy = Trulic.Verification.CoveragePolicy;

namespace Trulic.Verification.Coverage;

internal static class CoverageEvidencePolicy
{
    public static CoverageEvidence EvidenceOf(bool byRow, bool byProof, bool bySample, bool byUnverified, bool dead) =>
        FromPolicy(Policy.CoveragePolicyFunctions.EvidenceOf(byRow, byProof, bySample, byUnverified, dead));

    public static bool CountsInReport(CoverageEvidence evidence) =>
        Policy.CoveragePolicyFunctions.CountsInReport(ToPolicy(evidence));

    public static bool MeetsObligation(CoverageEvidence evidence) =>
        Policy.CoveragePolicyFunctions.MeetsObligation(ToPolicy(evidence));

    public static CoverageEvidence FromPolicy(Policy.OutcomeEvidence evidence) => evidence switch
    {
        Policy.OutcomeEvidence.Variants.ByExample => CoverageEvidence.ByExample,
        Policy.OutcomeEvidence.Variants.ByProofOnly => CoverageEvidence.ByProofOnly,
        Policy.OutcomeEvidence.Variants.SampledOnly => CoverageEvidence.SampledOnly,
        Policy.OutcomeEvidence.Variants.UnverifiedOnly => CoverageEvidence.UnverifiedOnly,
        Policy.OutcomeEvidence.Variants.Dead => CoverageEvidence.Dead,
        Policy.OutcomeEvidence.Variants.Unestablished => CoverageEvidence.None,
        _ => throw new ArgumentOutOfRangeException(nameof(evidence), evidence, "unmapped coverage evidence"),
    };

    public static Policy.OutcomeEvidence ToPolicy(CoverageEvidence evidence) => evidence switch
    {
        CoverageEvidence.ByExample => Policy.OutcomeEvidence.ByExample,
        CoverageEvidence.ByProofOnly => Policy.OutcomeEvidence.ByProofOnly,
        CoverageEvidence.SampledOnly => Policy.OutcomeEvidence.SampledOnly,
        CoverageEvidence.UnverifiedOnly => Policy.OutcomeEvidence.UnverifiedOnly,
        CoverageEvidence.Dead => Policy.OutcomeEvidence.Dead,
        CoverageEvidence.None => Policy.OutcomeEvidence.Unestablished,
        _ => throw new ArgumentOutOfRangeException(nameof(evidence), evidence, "unmapped coverage evidence"),
    };
}
