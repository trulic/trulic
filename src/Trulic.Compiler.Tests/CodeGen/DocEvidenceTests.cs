using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class DocEvidenceTests
{
    [Fact]
    public void TypedEvidence_RendersAllKindsAndFullVariants_AndConformsToSchema()
    {
        var module = TrulicParser.Parse("module Probe.Evidence pure Identity(n: Integer): Integer verify \"identity\" { (1) == 1 } { return n; }");
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics);
        var outcomes = Enum.GetValues<DocCoverageKind>().Select((kind, index) => new DocOutcomeEvidence(new DocOutcomeId("M.F", 1, 1, BranchSiteKind.If, index),
            kind, kind != DocCoverageKind.None, [new("Probe.Evidence.Identity", "identity_0", DocEvidenceReferenceKind.Row)])).ToArray();
        var variants = Enum.GetValues<DocMutationVerdict>().Select((verdict, index) => new DocMutationVariant("Probe.Evidence.Identity",
            ["Probe.Evidence.Identity"], "ArithmeticSwap", "+ -> -", index + 1, verdict, null, null, null, null, null, null)).ToArray();
        var owner = new DocOwnerEvidence(1, DocCoverageCounts.Of(outcomes), DocMutationCounts.Of(variants), outcomes, variants);
        var evidence = new DocEvidenceReport(new Dictionary<string, DocOwnerEvidence> { ["Probe.Evidence.Identity"] = owner },
            new Dictionary<string, DocOwnerEvidence> { [module.Name] = owner });
        var json = DocRender.Json([module], analysis, evidence: evidence);
        DocArtifactSchemaTests.AssertConformsToSchema(json);
        using var parsed = JsonDocument.Parse(json);
        var rendered = parsed.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners")[0].GetProperty("evidence");
        Assert.Equal(new[] { "ByExample", "ByProofOnly", "SampledOnly", "UnverifiedOnly", "Dead", "None" },
            rendered.GetProperty("outcomes").EnumerateArray().Select(item => item.GetProperty("evidence").GetString()));
        Assert.Equal(9, rendered.GetProperty("variants").GetArrayLength());
        Assert.Equal(new[] { 9, 1, 1, 1, 1, 1, 1, 1, 1, 1 }, rendered.GetProperty("mutation").EnumerateObject().Select(item => item.Value.GetInt32()));
        var markdown = DocRender.Markdown(module, null, out var diagnostics, evidence: evidence);
        Assert.Empty(diagnostics);
        Assert.DoesNotContain("**Obligations:**", markdown, StringComparison.Ordinal);
        Assert.Equal(1, owner.PlainWithoutEvidence);
        Assert.Contains("1 without evidence (1 plain; no row owed)", markdown, StringComparison.Ordinal);
        Assert.Equal(2, markdown.Split("**Evidence:**", StringSplitOptions.None).Length - 1);
        Assert.Equal(2, markdown.Split("**Mutation:**", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("%", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("**Totals:**", markdown, StringComparison.Ordinal);
        Assert.NotEqual(json, DocRender.Json([module], analysis, evidence: evidence with
        { Owners = new Dictionary<string, DocOwnerEvidence> { ["Probe.Evidence.Identity"] = owner with { Coverage = new(2, 0, 1, 1, 1, 1) } } }));
        Assert.NotEqual(markdown, DocRender.Markdown(module, null, out _, evidence: evidence with
        { Owners = new Dictionary<string, DocOwnerEvidence> { ["Probe.Evidence.Identity"] = owner with { Mutation = DocMutationCounts.Of([]), Variants = [] } } }));
    }

    /// <summary>Each coverage kind alone, then the states a line can hold:
    /// no outcome, a mix, only adverse buckets, and a plain outcome.</summary>
    [Theory]
    [InlineData("ByExample", "1 outcomes · 1 by rows · CC 2")]
    [InlineData("ByProofOnly", "1 outcomes · 1 by proof · CC 2")]
    [InlineData("SampledOnly", "1 outcomes · 1 sampled · CC 2")]
    [InlineData("UnverifiedOnly", "1 outcomes · 1 unverified · CC 2")]
    [InlineData("Dead", "1 outcomes · 1 dead · CC 2")]
    [InlineData("None", "1 outcomes · 1 without evidence · CC 2")]
    [InlineData("", "no decision · CC 2")]
    [InlineData("ByExample,ByExample,ByProofOnly,SampledOnly", "4 outcomes · 2 by rows · 1 by proof · 1 sampled · CC 2")]
    [InlineData("UnverifiedOnly,Dead,Dead,None", "4 outcomes · 1 unverified · 2 dead · 1 without evidence · CC 2")]
    [InlineData("ByExample,plain", "2 outcomes · 1 by rows · 1 without evidence (1 plain; no row owed) · CC 2")]
    public void TheCoverageLine_NamesOnlyTheBucketsThatHoldAnOutcome(string kinds, string expected)
    {
        Assert.Equal(6, Enum.GetValues<DocCoverageKind>().Length);
        var outcomes = kinds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select((kind, index) => kind == "plain"
            ? new DocOutcomeEvidence(new DocOutcomeId("M.F", 1, 1, BranchSiteKind.If, index), DocCoverageKind.None, false, [])
            : new DocOutcomeEvidence(new DocOutcomeId("M.F", 1, 1, BranchSiteKind.If, index), Enum.Parse<DocCoverageKind>(kind), true, [])).ToArray();
        var owner = new DocOwnerEvidence(2, DocCoverageCounts.Of(outcomes), null, outcomes, null);
        Assert.Equal(expected, owner.CoverageSummary);
        Assert.Equal(expected + "; mutation: not measured", owner.Summary);
    }

    /// <summary>Each verdict alone, no variant, and a mix: a count of zero
    /// prints nothing, and <c>docs.json</c> keeps every counter.</summary>
    [Theory]
    [InlineData("DistinguishedByRowFailure", "1 variants · 1 by rows")]
    [InlineData("DistinguishedByDefect", "1 variants · 1 by defect")]
    [InlineData("DistinguishedByAnalysis", "1 variants · 1 by analysis")]
    [InlineData("DistinguishedByProof", "1 variants · 1 by proof")]
    [InlineData("EquivalentProved", "1 variants · 1 equivalent (Z3)")]
    [InlineData("EquivalentBySampling", "1 variants · 1 equivalent (Sampled)")]
    [InlineData("Indistinguishable", "1 variants · 1 survivors")]
    [InlineData("NoIndependentOracle", "1 variants · 1 no independent oracle")]
    [InlineData("Unassessed", "1 variants · 1 unassessed")]
    [InlineData("", "no variants")]
    [InlineData("DistinguishedByRowFailure,DistinguishedByAnalysis,DistinguishedByAnalysis,Indistinguishable", "4 variants · 1 by rows · 2 by analysis · 1 survivors")]
    public void TheMutationLine_NamesOnlyTheVerdictsThatHoldAVariant(string verdicts, string expected)
    {
        Assert.Equal(9, Enum.GetValues<DocMutationVerdict>().Length);
        var variants = verdicts.Split(',', StringSplitOptions.RemoveEmptyEntries).Select((verdict, index) => new DocMutationVariant(
            "Probe.Evidence.Identity", ["Probe.Evidence.Identity"], "ArithmeticSwap", "+ -> -", index + 1,
            Enum.Parse<DocMutationVerdict>(verdict), null, null, null, null, null, null)).ToArray();
        var counts = DocMutationCounts.Of(variants);
        Assert.Equal(expected, counts.Summary);
        var json = JsonSerializer.SerializeToElement(counts, DocEvidenceReport.JsonOptions);
        Assert.Equal(new[] { "variants", "byRow", "byDefect", "byAnalysis", "byProof", "equivalentZ3", "equivalentSampled", "survivors", "noIndependentOracle", "unassessed" },
            json.EnumerateObject().Select(property => property.Name));
        Assert.Equal(variants.Length, json.GetProperty("variants").GetInt32());
    }
}
