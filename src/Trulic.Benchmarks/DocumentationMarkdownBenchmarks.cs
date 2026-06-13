using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

/// <summary>
/// Markdown documentation emitter benchmarks: the user-facing <c>compile docs</c>
/// output — Trulic's "always up-to-date documentation from the source" feature.
///
/// <list type="bullet">
///   <item><c>SingleModule</c> mirrors <see cref="DocumentationJsonBenchmarks"/>
///   for the per-module render so the two emitters can be compared.</item>
///   <item><c>ExamplesCorpus</c> is the realistic <c>compile docs</c> Markdown
///   pass: one <see cref="ExternTaintAnalyzer"/> over the whole set, then a
///   per-module render carrying it (so cross-module <c>reachesExtern</c>
///   resolves), exactly as <c>CompileDocsCommand</c> drives it.</item>
///   <item><c>Requirements</c> / <c>TagGovernance</c> are the two aggregate,
///   Markdown-only pages the JSON emitter has no equivalent of — fulfills
///   indexing and tag governance grouped across module boundaries.</item>
/// </list>
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class DocumentationMarkdownBenchmarks
{
    private ModuleDecl _singleModule = null!;
    private IReadOnlyList<ModuleDecl> _fiveModules = null!;
    private IReadOnlyList<ModuleDecl> _exampleModules = null!;
    private ExternTaintAnalyzer _exampleTaint = null!;
    private IReadOnlyList<ModuleDecl> _governanceModules = null!;
    private IReadOnlyList<ModuleDecl> _trackerModules = null!;
    private TrulicProjectConfig _trackerConfig = null!;

    [GlobalSetup]
    public void Setup()
    {
        _singleModule = TrulicParser.Parse(BenchmarkHelpers.GenerateModule("Bench.Doc",
            types: 5, shapes: 3, unions: 2, functions: 5, traits: 1, tags: 2));

        // Five modules, mirroring DocumentationJsonBenchmarks so the Markdown
        // and JSON multi-module renders are directly comparable.
        _fiveModules = BenchmarkHelpers.GenerateModules(5).Select(TrulicParser.Parse).ToList();

        // Resolve examples/ relative to the build output (where the csproj
        // copies it) via AppContext.BaseDirectory rather than the process
        // working directory, matching VerificationRuntimeBenchmarks /
        // LspLiveVerificationBenchmarks and keeping the --smoke gate robust to
        // how the host launches the process.
        _exampleModules = Directory.GetFiles(
                Path.Combine(AppContext.BaseDirectory, "examples"), "*.trulic", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => TrulicParser.Parse(File.ReadAllText(f)))
            .ToList();
        _exampleTaint = ExternTaintAnalyzer.Analyze(_exampleModules);

        // A governance-rich corpus so the Requirements + Tag Governance pages
        // measure real cross-module aggregation. The shipped examples carry
        // tags but no `fulfills`, so EmitRequirements would no-op on them; fail
        // loudly here (the CI smoke gate) if either aggregate page is empty —
        // an empty page would mean the benchmark measures the early-out, not
        // the grouping work it claims to.
        _governanceModules = GovernanceCorpus();
        if (string.IsNullOrWhiteSpace(DocumentationMarkdownEmitter.EmitRequirements(_governanceModules)))
            throw new InvalidOperationException("Governance corpus produced no Requirements page; benchmark would measure the empty early-out.");
        if (string.IsNullOrWhiteSpace(DocumentationMarkdownEmitter.EmitTagGovernance(_governanceModules)))
            throw new InvalidOperationException("Governance corpus produced no Tag Governance page; benchmark would measure the empty early-out.");

        // Tracker-link substitution (#212): TrackerLinkSubstitution.Apply scans
        // every rendered doc string for `PREFIX-id` tokens — but short-circuits
        // when the tracker map is empty, so the Empty-config renders above never
        // exercise the regex. This corpus carries tokens in its rationale/doc
        // comments and a non-empty tracker map so the substitution path is
        // actually measured. Guard that the rendered output contains a
        // substituted link, else the benchmark measures nothing.
        _trackerConfig = new TrulicProjectConfig(
            new Dictionary<string, string>
            {
                ["REQ"] = "https://tracker.example/req/{id}",
                ["GH"] = "https://github.com/trulic/trulic/issues/{id}",
                ["SPEC"] = "https://spec.example/{id}",
            },
            new Dictionary<string, ConfigSeverityOverride>());
        _trackerModules = TrackerCorpus();
        var probe = DocumentationMarkdownEmitter.Emit(_trackerModules[0], _trackerConfig, externTaint: null, out _);
        if (!probe.Contains("](https://", StringComparison.Ordinal))
            throw new InvalidOperationException("Tracker corpus produced no substituted links; benchmark would measure the empty early-out.");
    }

    [Benchmark(Baseline = true, Description = "Markdown: single module")]
    public string SingleModule() => DocumentationMarkdownEmitter.Emit(_singleModule);

    /// <summary>Five-module render (mirrors the JSON 5-module benchmark).</summary>
    [Benchmark(Description = "Markdown: 5 modules")]
    public int MultiModule()
    {
        var total = 0;
        foreach (var module in _fiveModules)
            total += DocumentationMarkdownEmitter.Emit(module).Length;
        return total;
    }

    /// <summary>
    /// The realistic <c>compile docs</c> Markdown loop over the examples corpus:
    /// per-module render with the shared cross-module extern taint.
    /// </summary>
    [Benchmark(Description = "Markdown: examples/ per-module render")]
    public int ExamplesCorpus()
    {
        var total = 0;
        foreach (var module in _exampleModules)
            total += DocumentationMarkdownEmitter.Emit(module, TrulicProjectConfig.Empty, _exampleTaint, out _).Length;
        return total;
    }

    /// <summary>Aggregate Requirements Coverage page (the fulfills index) — Markdown-only.</summary>
    [Benchmark(Description = "Markdown: Requirements page")]
    public string? Requirements() => DocumentationMarkdownEmitter.EmitRequirements(_governanceModules);

    /// <summary>Aggregate Tag Governance page — Markdown-only.</summary>
    [Benchmark(Description = "Markdown: Tag Governance page")]
    public string? TagGovernance() => DocumentationMarkdownEmitter.EmitTagGovernance(_governanceModules);

    /// <summary>
    /// Render with an active tracker map so the per-doc-string
    /// <c>TrackerLinkSubstitution</c> regex scan (#212) is on the measured path.
    /// </summary>
    [Benchmark(Description = "Markdown: tracker-link substitution")]
    public int TrackerSubstitution()
    {
        var total = 0;
        foreach (var module in _trackerModules)
            total += DocumentationMarkdownEmitter.Emit(module, _trackerConfig, externTaint: null, out _).Length;
        return total;
    }

    /// <summary>
    /// Modules whose rationale and doc comments carry tracker tokens (some
    /// mapped, some not) so the substitution regex does real scan-and-replace
    /// work rather than hitting the empty-map early-out.
    /// </summary>
    private static IReadOnlyList<ModuleDecl> TrackerCorpus()
    {
        var modules = new List<ModuleDecl>();
        for (var i = 0; i < 5; i++)
        {
            var source = $$"""
                module Bench.Track{{i}}

                rationale {
                  Implements REQ-{{i}} and GH-{{100 + i}}; see SPEC-{{i}} for context.
                  Also touches REQ-{{i + 1}}, JIRA-{{i}} and TICKET-{{200 + i}} (unmapped).
                }

                /// Computes per REQ-{{i}} and GH-{{300 + i}}; supersedes SPEC-{{i + 1}}.
                pure Compute{{i}}(n: Integer): Integer
                {
                  return n + n;
                }
                """;
            modules.Add(TrulicParser.Parse(source));
        }
        return modules;
    }

    /// <summary>
    /// Several modules sharing tags and fulfilling overlapping requirement ids,
    /// so both aggregate views group across module boundaries rather than
    /// rendering one trivial section.
    /// </summary>
    private static IReadOnlyList<ModuleDecl> GovernanceCorpus()
    {
        var modules = new List<ModuleDecl>();
        for (var i = 0; i < 5; i++)
        {
            var source = $$"""
                module Bench.Gov{{i}}

                tag PII propagates
                tag Secret propagates blocks [Logging]

                shape Record{{i}} {
                  @PII
                  Name: String

                  @Secret
                  Token: String
                }

                pure Handle{{i}}(n: Integer): Integer
                  fulfills("REQ-{{i}}", "SPEC-100")
                  verify "basic" {
                    (1) == 2
                  }
                {
                  return n + n;
                }
                """;
            modules.Add(TrulicParser.Parse(source));
        }
        return modules;
    }
}
