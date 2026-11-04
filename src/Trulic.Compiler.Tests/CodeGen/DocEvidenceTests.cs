using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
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
        var outcomes = Enum.GetValues<DocCoverageKind>().Select((kind, index) => new DocOutcomeEvidence(1, 1, "If", index,
            kind, kind != DocCoverageKind.None, [new("Probe.Evidence.Identity", "identity_0", "row")])).ToArray();
        var variants = Enum.GetValues<DocMutationVerdict>().Select((verdict, index) => new DocMutationVariant("Probe.Evidence.Identity",
            ["Probe.Evidence.Identity"], "ArithmeticSwap", "+ -> -", index + 1, verdict, null, null, null, null, null, null)).ToArray();
        var owner = new DocOwnerEvidence(1, DocCoverageCounts.Of(outcomes), DocMutationCounts.Of(variants), outcomes, variants);
        var evidence = new DocEvidenceReport(new Dictionary<string, DocOwnerEvidence> { ["Probe.Evidence.Identity"] = owner },
            new Dictionary<string, DocOwnerEvidence> { [module.Name] = owner });
        var json = DocumentationJsonEmitter.Emit([module], analysis, evidence: evidence);
        DocArtifactSchemaTests.AssertConformsToSchema(json);
        using var parsed = JsonDocument.Parse(json);
        var rendered = parsed.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners")[0].GetProperty("evidence");
        Assert.Equal(new[] { "ByExample", "ByProofOnly", "SampledOnly", "UnverifiedOnly", "Dead", "None" },
            rendered.GetProperty("outcomes").EnumerateArray().Select(item => item.GetProperty("evidence").GetString()));
        Assert.Equal(9, rendered.GetProperty("variants").GetArrayLength());
        Assert.Equal(new[] { 9, 1, 1, 1, 1, 1, 1, 1, 1, 1 }, rendered.GetProperty("mutation").EnumerateObject().Select(item => item.Value.GetInt32()));
        var markdown = DocumentationMarkdownEmitter.Emit(module, null, null, out var diagnostics, evidence: evidence);
        Assert.Empty(diagnostics);
        Assert.DoesNotContain("**Obligations:**", markdown, StringComparison.Ordinal);
        Assert.Equal(1, owner.PlainWithoutEvidence);
        Assert.Contains("1 without evidence (1 plain; no row owed)", markdown, StringComparison.Ordinal);
        Assert.Equal(2, markdown.Split("**Evidence:**", StringSplitOptions.None).Length - 1);
        Assert.Equal(2, markdown.Split("**Mutation:**", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("%", markdown, StringComparison.Ordinal);
        Assert.Contains("**Totals:** " + owner.Summary, markdown, StringComparison.Ordinal);
        Assert.NotEqual(json, DocumentationJsonEmitter.Emit([module], analysis, evidence: evidence with
        { Owners = new Dictionary<string, DocOwnerEvidence> { ["Probe.Evidence.Identity"] = owner with { Coverage = new(2, 0, 1, 1, 1, 1) } } }));
        Assert.NotEqual(markdown, DocumentationMarkdownEmitter.Emit(module, null, null, out _, evidence: evidence with
        { Owners = new Dictionary<string, DocOwnerEvidence> { ["Probe.Evidence.Identity"] = owner with { Mutation = DocMutationCounts.Of([]), Variants = [] } } }));
    }
}
