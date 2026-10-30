using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Verification.Coverage;
using Xunit;
using Policy = Trulic.Verification.CoveragePolicy;

namespace Trulic.Verification.Tests.Coverage;

/// <summary>
/// Full-mapping pins for the <c>CoveragePolicy.trulic</c> evidence ranking
/// and its C# adapter (<see cref="CoverageEvidencePolicy"/>): every
/// combination of what reaches an outcome to its evidence, with exact counts,
/// and every variant of the module's union to its namesake. The module's own
/// verify rows run in <c>VerificationPolicyCorpusTests</c> at 100% source
/// coverage.
/// </summary>
public class CoverageEvidencePolicyTests
{
    [Fact]
    public void EvidenceOf_MapsEveryCombination_StrongestFirst()
    {
        var actual = new List<string>();
        foreach (var byRow in new[] { true, false })
        foreach (var byProof in new[] { true, false })
        foreach (var bySample in new[] { true, false })
        foreach (var dead in new[] { true, false })
            actual.Add($"{byRow} {byProof} {bySample} {dead} => {CoverageEvidencePolicy.EvidenceOf(byRow, byProof, bySample, dead)}");

        Assert.Equal(
            [
                "True True True True => ByExample",
                "True True True False => ByExample",
                "True True False True => ByExample",
                "True True False False => ByExample",
                "True False True True => ByExample",
                "True False True False => ByExample",
                "True False False True => ByExample",
                "True False False False => ByExample",
                "False True True True => ByProofOnly",
                "False True True False => ByProofOnly",
                "False True False True => ByProofOnly",
                "False True False False => ByProofOnly",
                "False False True True => SampledOnly",
                "False False True False => SampledOnly",
                "False False False True => Dead",
                "False False False False => None",
            ],
            actual);
        Assert.Equal(
            new Dictionary<CoverageEvidence, int>
            {
                [CoverageEvidence.ByExample] = 8,
                [CoverageEvidence.ByProofOnly] = 4,
                [CoverageEvidence.SampledOnly] = 2,
                [CoverageEvidence.Dead] = 1,
                [CoverageEvidence.None] = 1,
            },
            actual.GroupBy(a => Enum.Parse<CoverageEvidence>(a[(a.IndexOf("=> ", StringComparison.Ordinal) + 3)..]))
                .ToDictionary(g => g.Key, g => g.Count()));
    }

    [Fact]
    public void FromPolicy_MapsEachVariant_ToItsNamesake()
    {
        Assert.Equal(CoverageEvidence.ByExample, CoverageEvidencePolicy.FromPolicy(Policy.OutcomeEvidence.ByExample));
        Assert.Equal(CoverageEvidence.ByProofOnly, CoverageEvidencePolicy.FromPolicy(Policy.OutcomeEvidence.ByProofOnly));
        Assert.Equal(CoverageEvidence.SampledOnly, CoverageEvidencePolicy.FromPolicy(Policy.OutcomeEvidence.SampledOnly));
        Assert.Equal(CoverageEvidence.Dead, CoverageEvidencePolicy.FromPolicy(Policy.OutcomeEvidence.Dead));
        Assert.Equal(CoverageEvidence.None, CoverageEvidencePolicy.FromPolicy(Policy.OutcomeEvidence.Unestablished));
    }

    [Fact]
    public void FromPolicy_RefusesAValueItHasNoNameFor()
    {
        var thrown = Assert.Throws<ArgumentOutOfRangeException>(() => CoverageEvidencePolicy.FromPolicy(null!));
        Assert.Equal("evidence", thrown.ParamName);
    }
}
