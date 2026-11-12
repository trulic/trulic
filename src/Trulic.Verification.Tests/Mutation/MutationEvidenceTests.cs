using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Coverage;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

public class MutationEvidenceTests
{
    [Fact]
    public void EveryEquivalenceAssessment_PreservesItsVerdictAndWitnessProvenance()
    {
        var module = TrulicParser.Parse("module Probe.Evidence pure F(n: Integer): Integer { return n + 1; }");
        var variant = new MutationVariant(module, "Probe.Evidence.F", MutationOp.ArithmeticSwap,
            new SourceLocation(1, 74), null, "+", "-", MutationSubjectKind.Function);
        var sample = new EquivalenceSamplingEvidence(1285, 1000, 3, 2, 0, 1, 2, true,
            "lost input", "TRULIC3006", "prover refusal", ["n = 0", "n = 1"], new string('a', 64), ["n: Integer"]);
        var native = Enum.GetValues<EquivalenceVerdict>();
        Assert.Equal(4, native.Length);
        var projected = native.Select(verdict => MutationEvidence.Of(new MutationVariantResult(variant,
            verdict switch
            {
                EquivalenceVerdict.Proved => MutationVariantOutcome.EquivalentProved,
                EquivalenceVerdict.EquivalentBySampling => MutationVariantOutcome.EquivalentBySampling,
                _ => MutationVariantOutcome.Indistinguishable,
            }, 5, 1, 4, true, true, new EquivalenceAssessment(verdict)),
            ("ArithmeticSwap", "+ -> -", 1), module)).ToArray();
        Assert.Equal(new DocEquivalenceVerdict?[] { DocEquivalenceVerdict.Proved, DocEquivalenceVerdict.EquivalentBySampling,
            DocEquivalenceVerdict.Disproved, DocEquivalenceVerdict.Refused }, projected.Select(value => value.Equivalence));
        Assert.Equal(4, projected.Select(value => value.Equivalence).Distinct().Count());
        var refused = MutationEvidence.Of(new MutationVariantResult(variant,
            MutationVariantOutcome.Indistinguishable, 5, 1, 4, true, true,
            new EquivalenceAssessment(EquivalenceVerdict.Refused, "code", "cause", "witness", "row", "payload omitted", sample,
                EvidenceKind: EquivalenceEvidenceKind.OperationalLoss,
                Observation: new EquivalenceObservation(EquivalenceOutcomeKind.Rejected, EquivalenceOutcomeKind.Rejected,
                    [new EquivalenceNamedValue("n", "1")], "reject that input with `E.Bad(2)`"))),
            ("ArithmeticSwap", "+ -> -", 1), module);
        Assert.Equal("code", refused.DiagnosticCode);
        Assert.Equal("cause", refused.Cause);
        Assert.Equal("witness", refused.Witness);
        Assert.Equal("row", refused.Row);
        Assert.Equal("payload omitted", refused.RowNote);
        Assert.Equal(DocComparisonEvidence.OperationalLoss, refused.Comparison);
        Assert.Equal(DocMutationOutcomeKind.Rejected, refused.OriginalOutcome);
        Assert.Equal(DocMutationOutcomeKind.Rejected, refused.CandidateOutcome);
        Assert.Equal([new DocMutationInputValue("n", "1")], refused.CandidateInput);
        Assert.Equal("reject that input with `E.Bad(2)`", refused.CandidateOutcomeDisplay);
        Assert.Equal((5, 1, 4, true, true), (refused.OracleRows, refused.DisqualifiedRows, refused.ExecutedRows, refused.SiteReached, refused.InDenominator));
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.JsonSerializer.SerializeToNode(sample), System.Text.Json.JsonSerializer.SerializeToNode(refused.Sampling)));
        Assert.Equal(new[] { "Probe.Evidence.F" }, refused.Owners);
        var uncheckedResult = new MutationVariantResult(variant, MutationVariantOutcome.Indistinguishable, 0, 0, 0, false, true, null);
        Assert.Null(MutationEvidence.Of(uncheckedResult, ("ArithmeticSwap", "+ -> -", 1), module).Equivalence);
        Assert.Throws<ArgumentOutOfRangeException>(() => MutationEvidence.Of(uncheckedResult with
        { EquivalenceAssessment = new EquivalenceAssessment((EquivalenceVerdict)99) }, ("ArithmeticSwap", "+ -> -", 1), module));
    }

    [Fact]
    public void EveryNativeVerdict_HasOneDistinctPersistedVerdictAndExactCounts()
    {
        var native = Enum.GetValues<MutationVariantOutcome>();
        Assert.Equal(9, native.Length);
        var mapping = native.ToDictionary(value => value.ToString(), value => MutationEvidence.Verdict(value).ToString());
        Assert.Equal(new Dictionary<string, string>
        {
            ["DistinguishedByRowFailure"] = "DistinguishedByRowFailure", ["DistinguishedByDefect"] = "DistinguishedByDefect",
            ["DistinguishedByAnalysis"] = "DistinguishedByAnalysis", ["DistinguishedByProof"] = "DistinguishedByProof",
            ["Indistinguishable"] = "Indistinguishable", ["NoIndependentOracle"] = "NoIndependentOracle",
            ["Unassessed"] = "Unassessed", ["EquivalentProved"] = "EquivalentProved", ["EquivalentBySampling"] = "EquivalentBySampling",
        }.OrderBy(pair => pair.Key), mapping.OrderBy(pair => pair.Key));
        var variants = native.Select((value, index) => new DocMutationVariant("M.F", ["M.F"], "ArithmeticSwap", "+ -> -", index + 1,
            MutationEvidence.Verdict(value), null, null, null, null, null, null)).ToArray();
        Assert.Equal(new DocMutationCounts(9, 1, 1, 1, 1, 1, 1, 1, 1, 1), DocMutationCounts.Of(variants));
        Assert.Equal("no variants", DocMutationCounts.Of([]).Summary);
        Assert.Throws<ArgumentOutOfRangeException>(() => MutationEvidence.Verdict((MutationVariantOutcome)99));
    }

    [Fact]
    public void EveryNativeCoverageKind_PreservesItsExactBucket()
    {
        var native = Enum.GetValues<CoverageEvidence>();
        Assert.Equal(6, native.Length);
        Assert.Equal(new[] { "ByExample", "ByProofOnly", "SampledOnly", "UnverifiedOnly", "Dead", "None" },
            native.Select(value => DocEvidenceEntries.Kind(value).ToString()));
        var outcomes = native.Select((value, index) => new DocOutcomeEvidence(1, 1, "If", index,
            DocEvidenceEntries.Kind(value), true, [])).ToArray();
        Assert.Equal(new DocCoverageCounts(1, 1, 1, 1, 1, 1), DocCoverageCounts.Of(outcomes));
        Assert.Throws<ArgumentOutOfRangeException>(() => DocEvidenceEntries.Kind((CoverageEvidence)99));
    }
}
