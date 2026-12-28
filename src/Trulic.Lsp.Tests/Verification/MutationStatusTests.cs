using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Trulic.Verification.Fixes;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// The editor's side of incremental mutation (#922): the hover's mutation
/// counts, the TRULIC3017 diagnostic of each survivor, and the quick fix on
/// that diagnostic that inserts the row Z3 found, all read from the
/// results the last <c>trulic compile</c> left in
/// <c>.trulic/mutation-results.json</c>, and trusted only while the editor's
/// hashes of the declaration match the ones the build measured at.
/// </summary>
public sealed class MutationStatusTests : IDisposable
{
    // MutationGateTests' WeakSource: the build finds `>` -> `>=` at (10,14)
    // surviving, and Z3 the input weightKg = 20.
    private static readonly string WeakSource = """
        module Examples.MutationUnderConstrained

        /// Flat shipping fee: parcels over 20 kg pay the bulk rate.
        pure ParcelFee(weightKg: Integer): Integer
        {
          return weightKg > 20 ? 12 : 5

          verify "Bulk and standard rates" {
            (30) == 12
            (10) == 5
          }
        }
        """.ReplaceLineEndings("\n");

    // The hashes MutationGateTests pins for the build of WeakSource.
    private const string WeakLogic = "c4346c39cd7d0bcb";
    private const string WeakRows = "4a844555bda3830c";

    // The TRULIC3017 message the build prints for WeakSource's survivor.
    private const string WeakMessage =
        "Indistinguishable mutation variant of 'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — "
        + "2 oracle row(s) ran and passed. Z3 found an input that tells it apart (weightKg = 20): add the row "
        + "`(20) == ___` to a verify block of `ParcelFee`, and state the result the rule requires.";

    // The results file the build writes for WeakSource, as
    // MutationGateTests.TheBuildRecordsItsResults_ForTheEditor pins it.
    private static readonly string WeakResults =
        "{\n  \"SchemaVersion\": \"4\",\n  \"Catalog\": 13,\n"
        + $"  \"Toolchain\": \"{Trulic.Verification.TrulicVersion.ProofCacheKey}\",\n  \"Declarations\": {{\n"
        + "    \"Examples.MutationUnderConstrained.ParcelFee\": {\n"
        + $"      \"Logic\": \"{WeakLogic}\",\n"
        + $"      \"Rows\": \"{WeakRows}\",\n"
        + "      \"Variants\": 1,\n      \"Killed\": 0,\n      \"Equivalent\": 0,\n"
        + "      \"Verdicts\": { \"Variants\": 1, \"ByRow\": 0, \"ByDefect\": 0, \"ByAnalysis\": 0, \"ByProof\": 0, \"EquivalentZ3\": 0, \"EquivalentExhaustive\": 0, \"Survivors\": 1, \"NoIndependentOracle\": 0, \"Unassessed\": 0 },\n"
        + "      \"Survivors\": [\n        {\n"
        + "          \"Op\": \"RelationalSwap\",\n"
        + "          \"Edit\": \"> -> >=\",\n          \"Occurrence\": 1,\n"
        + "          \"Verdict\": \"Disproved\",\n          \"Witness\": \"weightKg = 20\",\n"
        + "          \"Row\": \"(20) == 5\",\n"
        + "          \"Severity\": \"Error\",\n"
        + $"          \"Message\": \"{WeakMessage}\"\n        }}\n      ]\n"
        + "    }\n  }\n}\n";

    private const string Hover =
        "```trulic\npure ParcelFee(weightKg: Integer): Integer\n```\n---\n"
        + "Flat shipping fee: parcels over 20 kg pay the bulk rate.\n\n";

    private readonly string _root;
    private readonly string _uri;

    public MutationStatusTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "trulic-mutation-status-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, ".trulic"));
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        var path = Path.Combine(_root, "Weak.trulic");
        File.WriteAllText(path, WeakSource);
        _uri = DocumentUri.From(path).ToString();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private TrulicWorkspace Load() => Load(WeakResults);

    private TrulicWorkspace Load(string? results)
    {
        if (results is not null)
            File.WriteAllText(Path.Combine(_root, ".trulic", "mutation-results.json"), results);
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(_uri, WeakSource);
        return workspace;
    }

    private sealed class Publisher : ILiveDecorationPublisher
    {
        public void Publish(LiveDecorationsParams payload) { }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("warning")]
    [InlineData("info")]
    [InlineData("none")]
    public async Task RushFee_ShowsTheBuildMeasurementUntilTheSourceChanges(string? severity)
    {
        const string source = """
            module Shipping.Rates

            pure Fee(rush: Boolean): Integer
            {
                return rush ? 12 : 5

                verify "standard" {
                    (false) == 5
                }
            }
            """;
        var path = TrulicWorkspace.UriToPath(_uri)!;
        var configPath = Path.Combine(_root, "trulic.json");
        string[] required = ["TRULIC3001", "TRULIC3002", "TRULIC3005", "TRULIC3017", "TRULIC3025", "TRULIC3026", "TRULIC3027"];
        if (severity is not null)
            File.WriteAllText(configPath, System.Text.Json.JsonSerializer.Serialize(new
            {
                diagnostics = required.ToDictionary(code => code, _ => severity),
                verify = new { failOn = Array.Empty<string>() },
            }));
        var (config, _) = Trulic.Compiler.Config.TrulicProjectConfigLoader.Load(configPath);
        void Build(string text)
        {
            File.WriteAllText(path, text);
            var run = Trulic.Verification.VerifyRunner.RunFiles([path], config: config);
            var result = MutationGateRunner.Run(_root, config, run, false, false, false);
            Assert.Equal(MutationGateStatus.Completed, result.Status);
        }
        Build(source);
        var workspace = new TrulicWorkspace();
        var published = TrulicLanguageServer.OpenFolder(workspace, _root);
        Assert.Equal(Enumerable.Repeat("TRULIC4006", severity is null ? 0 : required.Length),
            published.SelectMany(p => p.Diagnostics).Select(d => d.Code));
        workspace.OpenDocument(_uri, source);
        const string heading = "```trulic\npure Fee(rush: Boolean): Integer\n```\n---\n**Status:** ";
        string? HoverText() => HoverProvider.GetHover(workspace, _uri, 3, 6)?.Markdown;
        const string measured = heading + "mutation 1 variants · 1 by rows\n";
        Assert.Equal(measured, HoverText());
        using var live = new LiveVerificationCoordinator(new Publisher(), configuredSeverities: () => workspace.ProjectConfig);
        await live.OnDocumentChangedAsync(_uri, workspace.GetDocumentSource(_uri)!);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (live.ExtraDiagnosticsForFile(_uri).Count == 0 && clock.Elapsed < Trulic.Testing.HangGuard.Bound)
            await Task.Delay(20);
        var gap = Assert.Single(TrulicLanguageServer.BuildMergedDiagnostics(workspace, live, _uri));
        Assert.Equal(("TRULIC3005", "Error", 4, 18),
            (gap.Code?.String, gap.Severity.ToString(), gap.Range.Start.Line, gap.Range.Start.Character));

        var repaired = source.Replace("(false) == 5", "(false) == 5\n        (true) == 12", StringComparison.Ordinal);
        workspace.UpdateDocument(_uri, repaired);
        await live.OnDocumentChangedAsync(_uri, workspace.GetDocumentSource(_uri)!);
        Assert.Empty(TrulicLanguageServer.BuildMergedDiagnostics(workspace, live, _uri));
        Assert.Equal(heading + "mutation unavailable (inputs changed)\n", HoverText());
        Build(repaired);
        Assert.Equal(measured, HoverText());
    }

    [Fact]
    public void AFailedRow_ReplacesTheMeasurementUntilTheRowPasses()
    {
        const string broken = """
            module Test.Limits
            pure Over(x: Integer): Boolean
            {
              return x > 10

              verify "limit" { (20) == true
                (0) == false
                (5) == true }
            }
            """;
        var weak = broken.Replace("(5) == true", "(5) == false", StringComparison.Ordinal);
        var covered = weak.Replace("(5) == false", "(5) == false\n    (10) == false", StringComparison.Ordinal);
        var path = TrulicWorkspace.UriToPath(_uri)!;
        var workspace = new TrulicWorkspace();
        File.WriteAllText(path, covered);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "verify": { "failOn": [] } }""");
        TrulicLanguageServer.OpenFolder(workspace, _root);
        workspace.OpenDocument(_uri, covered);
        foreach (var source in new[] { covered, broken, weak, covered })
        {
            workspace.UpdateDocument(_uri, source);
            File.WriteAllText(path, source);
            for (var build = 0; build < 2; build++)
            {
                var run = Trulic.Verification.VerifyRunner.RunFiles([path], config: workspace.ProjectConfig);
                var outcome = MutationGateRunner.Run(_root, workspace.ProjectConfig!, run, false, false, false);
                Assert.Equal(source == covered ? 0 : 1, outcome.Errors);
                var hover = HoverProvider.GetHover(workspace, _uri, 2, 6)?.Markdown;
                var status = source == broken ? "mutation skipped by build"
                    : source == weak ? "mutation 1 variants · 1 survivors" : "mutation 1 variants · 1 by rows";
                Assert.Equal($"```trulic\npure Over(x: Integer): Boolean\n```\n---\n**Status:** {status}\n", hover);
                Assert.Equal(source == weak ? new[] { "TRULIC3017" } : [],
                    TrulicLanguageServer.BuildMergedDiagnostics(workspace, null, _uri).Select(d => d.Code?.String));
            }
        }
    }

    [Fact]
    public async Task AFailedAliasRow_LeavesTheSurvivorOnTheSameNamedFunction()
    {
        const string broken = """
            module Examples.SkipOwner
            error Fault { Bad }
            type Item: Integer check value > 0 rejects Fault.Bad
             verify "alias" { (1) == 1
             (2) == 3
             (0) rejects Fault.Bad }
            pure Item(n: Integer): Integer
            {
              return n > 20 ? 12 : 5

              verify "function" { (30) == 12
                (10) == 5 }
            }
            """;
        var aliasFixed = broken.Replace("(2) == 3", "(2) == 2", StringComparison.Ordinal);
        var bothFixed = aliasFixed.Replace("(10) == 5", "(10) == 5\n    (20) == 5", StringComparison.Ordinal);
        var path = TrulicWorkspace.UriToPath(_uri)!;
        var workspace = new TrulicWorkspace();
        File.WriteAllText(path, broken);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "verify": { "failOn": [] }, "diagnostics": { "TRULIC3017": "none" } }""");
        TrulicLanguageServer.OpenFolder(workspace, _root);
        workspace.OpenDocument(_uri, broken);
        using var live = new LiveVerificationCoordinator(new Publisher(), configuredSeverities: () => workspace.ProjectConfig);
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        using var mutation = new LiveMutationCoordinator(new LiveMutationExecutor(), time);
        mutation.Initialize(workspace);
        string? Status(int line) => HoverProvider.GetHover(workspace, _uri, line, 6, live.States, mutation)?.Markdown
            .Split("**Status:** ", StringSplitOptions.None).Last().Trim();
        foreach (var source in new[] { broken, aliasFixed, bothFixed })
        {
            workspace.UpdateDocument(_uri, source);
            await live.OnDocumentChangedAsync(_uri, workspace.GetDocumentSource(_uri)!);
            if (source != broken)
            {
                mutation.OnWorkspaceChanged(workspace, _uri);
                time.Advance(TimeSpan.FromSeconds(1));
                await mutation.WorkIdle.WaitAsync(Trulic.Testing.HangGuard.Bound);
                var previous = source == aliasFixed ? "mutation skipped by build · " : "";
                Assert.Equal($"rows 3/3 verified · {previous}mutation current (rows only): 2 variants · 2 by rows", Status(3));
                Assert.Equal(source == bothFixed
                    ? "rows 3/3 verified · mutation current (rows only): 1 variants · 1 by rows"
                    : "rows 2/2 verified · mutation current (rows only): 1 variants · 1 not told apart by rows", Status(7));
            }
            File.WriteAllText(path, source);
            for (var build = 0; build < 2; build++)
            {
                var run = Trulic.Verification.VerifyRunner.RunFiles([path], config: workspace.ProjectConfig);
                MutationGateRunner.Run(_root, workspace.ProjectConfig!, run, false, false, false);
                var diagnostics = TrulicLanguageServer.BuildMergedDiagnostics(workspace, live, _uri)
                    .Where(d => d.Code?.String == "TRULIC3017");
                Assert.Equal(source == bothFixed ? [] : new[] { (8, 9, "Error") },
                    diagnostics.Select(d => (d.Range.Start.Line, d.Range.Start.Character, d.Severity!.Value.ToString())));
                Assert.Equal(source == broken
                    ? "rows 2/3 verified (1 failed) · mutation skipped by build · mutation unavailable (own verify rows do not pass)"
                    : "rows 3/3 verified · mutation 2 variants · 2 by rows", Status(3));
                Assert.Equal(source == bothFixed
                    ? "rows 3/3 verified · mutation 1 variants · 1 by rows"
                    : "rows 2/2 verified · mutation 1 variants · 1 survivors", Status(7));
            }
        }
    }

    [Fact]
    public void ABuildThatSkipsMutation_ReplacesTheHoverAndRemovesTheSurvivor()
    {
        var workspace = Load();
        Assert.Equal([Describe(Survivor())], Published(workspace));
        MutationResults.RecordSkipped(_root);

        Assert.Equal(Hover + "**Status:** mutation skipped by build\n", HoverProvider.GetHover(workspace, _uri, 4, 6)?.Markdown);
        Assert.Empty(Published(workspace));
    }

    [Fact]
    public void AnUnsavedCallerRow_InvalidatesTheHelpersBuildResult()
    {
        const string source = """
            module Shipping.Rates
            private pure Fee(rush: Boolean): Integer { return rush ? 12 : 5 }
            pure Total(rush: Boolean): Integer
            {
              return Fee(rush)

              verify "standard" { (false) == 5 }
            }
            """;
        var path = TrulicWorkspace.UriToPath(_uri)!;
        File.WriteAllText(path, source);
        var config = Trulic.Compiler.Config.TrulicProjectConfig.Empty;
        var run = Trulic.Verification.VerifyRunner.RunFiles([path], config: config);
        Assert.Equal(["TRULIC3005"], run.Diagnostics.Select(d => d.Code));
        var result = MutationGateRunner.Run(_root, config, run, false, false, true);
        Assert.Equal(MutationGateStatus.Completed, result.Status);
        var workspace = new TrulicWorkspace();
        TrulicLanguageServer.OpenFolder(workspace, _root);
        workspace.OpenDocument(_uri, source);
        Assert.True(MutationStatus.Find(workspace, "Shipping.Rates", "Fee")?.Current);
        workspace.UpdateDocument(_uri, source.Replace("(false) == 5", "(true) == 12", StringComparison.Ordinal));
        Assert.False(MutationStatus.Find(workspace, "Shipping.Rates", "Fee")?.Current);
    }

    [Fact]
    public void TheEditorHashesADeclaration_AsTheBuildDoes()
    {
        var workspace = Load();

        var hashes = MutationStatus.CurrentHashes(
            workspace.GetAnalyzedModules(), "Examples.MutationUnderConstrained.ParcelFee");

        Assert.Equal((WeakLogic, WeakRows), hashes);
    }

    [Fact]
    public void AReadThatFailed_IsNotKept_SoTheFileIsReadAgain()
    {
        // A build holding the file while the editor asks makes the read fail.
        // The file does not change after, so a kept failure would hide its
        // results until the next build rewrote it.
        var workspace = Load();
        var path = Path.Combine(_root, ".trulic", "mutation-results.json");

        MutationStatus.Measured? whileHeld;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            whileHeld = MutationStatus.Find(workspace, "Examples.MutationUnderConstrained", "ParcelFee");
        var result = HoverProvider.GetHover(workspace, _uri, 4, 6);

        Assert.Null(whileHeld);
        Assert.NotNull(result);
        Assert.Equal(Hover + "**Status:** mutation 1 variants · 1 survivors\n", result.Markdown);
    }

    [Fact]
    public void TheHover_CountsTheMeasuredVariants()
    {
        var workspace = Load();

        var result = HoverProvider.GetHover(workspace, _uri, 4, 6);

        Assert.NotNull(result);
        Assert.Equal(Hover + "**Status:** mutation 1 variants · 1 survivors\n", result.Markdown);
    }

    [Fact]
    public void TheHover_NamesEveryOutcome_AndJoinsTheVerificationCounts()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(WeakResults)!;
        var entry = node["Declarations"]!["Examples.MutationUnderConstrained.ParcelFee"]!;
        entry["Variants"] = 9;
        entry["Killed"] = 4;
        entry["Equivalent"] = 2;
        entry["Verdicts"] = System.Text.Json.Nodes.JsonNode.Parse("""{"Variants":9,"ByRow":1,"ByDefect":1,"ByAnalysis":1,"ByProof":1,"EquivalentZ3":1,"EquivalentExhaustive":1,"Survivors":1,"NoIndependentOracle":1,"Unassessed":1}""");
        var results = node.ToJsonString();
        var workspace = Load(results);

        var result = HoverProvider.GetHover(workspace, _uri, 4, 6, new VerificationStateStore());

        Assert.NotNull(result);
        Assert.Equal(
            Hover + "**Status:** rows 0/2 verified (2 pending) · "
            + "mutation 9 variants · 1 by rows · 1 by defect · 1 by analysis · 1 by proof · 1 equivalent (Z3) · 1 equivalent (exhaustive) · 1 survivors · 1 no independent oracle · 1 unassessed\n",
            result.Markdown);
    }

    [Fact]
    public void TheHover_ReportsStaleEvidence_OnceTheRowsChangeSinceTheBuild()
    {
        var workspace = Load();
        workspace.OpenDocument(_uri, WeakSource.Replace("(10) == 5", "(10) == 5\n    (20) == 5", StringComparison.Ordinal));

        var result = HoverProvider.GetHover(workspace, _uri, 4, 6);

        Assert.NotNull(result);
        Assert.Equal(Hover + "**Status:** mutation unavailable (inputs changed)\n", result.Markdown);
    }

    private void WriteProgress(string target, bool live) =>
        MutationProgressFile.Write(_root, MutationProgressFile.ForCurrentProcess(
            DateTimeOffset.UtcNow, "running", 1, 2, 0, [target]) is var snapshot && live
            ? snapshot
            : snapshot with { ProcessStarted = snapshot.ProcessStarted.AddSeconds(-1) });

    [Theory]
    [InlineData(true, true, "mutation measuring now")]
    [InlineData(true, false, "mutation unavailable (inputs changed)")]
    [InlineData(false, true, "mutation 1 variants · 1 survivors")]
    public void TheHover_SaysMeasuringNow_WhileARunningBuildMeasuresAPendingDeclaration(
        bool rowsChanged, bool buildRunning, string expected)
    {
        var workspace = Load();
        if (rowsChanged)
            workspace.OpenDocument(_uri, WeakSource.Replace("(10) == 5", "(10) == 5\n    (20) == 5", StringComparison.Ordinal));
        WriteProgress("Examples.MutationUnderConstrained.ParcelFee", buildRunning);

        var result = HoverProvider.GetHover(workspace, _uri, 4, 6);

        Assert.NotNull(result);
        Assert.Equal(Hover + $"**Status:** {expected}\n", result.Markdown);
    }

    [Fact]
    public void TheHover_SaysMeasuringNow_ForADeclarationWithNoResultYet_AndOnlyForTheOnesTheBuildMeasures()
    {
        var workspace = Load(results: null);

        WriteProgress("Examples.MutationUnderConstrained.Other", live: true);
        var other = HoverProvider.GetHover(workspace, _uri, 4, 6);
        WriteProgress("Examples.MutationUnderConstrained.ParcelFee", live: true);
        var measured = HoverProvider.GetHover(workspace, _uri, 4, 6);

        Assert.Equal(Hover.TrimEnd('\n') + "\n", other!.Markdown);
        Assert.Equal(Hover + "**Status:** mutation measuring now\n", measured!.Markdown);
    }

    [Fact]
    public void TheHover_HasNoMutationPart_WithoutResults()
    {
        var workspace = Load(results: null);

        var result = HoverProvider.GetHover(workspace, _uri, 4, 6);

        Assert.NotNull(result);
        Assert.Equal(Hover.TrimEnd('\n') + "\n", result.Markdown);
    }

    [Theory]
    [InlineData("SchemaVersion")]
    [InlineData("Toolchain")]
    [InlineData("Catalog")]
    public void ExpiredProducerEvidence_HasNoMutationStatusOrDiagnostic(string field)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(WeakResults)!;
        node[field] = field == "Catalog"
            ? System.Text.Json.Nodes.JsonValue.Create(-1)
            : System.Text.Json.Nodes.JsonValue.Create(field == "SchemaVersion" ? "3" : "retired-producer");
        var workspace = Load(node.ToJsonString());
        var hover = HoverProvider.GetHover(workspace, _uri, 4, 6);
        Assert.NotNull(hover);
        Assert.Equal(Hover.TrimEnd('\n') + "\n", hover.Markdown);
        Assert.Empty(Published(workspace));
    }

    private static LspDiagnostic Survivor(int lspLine = 5, int lspCharacter = 9, string message = WeakMessage) => new()
    {
        Range = new LspRange(new Position(lspLine, lspCharacter), new Position(lspLine, lspCharacter + 1)),
        Severity = OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error,
        Code = "TRULIC3017",
        Source = "trulic",
        Message = message,
    };

    private static string Describe(LspDiagnostic d) =>
        $"{d.Code?.String} {d.Severity} ({d.Range.Start.Line},{d.Range.Start.Character})-({d.Range.End.Line},{d.Range.End.Character}) {d.Source}: {d.Message}";

    private List<string> Published(TrulicWorkspace workspace) =>
        [.. TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator: null, _uri).Select(Describe)];

    /// <summary>The editor shows the build's hint and offers a row only where the hint shows one: a rule that compares
    /// with a protected value gets neither its input nor a row (#1934).</summary>
    [Theory]
    [InlineData("\ntag Credential redacts\n", "@Credential ")]
    [InlineData("\ntag Secret redacts\n", "@Secret ")]
    [InlineData("", "")]
    public async Task TheEditor_OffersARow_OnlyWhereTheBuildHintShowsIt(string declaration, string tag)
    {
        var source = $$"""
            module Demo.Keys
            {{declaration}}
            pure Pin(): {{tag}}Integer
            {
              return 917333

              verify "pin" {
                () == 917333
              }
            }

            pure Check(n: Integer): Boolean
            {
              return n == Pin() + 5 || n == 3

              verify "c" {
                (1) == false
              }
            }
            """.ReplaceLineEndings("\n");
        var path = TrulicWorkspace.UriToPath(_uri)!;
        File.WriteAllText(path, source);
        var (config, _) = Trulic.Compiler.Config.TrulicProjectConfigLoader.Load(Path.Combine(_root, "trulic.json"));
        var run = Trulic.Verification.VerifyRunner.RunFiles([path], config: config);
        Assert.Equal(MutationGateStatus.Completed, MutationGateRunner.Run(_root, config, run, false, false, false).Status);
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(_uri, source);

        var survivors = TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator: null, _uri)
            .Where(diagnostic => diagnostic.Code?.String == "TRULIC3017").ToList();
        Assert.Equal([(13, 9), (13, 14)], survivors.Select(survivor => (survivor.Range.Start.Line - (declaration.Length == 0 ? 0 : 2),
            survivor.Range.Start.Character)).Order());
        Assert.Equal(tag.Length == 0 ? 1 : 0, survivors.Count(survivor => survivor.Message.Contains("917328", StringComparison.Ordinal)));
        Assert.Equal(tag.Length == 0 ? 0 : 2, survivors.Count(survivor => survivor.Message.EndsWith(
            "An input tells it apart, but the hint leaves it out, because a protected value decides it. "
            + "Add a verify row that pins the intended outcome.", StringComparison.Ordinal)));
        var titles = new List<string>();
        foreach (var survivor in survivors)
            titles.AddRange((await ActionsAtAsync(workspace, _uri, survivor.Range.Start.Line, survivor)).Select(action => action.Title));
        Assert.Equal(
            tag.Length == 0 ? ["Add verify row `(3) == ___` to Check, then state the result", "Add verify row `(917328) == ___` to Check, then state the result"] : [],
            titles.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("warning")]
    [InlineData("info")]
    [InlineData("none")]
    public void TheBuildsSurvivor_IsPublished_AsTrulic3017_OnTheEdit(string? severity)
    {
        var workspace = Load();
        if (severity is not null)
        {
            File.WriteAllText(Path.Combine(_root, "trulic.json"), $$"""{ "diagnostics": { "TRULIC3017": "{{severity}}" } }""");
            var published = TrulicLanguageServer.OpenFolder(workspace, _root);
            Assert.Equal(["TRULIC4006"], published.SelectMany(p => p.Diagnostics).Select(d => d.Code));
        }

        Assert.Equal([Describe(Survivor())], Published(workspace));
    }

    [Fact]
    public async Task AnUnresolvedComparisonReportsTheSurvivorWithoutARowAction()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(WeakResults)!;
        var survivor = node["Declarations"]!.AsObject().Single().Value!["Survivors"]![0]!;
        survivor["Verdict"] = "Refused";
        survivor["Witness"] = null;
        survivor["Row"] = null;
        const string message = "No difference found on 1000 sampled inputs (seed 1285). Equivalence remains unresolved.";
        survivor["Message"] = message;
        var workspace = Load(node.ToJsonString());
        var diagnostic = Survivor(message: message);
        Assert.Equal([Describe(diagnostic)], Published(workspace));
        Assert.Empty(await ActionsAtAsync(workspace, _uri, 5, diagnostic));
    }

    [Fact]
    public void TheSurvivor_MovesWithItsDeclaration_WhenALineAboveIsAdded()
    {
        var workspace = Load();
        workspace.OpenDocument(_uri, WeakSource.Replace("\n\n///", "\n\n\n///", StringComparison.Ordinal));

        Assert.Equal([Describe(Survivor(lspLine: 6))], Published(workspace));
    }

    [Fact]
    public void TheSurvivor_FollowsItsSite_WhenAnEditInsideTheDeclarationMovesIt()
    {
        // A comment, a blank line and a space change no hash and leave the
        // declaration's first line where it was, yet move the mutated `>`.
        var workspace = Load();
        workspace.OpenDocument(_uri, WeakSource.Replace(
            "  return weightKg > 20",
            "  // Parcels over 20 kg pay the bulk rate.\n\n  return  weightKg > 20",
            StringComparison.Ordinal));

        Assert.Equal([Describe(Survivor(lspLine: 7, lspCharacter: 10))], Published(workspace));
    }

    [Fact]
    public void TheSurvivor_IsNotPublished_OnceTheRowsChangeSinceTheBuild()
    {
        var workspace = Load();
        workspace.OpenDocument(_uri, WeakSource.Replace("(10) == 5", "(10) == 5\n    (20) == 5", StringComparison.Ordinal));

        Assert.Empty(Published(workspace));
    }

    [Fact]
    public void ASurvivorTheConfigSilenced_IsNotPublished()
    {
        var silenced = Load(WeakResults
            .Replace("\"Severity\": \"Error\"", "\"Severity\": null", StringComparison.Ordinal)
            .Replace($"\"Message\": \"{WeakMessage}\"", "\"Message\": null", StringComparison.Ordinal));
        Assert.Empty(Published(silenced));
    }

    private static Task<List<CodeAction>> ActionsAtAsync(
        TrulicWorkspace workspace, string uri, int lspLine, params LspDiagnostic[] diagnostics) =>
        ActionsWithTitle(workspace, uri, lspLine, "Add verify row", diagnostics);

    private static async Task<List<CodeAction>> ActionsWithTitle(
        TrulicWorkspace workspace, string uri, int lspLine, string prefix, params LspDiagnostic[] diagnostics)
    {
        var handler = new TrulicCodeActionHandler(workspace);
        var result = await handler.Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(uri) },
                Range = new LspRange(new Position(lspLine, 4), new Position(lspLine, 4)),
                Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostics) },
            },
            CancellationToken.None);
        return [.. (result ?? new CommandOrCodeActionContainer())
            .Where(i => i.IsCodeAction && i.CodeAction!.Title.StartsWith(prefix, StringComparison.Ordinal))
            .Select(i => i.CodeAction!)];
    }

    private static string Apply(string source, TextEdit edit)
    {
        var lines = source.Split('\n');
        int Offset(Position p) => lines.Take(p.Line).Sum(l => l.Length + 1) + p.Character;
        var start = Offset(edit.Range.Start);
        return source[..start] + edit.NewText + source[Offset(edit.Range.End)..];
    }

    private readonly System.DateTime _clockTick = System.DateTime.UtcNow.AddHours(1);

    private void WriteInOneClockTick(string file, string text)
    {
        File.WriteAllText(file, text);
        File.SetLastWriteTimeUtc(file, _clockTick);
    }

    [Fact]
    public void TwoBuildsInOneClockTick_ShowTheSecondResult()
    {
        var workspace = Load();
        var file = Path.Combine(_root, ".trulic", "mutation-results.json");
        (int ByRow, int Survivors) Shown() =>
            MutationStatus.Find(workspace, "Examples.MutationUnderConstrained", "ParcelFee")?.Verdicts is { } shown
                ? (shown.ByRow, shown.Survivors) : default;

        WriteInOneClockTick(file, WeakResults);
        Assert.Equal((0, 1), Shown());
        WriteInOneClockTick(file, WeakResults
            .Replace("\"ByRow\": 0", "\"ByRow\": 1", StringComparison.Ordinal)
            .Replace("\"Survivors\": 1", "\"Survivors\": 0", StringComparison.Ordinal));
        Assert.Equal((1, 0), Shown());
    }

    [Fact]
    public async Task AnExplorationDraftNeedsTheAuthorsResultAndCurrentSources()
    {
        const string source = """
            module Shop.Fees
            pure Fee(n: Integer): Integer {
              return n > 20 ? 12 : 5
              verify "low" {
                (10) == 5
              }
            }
            """;
        var path = Path.Combine(_root, "Weak.trulic");
        File.WriteAllText(path, source);
        var run = VerifyRunner.Run(_root);
        var config = new Compiler.Config.ExplorationConfig(Budget: 30);
        var checks = ProjectExploration.Run(run, config, default);
        var plan = ProjectExploration.Suggest(run, checks, [], config.Budget, default);
        ExplorationFeedback.Write(_root, run with { Searches = DocWorkEntries.Searches(checks, config, 42) },
            checks, [ExplorationFeedback.Describe(Assert.Single(plan.Choices), new DocMutationRedaction(run.Modules))]);

        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(_uri, source, version: 7);
        Task<List<CodeAction>> Drafts() => ActionsWithTitle(workspace, _uri, 2, "Add draft");
        var action = Assert.Single(await Drafts());
        Assert.Equal("Add draft `(21) == ___` for 1 new gap(s), then state the result", action.Title);
        Assert.Equal(7, Assert.Single(action.Edit!.DocumentChanges!).TextDocumentEdit!.TextDocument.Version);
        var (uri, edits) = Assert.Single(action.Edit!.DocumentEdits());
        Assert.Equal(_uri, uri.ToString());
        var draft = Apply(source, Assert.Single(edits));
        var newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        Assert.Equal(source.Replace("(10) == 5", $"(10) == 5{newline}    (21) == ___", StringComparison.Ordinal), draft);
        Assert.Equal(source, File.ReadAllText(path));

        var file = Path.Combine(_root, ExplorationFeedback.RelativePath);
        var original = File.ReadAllText(file);
        WriteInOneClockTick(file, original.Replace("(21)", "(12)", StringComparison.Ordinal));
        Assert.Empty(await Drafts());
        WriteInOneClockTick(file, original);
        Assert.Single(await Drafts());

        var completed = draft.Replace("___", "15", StringComparison.Ordinal);
        workspace.ReceiveText(_uri, completed, version: 8);
        Assert.Empty(await Drafts());
        workspace.UpdateDocument(_uri, completed, version: 8);
        Assert.Empty(await Drafts());
        File.WriteAllText(path, completed);
        Assert.Equal([VerificationState.Verified, VerificationState.Failed], VerifyRunner.Run(_root).Results.Select(r => r.State));
        File.WriteAllText(path, completed.Replace("? 12", "? 15", StringComparison.Ordinal));
        Assert.Equal([VerificationState.Verified, VerificationState.Verified], VerifyRunner.Run(_root).Results.Select(r => r.State));
    }

    [Fact]
    public async Task TheQuickFix_OnTheSurvivorsDiagnostic_InsertsTheInputZ3Found_WithABlankResult()
    {
        var workspace = Load();

        var action = Assert.Single(await ActionsAtAsync(workspace, _uri, lspLine: 5, Survivor()));

        Assert.Equal("Add verify row `(20) == ___` to ParcelFee, then state the result", action.Title);
        Assert.Equal(CodeActionKind.QuickFix, action.Kind);
        Assert.Equal(Describe(Survivor()), Describe(Assert.Single(action.Diagnostics!)));
        var (uri, edits) = Assert.Single(action.Edit!.DocumentEdits());
        Assert.Equal(_uri, uri.ToString());
        var edit = Assert.Single(edits);
        Assert.Equal(
            """
            module Examples.MutationUnderConstrained

            /// Flat shipping fee: parcels over 20 kg pay the bulk rate.
            pure ParcelFee(weightKg: Integer): Integer
            {
              return weightKg > 20 ? 12 : 5

              verify "Bulk and standard rates" {
                (30) == 12
                (10) == 5
                (20) == ___
              }
            }
            """.ReplaceLineEndings("\n"),
            Apply(WeakSource, edit));
    }

    [Fact]
    public async Task TheQuickFix_OnAnAliasOperandDrop_InsertsTheConstructorInput_WithABlankResult()
    {
        var source = """
            module Probe.AliasQuickFix

            type Percentage: Decimal
              check value >= 0.0 && value <= 1.0 rejects InvalidPercentage
              verify "range" {
                (0.0) == 0.0
              }

            pure Percentage(n: Integer): Integer
            {
              return n

              verify "identity" {
                (1) == 1
              }
            }
            """.ReplaceLineEndings("\n");
        var path = Path.Combine(_root, "Alias.trulic");
        File.WriteAllText(path, source);
        var uri = DocumentUri.From(path).ToString();
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, source);
        var modules = workspace.GetAnalyzedModules();
        const string target = "Probe.AliasQuickFix.Percentage";
        var hashes = MutationStatus.CurrentHashes(modules, target)!.Value;
        const string message = "Drop the upper bound and add its boundary row.";
        var results = $$"""
            {
              "SchemaVersion": "4",
              "Toolchain": "{{Trulic.Verification.TrulicVersion.ProofCacheKey}}",
              "Catalog": 13,
              "Declarations": {
                "{{target}}": {
                  "Logic": "{{hashes.Logic}}",
                  "Rows": "{{hashes.Rows}}",
                  "Variants": 1,
                  "Killed": 0,
                  "Equivalent": 0,
                  "Survivors": [{
                    "Op": "CheckOperandDrop",
                    "Edit": "value >= 0.0 && value <= 1.0 -> value >= 0.0",
                    "Occurrence": 1,
                    "Verdict": "Disproved",
                    "Witness": "value = 1.1",
                    "Row": "(1.1) rejects InvalidPercentage",
                    "Severity": "Error",
                    "Message": "{{message}}"
                  }]
                }
              }
            }
            """;
        File.WriteAllText(Path.Combine(_root, ".trulic", "mutation-results.json"), results);
        var survivor = Assert.Single(MutationStatus.Survivors(workspace, uri)).Diagnostic;

        var action = Assert.Single(await ActionsAtAsync(
            workspace, uri, survivor.Location.Line - 1,
            new LspDiagnostic
            {
                Range = new LspRange(
                    new Position(survivor.Location.Line - 1, survivor.Location.Column - 1),
                    new Position(survivor.Location.Line - 1, survivor.Location.Column - 1)),
                Severity = OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error,
                Code = Trulic.Compiler.Diagnostics.DiagnosticCodes.IndistinguishableMutationVariant,
                Source = "trulic",
                Message = message,
            }));

        Assert.Equal("Add verify row `(1.1) == ___` to Percentage, then state the result", action.Title);
        var (_, edits) = Assert.Single(action.Edit!.DocumentEdits());
        Assert.Equal(
            """
            module Probe.AliasQuickFix

            type Percentage: Decimal
              check value >= 0.0 && value <= 1.0 rejects InvalidPercentage
              verify "range" {
                (0.0) == 0.0
                (1.1) == ___
              }

            pure Percentage(n: Integer): Integer
            {
              return n

              verify "identity" {
                (1) == 1
              }
            }
            """.ReplaceLineEndings("\n"),
            Apply(source, Assert.Single(edits)));
    }

    [Theory]
    [InlineData(3)]  // the header line, `pure ParcelFee(...)`
    [InlineData(5)]  // the line of the surviving edit, `weightKg > 20`
    public async Task TheQuickFix_IsNotOffered_WithoutTheSurvivorsDiagnostic(int lspLine)
    {
        var workspace = Load();

        Assert.Empty(await ActionsAtAsync(workspace, _uri, lspLine));
    }

    [Fact]
    public async Task TheQuickFix_IsNotOffered_OnceTheDeclarationChangedSinceTheBuild()
    {
        var workspace = Load();
        workspace.OpenDocument(_uri, WeakSource.Replace("? 12 :", "? 13 :", StringComparison.Ordinal));

        Assert.Empty(await ActionsAtAsync(workspace, _uri, lspLine: 5, Survivor()));
    }

    private static string Insert(string source, string row)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///insert.trulic", source);
        var tree = Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source);
        var function = Trulic.Compiler.Syntax.Views.ModuleSyntax.Of(tree)!.Declarations
            .OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>().Single();
        var edit = VerifyRowInsertion.For(tree, function, row)!.Value;
        return Apply(source, LspTextEdits.From(tree.Lines, edit));
    }

    [Fact]
    public void TheRow_OpensABoundaryBlock_BeforeTheBody_WhenTheFunctionHasNone()
    {
        Assert.Equal(
            """
            module Test.Insert

            pure Halve(n: Integer): Integer
                check n >= 0 rejects HalveError.Negative
            {
                return n / 2

                verify "boundary" {
                    (0) == 0
                }
            }
            """.ReplaceLineEndings("\n"),
            Insert(
                """
                module Test.Insert

                pure Halve(n: Integer): Integer
                    check n >= 0 rejects HalveError.Negative
                {
                    return n / 2
                }
                """.ReplaceLineEndings("\n"),
                "(0) == 0"));
    }

    [Fact]
    public void TheRow_KeepsTheBodyBraceOnTheHeaderLine()
    {
        Assert.Equal(
            """
            module Test.Insert

            pure Halve(n: Integer): Integer {
              return n / 2

              verify "boundary" {
                (0) == 0
              }
            }
            """.ReplaceLineEndings("\n"),
            Insert(
                """
                module Test.Insert

                pure Halve(n: Integer): Integer {
                  return n / 2
                }
                """.ReplaceLineEndings("\n"),
                "(0) == 0"));
    }

    [Fact]
    public void TheRow_BreaksAOneLineVerifyBlock()
    {
        Assert.Equal(
            """
            module Test.Insert

            pure Halve(n: Integer): Integer
            {
              return n / 2

              verify "halves" {
                (4) == 2
                (0) == 0
              }
            }
            """.ReplaceLineEndings("\n"),
            Insert(
                """
                module Test.Insert

                pure Halve(n: Integer): Integer
                {
                  return n / 2

                  verify "halves" { (4) == 2 }
                }
                """.ReplaceLineEndings("\n"),
                "(0) == 0"));
    }
}
