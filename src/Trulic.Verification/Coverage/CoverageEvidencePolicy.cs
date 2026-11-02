using System;
using Policy = Trulic.Verification.CoveragePolicy;

namespace Trulic.Verification.Coverage;

/// <summary>
/// The C# adapter over <c>CoveragePolicy.trulic</c> (#1276): the evidence
/// ranking is decided there, by the function generated from the module, and
/// this class only translates its <c>OutcomeEvidence</c> union to
/// <see cref="CoverageEvidence"/>.
/// </summary>
internal static class CoverageEvidencePolicy
{
    /// <summary>The strongest evidence of what reaches one outcome or line.</summary>
    public static CoverageEvidence EvidenceOf(bool byRow, bool byProof, bool bySample, bool dead) =>
        FromPolicy(Policy.CoveragePolicyFunctions.EvidenceOf(byRow, byProof, bySample, dead));

    public static CoverageEvidence FromPolicy(Policy.OutcomeEvidence evidence) => evidence switch
    {
        Policy.OutcomeEvidence.Variants.ByExample => CoverageEvidence.ByExample,
        Policy.OutcomeEvidence.Variants.ByProofOnly => CoverageEvidence.ByProofOnly,
        Policy.OutcomeEvidence.Variants.SampledOnly => CoverageEvidence.SampledOnly,
        Policy.OutcomeEvidence.Variants.Dead => CoverageEvidence.Dead,
        Policy.OutcomeEvidence.Variants.Unestablished => CoverageEvidence.None,
        _ => throw new ArgumentOutOfRangeException(nameof(evidence), evidence, "unmapped coverage evidence"),
    };
}
