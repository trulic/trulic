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
/// verify rows run under <c>trulic compile</c> in the <c>dogfood</c> CI job,
/// where an outcome no row takes is a TRULIC3005 error.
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
        foreach (var byUnverified in new[] { true, false })
        foreach (var dead in new[] { true, false })
            actual.Add($"{byRow} {byProof} {bySample} {byUnverified} {dead} => {CoverageEvidencePolicy.EvidenceOf(byRow, byProof, bySample, byUnverified, dead)}");

        Assert.Equal(
            [
                "True True True True True => ByExample",
                "True True True True False => ByExample",
                "True True True False True => ByExample",
                "True True True False False => ByExample",
                "True True False True True => ByExample",
                "True True False True False => ByExample",
                "True True False False True => ByExample",
                "True True False False False => ByExample",
                "True False True True True => ByExample",
                "True False True True False => ByExample",
                "True False True False True => ByExample",
                "True False True False False => ByExample",
                "True False False True True => ByExample",
                "True False False True False => ByExample",
                "True False False False True => ByExample",
                "True False False False False => ByExample",
                "False True True True True => ByProofOnly",
                "False True True True False => ByProofOnly",
                "False True True False True => ByProofOnly",
                "False True True False False => ByProofOnly",
                "False True False True True => ByProofOnly",
                "False True False True False => ByProofOnly",
                "False True False False True => ByProofOnly",
                "False True False False False => ByProofOnly",
                "False False True True True => SampledOnly",
                "False False True True False => SampledOnly",
                "False False True False True => SampledOnly",
                "False False True False False => SampledOnly",
                "False False False True True => UnverifiedOnly",
                "False False False True False => UnverifiedOnly",
                "False False False False True => Dead",
                "False False False False False => None",
            ],
            actual);
        Assert.Equal(
            new Dictionary<CoverageEvidence, int>
            {
                [CoverageEvidence.ByExample] = 16,
                [CoverageEvidence.ByProofOnly] = 8,
                [CoverageEvidence.SampledOnly] = 4,
                [CoverageEvidence.UnverifiedOnly] = 2,
                [CoverageEvidence.Dead] = 1,
                [CoverageEvidence.None] = 1,
            },
            actual.GroupBy(a => Enum.Parse<CoverageEvidence>(a[(a.IndexOf("=> ", StringComparison.Ordinal) + 3)..]))
                .ToDictionary(g => g.Key, g => g.Count()));
    }

    [Fact]
    public void ReportAndObligation_SplitEveryKind_AnUnverifiedRowCountsInTheReportOnly()
    {
        // #1281: what ran, ran, so the report counts an Unverified row's
        // outcome; an obligation does not, since the run judged nothing.
        Assert.Equal(
            [
                "ByExample report=True obligation=True",
                "ByProofOnly report=True obligation=True",
                "SampledOnly report=True obligation=True",
                "UnverifiedOnly report=True obligation=False",
                "Dead report=False obligation=False",
                "None report=False obligation=False",
            ],
            Enum.GetValues<CoverageEvidence>().Select(e =>
                $"{e} report={CoverageEvidencePolicy.CountsInReport(e)} obligation={CoverageEvidencePolicy.MeetsObligation(e)}"));
    }

    [Fact]
    public void FromPolicy_MapsEachVariant_ToItsNamesake()
    {
        Assert.Equal(CoverageEvidence.ByExample, CoverageEvidencePolicy.FromPolicy(Policy.OutcomeEvidence.ByExample));
        Assert.Equal(CoverageEvidence.ByProofOnly, CoverageEvidencePolicy.FromPolicy(Policy.OutcomeEvidence.ByProofOnly));
        Assert.Equal(CoverageEvidence.SampledOnly, CoverageEvidencePolicy.FromPolicy(Policy.OutcomeEvidence.SampledOnly));
        Assert.Equal(CoverageEvidence.UnverifiedOnly, CoverageEvidencePolicy.FromPolicy(Policy.OutcomeEvidence.UnverifiedOnly));
        Assert.Equal(CoverageEvidence.Dead, CoverageEvidencePolicy.FromPolicy(Policy.OutcomeEvidence.Dead));
        Assert.Equal(CoverageEvidence.None, CoverageEvidencePolicy.FromPolicy(Policy.OutcomeEvidence.Unestablished));
    }

    [Fact]
    public void ToPolicy_RoundTripsEveryKind()
    {
        Assert.Equal(6, Enum.GetValues<CoverageEvidence>().Length);
        Assert.All(Enum.GetValues<CoverageEvidence>(), e =>
            Assert.Equal(e, CoverageEvidencePolicy.FromPolicy(CoverageEvidencePolicy.ToPolicy(e))));
        var thrown = Assert.Throws<ArgumentOutOfRangeException>(() => CoverageEvidencePolicy.ToPolicy((CoverageEvidence)99));
        Assert.Equal("evidence", thrown.ParamName);
    }

    [Fact]
    public void FromPolicy_RefusesAValueItHasNoNameFor()
    {
        var thrown = Assert.Throws<ArgumentOutOfRangeException>(() => CoverageEvidencePolicy.FromPolicy(null!));
        Assert.Equal("evidence", thrown.ParamName);
    }
}
