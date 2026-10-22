using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// End-to-end coverage for the living documentation pipeline:
/// source -> Lexer -> Parser -> SemanticAnalyzer -> DocumentationJsonEmitter / DocumentationMarkdownEmitter.
///
/// These tests specifically close the "parsed but silently dropped" class of bugs
/// tracked in #159 (field-level docs), #160 (union variant docs), and #161 (traits).
/// </summary>
public class DocumentationGenerationTests
{
    private static readonly string ExamplesDir =
        Path.Combine(AppContext.BaseDirectory, "examples");

    private static readonly string StdlibDir =
        Path.Combine(AppContext.BaseDirectory, "stdlib");

    private static ModuleDecl Load(string dir, string name) =>
        TrulicParser.Parse(File.ReadAllText(Path.Combine(dir, name)));

    private static IEnumerable<ModuleDecl> LoadAll(string dir) =>
        Directory.EnumerateFiles(dir, "*.trulic", SearchOption.AllDirectories)
            // Ordinal sort: filesystem order is platform-dependent, and downstream
            // artifacts (JSON, Markdown) depend on module ordering.
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => TrulicParser.Parse(File.ReadAllText(path)));

    // =========================================================================
    // Full pipeline: JSON and Markdown over every example and stdlib file
    // =========================================================================

    [Fact]
    public void AllExamples_EmitJson_WithoutAnalysisErrors()
    {
        var modules = LoadAll(ExamplesDir).ToList();
        var result = SemanticAnalyzer.Analyze(modules);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        var json = DocumentationJsonEmitter.Emit(modules, result);
        Assert.False(string.IsNullOrWhiteSpace(json));

        // Validate it parses as JSON and has the expected top-level shape.
        var doc = JsonDocument.Parse(json);
        Assert.Equal("0.23", doc.RootElement.GetProperty("version").GetString());
        Assert.True(doc.RootElement.GetProperty("modules").GetArrayLength() > 0);
    }

    [Fact]
    public void AllStdlib_EmitJson_WithoutAnalysisErrors()
    {
        var modules = LoadAll(StdlibDir).ToList();
        var result = SemanticAnalyzer.Analyze(modules);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        var json = DocumentationJsonEmitter.Emit(modules, result);
        var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("modules").GetArrayLength() > 0);
    }

    [Fact]
    public void AllExamples_EmitMarkdown_NonEmpty()
    {
        var modules = LoadAll(ExamplesDir).ToList();
        var result = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        foreach (var module in modules)
        {
            var md = DocumentationMarkdownEmitter.Emit(module);
            Assert.False(string.IsNullOrWhiteSpace(md));
            var expectedHeader = module.IsExtern
                ? $"# Extern module: {module.Name}"
                : $"# Module: {module.Name}";
            Assert.Contains(expectedHeader, md);
        }
    }

    // =========================================================================
    // Committed-snapshot guard for docs/generated/
    //
    // The repo commits the rendered docs under docs/generated/ as a working
    // demonstration of the pipeline. These tests catch drift when either:
    //   (a) a source of the system changed without regenerating the docs, or
    //   (b) an emitter change altered the output shape.
    // On failure the test prints the regen command so the fix is obvious.
    // =========================================================================

    [Fact]
    public void SystemGeneratedDocs_MatchEmitterOutput()
    {
        // The repository is one system (#922): every source the root
        // trulic.json holds renders into docs/generated, exactly as a bare
        // `trulic compile` does. The config, the analysis and the verification
        // run follow the CLI's path, so the freshness check keeps mirroring it
        // when config affects doc output (namespace_prefix, tracker links).
        var system = TrulicRoot.Find(RepoRoot());
        Assert.True(system is { HasErrors: false }, "the repository root trulic.json does not load");
        var config = system!.Config;
        var generatedDir = Path.Combine(system.Directory, "docs", "generated");

        var parsed = system.Sources.Select(path => TrulicParser.Parse(File.ReadAllText(path))).ToList();
        var result = SemanticAnalyzer.Analyze(parsed, config, system.Sources, system.Directory);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        var modules = result.Modules.ToList();

        // Living docs carry per-claim verification status by default (#407), so
        // the freshness check runs the verifier and threads the status map in —
        // the same path `trulic compile` takes — to match the committed artifacts.
        var run = VerifyRunner.RunFiles(system.Sources, cacheRoot: null, config: config, configDirectory: system.Directory);
        var status = DocClaimStatusMap.Build(modules, run.Results, run.SkippedClaims);
        var externTaint = ExternTaintAnalyzer.Analyze(modules);

        // docs.json, as `trulic compile` writes it.
        var freshJson = NormalizeLineEndings(
            DocumentationJsonEmitter.Emit(modules, result, config: config, verificationStatus: status));
        var committedJsonPath = Path.Combine(generatedDir, "docs.json");
        var committedJson = NormalizeLineEndings(File.ReadAllText(committedJsonPath));
        AssertEqualWithRegenHint(committedJson, freshJson, committedJsonPath);

        // Per-module Markdown.
        foreach (var module in modules)
        {
            var committedMdPath = Path.Combine(generatedDir, $"{module.Name}.md");
            Assert.True(
                File.Exists(committedMdPath),
                $"Missing committed Markdown for module '{module.Name}': {committedMdPath}. " +
                $"Regenerate with: {RegenerationCommand}");

            // Pass the full module set (as the CLI does) so injected error
            // variants originating in another module render identically to the
            // committed artifact.
            var freshMd = NormalizeLineEndings(
                DocumentationMarkdownEmitter.Emit(module, config, externTaint, out _, status, modules));
            var committedMd = NormalizeLineEndings(File.ReadAllText(committedMdPath));
            AssertEqualWithRegenHint(committedMd, freshMd, committedMdPath);
        }

        // The two derived views. A view the emitter returns null for must not
        // be committed either.
        var requirements = DocumentationMarkdownEmitter.EmitRequirements(modules, config);
        var governance = DocumentationMarkdownEmitter.EmitTagGovernance(modules);
        AssertDerivedViewIsFresh(requirements, Path.Combine(generatedDir, "REQUIREMENTS.md"));
        AssertDerivedViewIsFresh(governance, Path.Combine(generatedDir, "GOVERNANCE.md"));

        // The index page (#787). Without this the committed README.md drifts
        // silently until the docs-drift CI job diffs the directories, which is
        // one round trip later than this test would have caught it.
        var committedIndexPath = Path.Combine(generatedDir, "README.md");
        var freshIndex = NormalizeLineEndings(DocumentationMarkdownEmitter.EmitIndex(
            modules,
            hasRequirements: requirements is not null,
            hasGovernance: governance is not null,
            moduleStatus: DocClaimStatusMap.BuildModuleRollup(modules, run.Results),
            config: config));
        var committedIndex = NormalizeLineEndings(File.ReadAllText(committedIndexPath));
        AssertEqualWithRegenHint(committedIndex, freshIndex, committedIndexPath);

        // A build replaces the folder whole, so it holds exactly what one
        // build writes and nothing else.
        var expected = modules.Select(m => m.Name + ".md")
            .Append("docs.json")
            .Append("README.md")
            .Concat(requirements is null ? [] : ["REQUIREMENTS.md"])
            .Concat(governance is null ? [] : ["GOVERNANCE.md"])
            .Order(StringComparer.Ordinal);
        var committed = Directory.GetFileSystemEntries(generatedDir)
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal);
        Assert.Equal(expected, committed);
    }

    private const string RegenerationCommand =
        "dotnet run --project src/Trulic.Cli -- compile";

    private static void AssertDerivedViewIsFresh(
        string? fresh,
        string committedPath)
    {
        if (fresh is null)
        {
            Assert.False(
                File.Exists(committedPath),
                $"{committedPath} is committed, but the emitter no longer produces it. Delete it or regenerate.");
            return;
        }

        Assert.True(File.Exists(committedPath), $"Missing committed derived view: {committedPath}.");
        AssertEqualWithRegenHint(
            NormalizeLineEndings(File.ReadAllText(committedPath)),
            NormalizeLineEndings(fresh),
            committedPath);
    }

    private static void AssertEqualWithRegenHint(
        string committed,
        string fresh,
        string committedPath)
    {
        if (committed == fresh) return;

        Assert.Fail(
            $"Generated documentation drift in {committedPath}: " +
            "the committed file no longer matches what the emitter produces from current source. " +
            "Regenerate with:\n\n" +
            $"  {RegenerationCommand}\n\n" +
            "Then commit the diff. See docs/generated/README.md.");
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src"))
                && Directory.Exists(Path.Combine(dir.FullName, "docs")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate repo root (a directory containing both 'src' and 'docs').");
    }

    // =========================================================================
    // Regression tests for #159/#160/#161
    // =========================================================================

    [Fact]
    public void Core_BillableTrait_SurfacesInJson()
    {
        var module = Load(ExamplesDir, "Core.trulic");
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocumentationJsonEmitter.Emit([module], result);

        var doc = JsonDocument.Parse(json);
        var traits = doc.RootElement.GetProperty("modules")[0].GetProperty("traits");

        Assert.Equal(1, traits.GetArrayLength());
        var billable = traits[0];
        Assert.Equal("Billable", billable.GetProperty("name").GetString());

        // The `///` doc comment on Billable in examples/Core.trulic must round-trip.
        Assert.True(billable.TryGetProperty("docs", out var docs), "Billable trait should carry its doc comment into the JSON artifact");
        Assert.Contains("monetary total", docs.GetString());
    }

    [Fact]
    public void Core_OrderEntity_DeclaresBillableTraitRef()
    {
        var modules = new[] { Load(ExamplesDir, "Shared.trulic"), Load(ExamplesDir, "Core.trulic") };
        var result = SemanticAnalyzer.Analyze(modules);
        var json = DocumentationJsonEmitter.Emit(modules, result);

        var doc = JsonDocument.Parse(json);
        var coreModule = doc.RootElement.GetProperty("modules").EnumerateArray()
            .First(m => m.GetProperty("name").GetString() == "Examples.Core");
        var order = coreModule.GetProperty("entities").EnumerateArray()
            .First(e => e.GetProperty("name").GetString() == "Order");

        Assert.True(order.TryGetProperty("traits", out var traits));
        Assert.Contains(traits.EnumerateArray(), t => t.GetString() == "Billable");
    }

    [Fact]
    public void FieldLevelDocs_SurviveJsonRoundTrip()
    {
        const string source = """
            module Test.FieldE2E

            shape Order {
              /// Globally unique identifier
              Id: Uuid
              /// Customer-facing email
              Email: String
            }
            """;

        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocumentationJsonEmitter.Emit([module], result);

        var doc = JsonDocument.Parse(json);
        var fields = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("fields");

        Assert.Equal("Globally unique identifier", fields[0].GetProperty("docs").GetString());
        Assert.Equal("Customer-facing email", fields[1].GetProperty("docs").GetString());
    }

    [Fact]
    public void UnionVariantDocs_SurviveJsonRoundTrip()
    {
        const string source = """
            module Test.VariantE2E

            union OrderStatus {
              /// Customer is still editing
              Draft
              /// Order has been confirmed
              Confirmed
            }
            """;

        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocumentationJsonEmitter.Emit([module], result);

        var doc = JsonDocument.Parse(json);
        var variants = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("unions")[0].GetProperty("variants");

        Assert.Equal("Customer is still editing", variants[0].GetProperty("docs").GetString());
        Assert.Equal("Order has been confirmed", variants[1].GetProperty("docs").GetString());
    }

    [Fact]
    public void MarkdownOutput_Matches_AllExpectedSections()
    {
        const string source = """
            module Test.AllSections

            rationale {
              End-to-end coverage of every documented section.
            }

            tag Internal propagates

            /// Anything priceable.
            trait Billable {
              Total: Decimal
            }

            /// Possible states.
            union Status {
              /// Starting state
              Draft
              Final
            }

            error SampleError {
              /// Bad input
              Invalid(Reason: String)
            }

            /// A line item in the cart.
            shape LineItem {
              /// SKU
              Sku: String
              Qty: Integer
            }

            /// Compute final price.
            pure FinalPrice(qty: Integer, unit: Integer): Integer
              verify "double-check" { (2, 10) == 20 }
            {
              return qty * unit;
            }
            """;
        var module = TrulicParser.Parse(source);
        var md = DocumentationMarkdownEmitter.Emit(module);

        Assert.Contains("## Rationale", md);
        Assert.Contains("## Tags", md);
        Assert.Contains("## Traits", md);
        Assert.Contains("## Unions", md);
        Assert.Contains("## Errors", md);
        Assert.Contains("## Shapes", md);
        Assert.Contains("## Functions", md);

        // Every visible doc string must show up somewhere.
        Assert.Contains("Anything priceable.", md);
        Assert.Contains("Possible states.", md);
        Assert.Contains("A line item in the cart.", md);
        Assert.Contains("Compute final price.", md);
        Assert.Contains("Starting state", md);
        Assert.Contains("SKU", md);
        Assert.Contains("Bad input", md);
        Assert.Contains("double-check", md);
    }

    // =========================================================================
    // #178 — projections in examples/EventsAndProjections.trulic
    // =========================================================================

    [Fact]
    public void Core_CustomerDashboardProjection_SurfacesInJsonAndMarkdown()
    {
        var shared = Load(ExamplesDir, "Shared.trulic");
        var events = Load(ExamplesDir, "EventsAndProjections.trulic");
        var modules = new[] { shared, events };
        var result = SemanticAnalyzer.Analyze(modules);

        // JSON: projections array is non-empty and names the handlers.
        var json = DocumentationJsonEmitter.Emit(modules, result);
        var doc = JsonDocument.Parse(json);
        var eventsModule = doc.RootElement.GetProperty("modules").EnumerateArray()
            .First(m => m.GetProperty("name").GetString() == "Examples.EventsAndProjections");
        var projections = eventsModule.GetProperty("projections");
        Assert.Equal(2, projections.GetArrayLength());
        var dashboard = projections[0];
        Assert.Equal("CustomerDashboard", dashboard.GetProperty("name").GetString());
        Assert.Equal("OrderEvent", dashboard.GetProperty("handles").GetString());
        var handlers = dashboard.GetProperty("handlers");
        Assert.Equal(3, handlers.GetArrayLength());
        // #370: a total projection carries no `rejects` key at all.
        Assert.False(dashboard.TryGetProperty("rejects", out _));

        // #370: the rejecting projection surfaces its declared error channel.
        var ledger = projections[1];
        Assert.Equal("PaymentLedger", ledger.GetProperty("name").GetString());
        Assert.Equal("LedgerError", ledger.GetProperty("rejects").GetString());

        // Markdown: rendered section with the handler table.
        var md = DocumentationMarkdownEmitter.Emit(events);
        Assert.Contains("## Projections", md);
        Assert.Contains("### `CustomerDashboard`", md);
        Assert.Contains("Handles: `OrderEvent`", md);
        Assert.Contains("| `OrderSubmitted` |", md);
        Assert.Contains("| `PaymentCaptured` |", md);
        Assert.Contains("| `InventoryReserved` |", md);
        Assert.Contains(
            "Rejects: `LedgerError` — the fold yields `Result<PaymentLedger, LedgerError>` "
            + "and replay stops at the first rejection.",
            md);
    }

    // =========================================================================
    // #180 — type alias constraints rendered with real expressions
    // =========================================================================

    [Fact]
    public void Shared_Money_ConstraintsVisibleInBothJsonAndMarkdown()
    {
        var shared = Load(ExamplesDir, "Shared.trulic");
        var result = SemanticAnalyzer.Analyze([shared]);

        var json = DocumentationJsonEmitter.Emit([shared], result);
        var doc = JsonDocument.Parse(json);
        var money = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("types").EnumerateArray()
            .First(t => t.GetProperty("name").GetString() == "Money");
        var checks = money.GetProperty("checks");
        Assert.Equal(1, checks.GetArrayLength());
        Assert.Contains("value", checks[0].GetProperty("condition").GetString());
        Assert.Contains("InvalidMoney", checks[0].GetProperty("rejects").GetString());

        var md = DocumentationMarkdownEmitter.Emit(shared);
        Assert.Contains("### `Money`", md);
        Assert.Contains("**Constraints:**", md);
        Assert.Contains("rejects `InvalidMoney", md);
    }

    // =========================================================================
    // #179 — function rejects + capabilities visible for contextual functions
    // =========================================================================

    [Fact]
    public void SubmitOrder_RejectsAndCapabilities_RoundTrip()
    {
        var shared = Load(ExamplesDir, "Shared.trulic");
        var events = Load(ExamplesDir, "EventsAndProjections.trulic");
        var result = SemanticAnalyzer.Analyze(new[] { shared, events });

        var json = DocumentationJsonEmitter.Emit(new[] { shared, events }, result);
        var doc = JsonDocument.Parse(json);
        var eventsModule = doc.RootElement.GetProperty("modules").EnumerateArray()
            .First(m => m.GetProperty("name").GetString() == "Examples.EventsAndProjections");
        var submit = eventsModule.GetProperty("functions").EnumerateArray()
            .First(f => f.GetProperty("name").GetString() == "SubmitOrder");

        Assert.Equal("contextual", submit.GetProperty("kind").GetString());
        Assert.Equal("OrderError", submit.GetProperty("rejects").GetString());
        var capabilities = submit.GetProperty("capabilities");
        Assert.Equal(1, capabilities.GetArrayLength());
        Assert.Equal("Moment", capabilities[0].GetString());

        // params array is populated
        var parameters = submit.GetProperty("params");
        Assert.Equal(1, parameters.GetArrayLength());
        Assert.Equal("order", parameters[0].GetProperty("name").GetString());
    }
}
