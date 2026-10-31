using System;
using Policy = Trulic.Verification.CoveragePolicy;

namespace Trulic.Verification.Coverage;

/// <summary>
/// The C# adapter over <c>CoveragePolicy.trulic</c> (#1276): the evidence
/// ranking, and what the report and an obligation count, are decided there,
/// by the functions generated from the module, and this class only translates
/// between its <c>OutcomeEvidence</c> union and <see cref="CoverageEvidence"/>.
/// </summary>
internal static class CoverageEvidencePolicy
{
    /// <summary>The strongest evidence of what reaches one outcome or line.</summary>
    public static CoverageEvidence EvidenceOf(bool byRow, bool byProof, bool bySample, bool byUnverified, bool dead) =>
        FromPolicy(Policy.CoveragePolicyFunctions.EvidenceOf(byRow, byProof, bySample, byUnverified, dead));

    /// <summary>Whether the report counts evidence of this kind as covered.</summary>
    public static bool CountsInReport(CoverageEvidence evidence) =>
        Policy.CoveragePolicyFunctions.CountsInReport(ToPolicy(evidence));

    /// <summary>Whether evidence of this kind meets a coverage obligation.</summary>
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
