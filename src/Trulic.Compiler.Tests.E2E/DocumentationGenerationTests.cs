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
        Assert.Equal("0.21", doc.RootElement.GetProperty("version").GetString());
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
    //   (a) a stdlib/example source changed without regenerating the docs, or
    //   (b) an emitter change altered the output shape.
    // On failure the test prints the regen command so the fix is obvious.
    // =========================================================================

    [Fact]
    public void StdlibGeneratedDocs_MatchEmitterOutput()
    {
        AssertGeneratedDocsAreFresh(
            sourceDir: Path.Combine(RepoRoot(), "stdlib"),
            generatedDir: Path.Combine(RepoRoot(), "docs", "generated", "stdlib"),
            regenInputArg: "./stdlib",
            regenOutputArg: "./docs/generated/stdlib");
    }

    [Fact]
    public void ExamplesGeneratedDocs_MatchEmitterOutput()
    {
        AssertGeneratedDocsAreFresh(
            sourceDir: Path.Combine(RepoRoot(), "examples"),
            generatedDir: Path.Combine(RepoRoot(), "docs", "generated", "examples"),
            regenInputArg: "./examples",
            regenOutputArg: "./docs/generated/examples");
    }

    private static void AssertGeneratedDocsAreFresh(
        string sourceDir,
        string generatedDir,
        string regenInputArg,
        string regenOutputArg)
    {
        // Discover trulic.json exactly as `compile docs` does (walking up from
        // the source dir to the repo root) and thread it through analysis,
        // verification, and both emitters. Without this the freshness check
        // would stop mirroring the CLI the moment config affects doc output
        // (e.g. namespace_prefix/emitNamespace, tracker substitution).
        var (config, _) = TrulicProjectConfigLoader.Discover(sourceDir);

        var modules = LoadAll(sourceDir).ToList();
        var result = SemanticAnalyzer.Analyze(modules, config);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        // Living docs carry per-claim verification status by default (#407), so
        // the freshness check runs the verifier and threads the status map in —
        // the same path `compile docs` takes — to match the committed artifacts.
        var run = VerifyRunner.Run(sourceDir, cacheRoot: null, config: config);
        var status = DocClaimStatusMap.Build(modules, run.Results);
        var externTaint = ExternTaintAnalyzer.Analyze(modules);

        // docs.json — emitted with omitTimestamp=true to match --deterministic.
        var freshJson = NormalizeLineEndings(
            DocumentationJsonEmitter.Emit(modules, result, omitTimestamp: true, config: config, verificationStatus: status));
        var committedJsonPath = Path.Combine(generatedDir, "docs.json");
        var committedJson = NormalizeLineEndings(File.ReadAllText(committedJsonPath));
        AssertEqualWithRegenHint(committedJson, freshJson, committedJsonPath, regenInputArg, regenOutputArg);

        // Per-module Markdown.
        foreach (var module in modules)
        {
            var committedMdPath = Path.Combine(generatedDir, $"{module.Name}.md");
            Assert.True(
                File.Exists(committedMdPath),
                $"Missing committed Markdown for module '{module.Name}': {committedMdPath}. " +
                $"Regenerate with: dotnet run --project src/Trulic.Cli -- compile docs --input {regenInputArg} --output {regenOutputArg} --deterministic --include-mermaid");

            // Pass the full module set (as the CLI does) so injected error
            // variants originating in another module render identically to the
            // committed artifact.
            var freshMd = NormalizeLineEndings(
                DocumentationMarkdownEmitter.Emit(module, config, externTaint, out _, status, modules));
            var committedMd = NormalizeLineEndings(File.ReadAllText(committedMdPath));
            AssertEqualWithRegenHint(committedMd, freshMd, committedMdPath, regenInputArg, regenOutputArg);
        }

        // The two derived views. A view the emitter returns null for must not
        // be committed either.
        var requirements = DocumentationMarkdownEmitter.EmitRequirements(modules, config);
        var governance = DocumentationMarkdownEmitter.EmitTagGovernance(modules);
        AssertDerivedViewIsFresh(requirements, Path.Combine(generatedDir, "REQUIREMENTS.md"), regenInputArg, regenOutputArg);
        AssertDerivedViewIsFresh(governance, Path.Combine(generatedDir, "GOVERNANCE.md"), regenInputArg, regenOutputArg);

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
        AssertEqualWithRegenHint(committedIndex, freshIndex, committedIndexPath, regenInputArg, regenOutputArg);
    }

    private static void AssertDerivedViewIsFresh(
        string? fresh,
        string committedPath,
        string regenInputArg,
        string regenOutputArg)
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
            committedPath,
            regenInputArg,
            regenOutputArg);
    }

    private static void AssertEqualWithRegenHint(
        string committed,
        string fresh,
        string committedPath,
        string regenInputArg,
        string regenOutputArg)
    {
        if (committed == fresh) return;

        Assert.Fail(
            $"Generated documentation drift in {committedPath}: " +
            "the committed file no longer matches what the emitter produces from current source. " +
            "Regenerate with:\n\n" +
            $"  dotnet run --project src/Trulic.Cli -- compile docs --input {regenInputArg} --output {regenOutputArg} --deterministic --include-mermaid\n\n" +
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

    // =========================================================================
    // #183 — stale output cleanup via the manifest-based helpers
    // =========================================================================

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-docs-cleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void ManifestRoundTrip_StoresRelativePathsAndResolvesThem()
    {
        var dir = NewTempDir();
        try
        {
            var manifest = Path.Combine(dir, DocumentationManifest.FileName);
            var paths = new HashSet<string>(StringComparer.Ordinal)
            {
                Path.Combine(dir, "docs.json"),
                Path.Combine(dir, "Examples.Core.md"),
                Path.Combine(dir, "Examples.Core.Order.mmd"),
            };

            DocumentationManifest.Write(manifest, dir, paths);
            Assert.True(File.Exists(manifest));

            // The on-disk manifest must contain relative paths (no leading
            // slash or drive letter), so it can be committed alongside
            // `docs/generated/` without leaking developer checkout paths.
            var lines = File.ReadAllLines(manifest);
            Assert.All(lines, line => Assert.False(Path.IsPathRooted(line), $"expected relative path, got {line}"));

            // Reading the manifest back must re-resolve the relative entries
            // against the output directory and recover the absolute paths.
            var read = DocumentationManifest.Read(manifest, dir);
            Assert.Equal(paths.Count, read.Count);
            foreach (var p in paths)
                Assert.Contains(Path.GetFullPath(p), read);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CleanupStale_DeletesFilesInManifestButNotInCurrentRun()
    {
        var dir = NewTempDir();
        try
        {
            // Previous run wrote these two files, which are now on disk.
            var staleMd = Path.Combine(dir, "Examples.Deleted.md");
            var staleMmd = Path.Combine(dir, "Examples.Deleted.Order.mmd");
            File.WriteAllText(staleMd, "# stale");
            File.WriteAllText(staleMmd, "stateDiagram-v2");

            // Current run wrote only this one.
            var currentMd = Path.Combine(dir, "Examples.Kept.md");
            File.WriteAllText(currentMd, "# kept");

            var previousManifest = new HashSet<string>(StringComparer.Ordinal)
            {
                Path.GetFullPath(staleMd),
                Path.GetFullPath(staleMmd),
                Path.GetFullPath(currentMd),
            };
            var currentPaths = new HashSet<string>(StringComparer.Ordinal)
            {
                Path.GetFullPath(currentMd),
            };

            var result = DocumentationManifest.CleanupStale(previousManifest, currentPaths);

            Assert.Equal(2, result.DeletedPaths.Count);
            Assert.Empty(result.Errors);
            Assert.False(File.Exists(staleMd));
            Assert.False(File.Exists(staleMmd));
            Assert.True(File.Exists(currentMd));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CleanupStale_LeavesUserAuthoredFilesUntouched()
    {
        // The critical property: a hand-authored README.md
        // (or any other file the user drops into the output directory) must
        // never be deleted, even though it shares the `.md` extension with
        // generated output. The manifest is the single source of truth for
        // what the cleanup phase is allowed to remove.
        var dir = NewTempDir();
        try
        {
            var userReadme = Path.Combine(dir, "README.md");
            var userNotes = Path.Combine(dir, "notes.md");
            var userUnrelated = Path.Combine(dir, "diagrams.mmd");
            File.WriteAllText(userReadme, "# project readme");
            File.WriteAllText(userNotes, "# scratch notes");
            File.WriteAllText(userUnrelated, "stateDiagram-v2");

            // A previous run only wrote a single generated file.
            var generatedMd = Path.Combine(dir, "Examples.Core.md");
            File.WriteAllText(generatedMd, "# generated");

            var previousManifest = new HashSet<string>(StringComparer.Ordinal)
            {
                Path.GetFullPath(generatedMd),
            };
            // The current run writes nothing (e.g. all modules were removed).
            var currentPaths = new HashSet<string>(StringComparer.Ordinal);

            var result = DocumentationManifest.CleanupStale(previousManifest, currentPaths);

            Assert.Single(result.DeletedPaths);
            Assert.False(File.Exists(generatedMd));   // our file is cleaned up
            Assert.True(File.Exists(userReadme));     // user's files survive
            Assert.True(File.Exists(userNotes));
            Assert.True(File.Exists(userUnrelated));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CleanupStale_NoPriorManifest_DeletesNothing()
    {
        // First run: no manifest on disk → nothing is eligible for deletion.
        var dir = NewTempDir();
        try
        {
            var manifestPath = Path.Combine(dir, DocumentationManifest.FileName);
            var previousManifest = DocumentationManifest.Read(manifestPath, dir);
            Assert.Empty(previousManifest);

            // Pre-existing user content must never be touched on first run.
            var readme = Path.Combine(dir, "README.md");
            File.WriteAllText(readme, "# hand-authored");

            var currentPaths = new HashSet<string>(StringComparer.Ordinal);
            var result = DocumentationManifest.CleanupStale(previousManifest, currentPaths);

            Assert.Empty(result.DeletedPaths);
            Assert.Empty(result.Errors);
            Assert.True(File.Exists(readme));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // =========================================================================
    // Security regression: manifests cannot point outside the output
    // directory. A crafted or corrupted manifest file must never trick
    // `CleanupStale` into deleting arbitrary files on disk.
    // =========================================================================

    [Fact]
    public void Read_SilentlyRejectsTraversalAndAbsolutePathEntries()
    {
        // Layout:
        //   <tempRoot>/outside.md    — must NOT end up in the manifest
        //   <tempRoot>/docs/         — the "output directory"
        //     .trulic-docs-manifest  — crafted with three malicious entries
        //
        // All three entries are crafted to escape the output dir; Read()
        // must skip them so they never reach CleanupStale().
        var tempRoot = NewTempDir();
        try
        {
            var dir = Path.Combine(tempRoot, "docs");
            Directory.CreateDirectory(dir);

            var outside = Path.Combine(tempRoot, "outside.md");
            File.WriteAllText(outside, "# must survive");

            var manifest = Path.Combine(dir, DocumentationManifest.FileName);
            File.WriteAllLines(manifest, new[]
            {
                "../outside.md",                    // traversal attempt
                Path.GetFullPath(outside),          // absolute-path injection
                "valid.md",                         // the only benign entry
            });

            var read = DocumentationManifest.Read(manifest, dir);

            // Only `valid.md` should have made it through the sandbox check.
            Assert.Single(read);
            Assert.Contains(Path.GetFullPath(Path.Combine(dir, "valid.md")), read);
            Assert.DoesNotContain(Path.GetFullPath(outside), read);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void CleanupStale_WithSandboxedRead_CannotDeleteOutsideOutputDir()
    {
        // End-to-end security check: seed a malicious manifest that points at
        // a sibling file, then run Read + CleanupStale and verify the sibling
        // is untouched.
        var tempRoot = NewTempDir();
        try
        {
            var dir = Path.Combine(tempRoot, "docs");
            Directory.CreateDirectory(dir);

            var siblingTarget = Path.Combine(tempRoot, "secret.md");
            File.WriteAllText(siblingTarget, "# do not delete");

            var manifest = Path.Combine(dir, DocumentationManifest.FileName);
            File.WriteAllLines(manifest, new[] { Path.GetFullPath(siblingTarget) });

            var previous = DocumentationManifest.Read(manifest, dir);
            var currentPaths = new HashSet<string>(StringComparer.Ordinal);
            var result = DocumentationManifest.CleanupStale(previous, currentPaths);

            Assert.Empty(result.DeletedPaths);
            Assert.True(File.Exists(siblingTarget),
                "A manifest entry outside the output directory must be sandboxed, " +
                "not passed through to CleanupStale.");
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void Read_SkipsMalformedEntriesAndKeepsValidOnes()
    {
        // Defensive against per-line failures during path resolution
        // (`ArgumentException` from invalid path characters,
        // `NotSupportedException` from unsupported formats,
        // `PathTooLongException` from oversize entries). A single bad line
        // must not crash `Read()` — the surrounding valid entries must
        // still come through so cleanup can proceed.
        var dir = NewTempDir();
        try
        {
            var manifest = Path.Combine(dir, DocumentationManifest.FileName);
            // The NUL character is universally rejected by `Path.Combine`
            // / `Path.GetFullPath` (ArgumentException). Surround it with
            // two well-formed entries to assert we keep going.
            var malformed = "bad" + (char)0 + "entry.md";
            File.WriteAllLines(manifest, new[]
            {
                "before.md",
                malformed,
                "after.md",
            });

            var read = DocumentationManifest.Read(manifest, dir);

            // The two well-formed entries must round-trip; the malformed
            // line is silently skipped without aborting the read.
            Assert.Contains(Path.GetFullPath(Path.Combine(dir, "before.md")), read);
            Assert.Contains(Path.GetFullPath(Path.Combine(dir, "after.md")), read);
            Assert.Equal(2, read.Count);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Write_ThrowsWhenAskedToSerializePathOutsideOutputDir()
    {
        // Programmer-error guard: the CLI only ever tracks files it wrote
        // under its own output directory, so `Write` must reject any path
        // that would escape the base. Without this guard, a bug in the
        // caller could leak absolute checkout paths into the manifest.
        var tempRoot = NewTempDir();
        try
        {
            var dir = Path.Combine(tempRoot, "docs");
            Directory.CreateDirectory(dir);
            var manifest = Path.Combine(dir, DocumentationManifest.FileName);

            var outsidePath = Path.Combine(tempRoot, "outside.md");
            var bogusPaths = new HashSet<string>(StringComparer.Ordinal)
            {
                Path.GetFullPath(outsidePath),
            };

            Assert.Throws<ArgumentException>(() =>
                DocumentationManifest.Write(manifest, dir, bogusPaths));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }
}
