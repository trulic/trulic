using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

/// <summary>
/// Full documentation pipeline benchmarks covering the offline HTML reader guide,
/// OpenAPI parse-error schema, glossary, events/flows, decision log, and
/// <see cref="DocSystemBuilder.Build"/> over the real 20-module <c>examples/</c> corpus.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class DocumentationFullBenchmarks
{
    private ParsedModule[] _exampleModules = null!;
    private AnalysisResult _exampleAnalysis = null!;
    private DocSystem _exampleDocs = null!;
    private List<HtmlDocPage> _exampleHtmlPages = null!;
    private string _badgeMark = null!;
    private DocSystem _decisionDocs = null!;

    [GlobalSetup]
    public void Setup()
    {
        _exampleModules = Directory.GetFiles(
                Path.Combine(AppContext.BaseDirectory, "examples"), "*.trulic", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => TrulicParser.Parse(File.ReadAllText(f)))
            .ToArray();
        _exampleAnalysis = SemanticAnalyzer.Analyze(_exampleModules);
        _exampleDocs = DocSystemBuilder.Build(_exampleModules, _exampleAnalysis).System;

        _badgeMark = DocumentationHtmlEmitter.NewBadgeMark();
        var glossary = DocumentationMarkdownEmitter.EmitGlossary(_exampleDocs);
        var requirements = DocumentationMarkdownEmitter.EmitRequirements(_exampleDocs);
        var events = DocumentationMarkdownEmitter.EmitEvents(_exampleDocs);
        var flows = DocumentationMarkdownEmitter.EmitFlows(_exampleDocs);
        var governance = DocumentationMarkdownEmitter.EmitTagGovernance(_exampleDocs);
        var index = DocumentationMarkdownEmitter.IndexPage(
            _exampleDocs,
            hasRequirements: requirements is not null,
            hasGovernance: governance is not null,
            _badgeMark,
            hasJson: true);

        _exampleHtmlPages = [index, .. DocumentationMarkdownEmitter.ModulePages(_exampleDocs, _badgeMark)];
        if (glossary is not null) _exampleHtmlPages.Add(new HtmlDocPage("glossary", "Glossary", glossary, null));
        if (requirements is not null) _exampleHtmlPages.Add(new HtmlDocPage("requirements", "Requirements", requirements, null));
        if (events is not null) _exampleHtmlPages.Add(new HtmlDocPage("event-flow", "Event flow", events, null));
        if (flows is not null) _exampleHtmlPages.Add(new HtmlDocPage("flows", "Flows", flows, null));
        if (governance is not null) _exampleHtmlPages.Add(new HtmlDocPage("governance", "Tag governance", governance, null));

        if (string.IsNullOrWhiteSpace(glossary))
            throw new InvalidOperationException("examples/ corpus produced an empty glossary.");
        var openApi = DocumentationOpenApiEmitter.Emit(_exampleDocs);
        if (!openApi.Contains("\"openapi\"", StringComparison.Ordinal))
            throw new InvalidOperationException("examples/ corpus produced an invalid OpenAPI document.");
        var html = DocumentationHtmlEmitter.Emit(_exampleDocs, _exampleHtmlPages, "", _badgeMark, hasJson: true);
        if (!html.Contains("<!DOCTYPE html>", StringComparison.Ordinal))
            throw new InvalidOperationException("examples/ corpus produced an invalid HTML guide.");

        var decisionModules = DecisionReviewBenchmarks.BuildDecisionCorpus(moduleCount: 5, decisionsPerModule: 4);
        var decisionAnalysis = SemanticAnalyzer.Analyze(decisionModules);
        _decisionDocs = DocSystemBuilder.Build(decisionModules, decisionAnalysis).System;
        if (string.IsNullOrWhiteSpace(DocumentationMarkdownEmitter.EmitDecisions(_decisionDocs)))
            throw new InvalidOperationException("Decision corpus produced an empty decision log.");
    }

    [Benchmark(Baseline = true, Description = "DocModel: examples/ (20 modules)")]
    public DocSystem DocModel_ExamplesCorpus() =>
        DocSystemBuilder.Build(_exampleModules, _exampleAnalysis).System;

    [Benchmark(Description = "HTML guide: examples/ (20 modules, offline index.html)")]
    public string HtmlGuide_ExamplesCorpus() =>
        DocumentationHtmlEmitter.Emit(_exampleDocs, _exampleHtmlPages, "", _badgeMark, hasJson: true);

    [Benchmark(Description = "OpenAPI parse-error schema: examples/")]
    public string OpenApi_ExamplesCorpus() =>
        DocumentationOpenApiEmitter.Emit(_exampleDocs);

    [Benchmark(Description = "Glossary Markdown: examples/")]
    public string? Glossary_ExamplesCorpus() =>
        DocumentationMarkdownEmitter.EmitGlossary(_exampleDocs);

    [Benchmark(Description = "Events + Flows Markdown: examples/")]
    public int EventsAndFlows_ExamplesCorpus() =>
        (DocumentationMarkdownEmitter.EmitEvents(_exampleDocs)?.Length ?? 0)
        + (DocumentationMarkdownEmitter.EmitFlows(_exampleDocs)?.Length ?? 0);

    [Benchmark(Description = "Decision log Markdown: 20 decisions")]
    public string? DecisionsLog_20Decisions() =>
        DocumentationMarkdownEmitter.EmitDecisions(_decisionDocs);
}
