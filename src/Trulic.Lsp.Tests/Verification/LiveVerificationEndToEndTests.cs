using System.Collections.Concurrent;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
using Trulic.Testing;
using Trulic.Verification;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// End-to-end LSP-side verification flow: workspace edit → coordinator →
/// scheduler → driver → state store → publisher notification → CodeLens
/// title + diagnostic projection. Lock the integration shape so refactors
/// inside individual layers don't break the contract the VSCode extension
/// observes.
/// </summary>
public class LiveVerificationEndToEndTests
{
    private sealed class RecordingPublisher : ILiveDecorationPublisher
    {
        public ConcurrentQueue<LiveDecorationsParams> Notifications { get; } = new();
        public void Publish(LiveDecorationsParams payload) => Notifications.Enqueue(payload);
    }

    [Fact]
    public async Task FailedBoundary_InAnotherFileWithholdsTheFixUntilRepair()
    {
        const string alias = """
            module Dx.Check
            error Fault { Bad }
            type Item: Integer check value > 0 rejects Fault.Bad
              verify "alias" {
                (2) == 3
                (0) rejects Fault.Bad
              }
            """;
        var rates = Parse("""
            module Dx.Fee
            pure Fee(rush: Boolean): Integer
            {
              return rush ? 12 : 5

              verify "standard" { (false) == 5 }
            }
            """);
        var changed = new ConcurrentQueue<string>();
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null,
            onResultsChanged: changed.Enqueue);
        await coordinator.OnDocumentChangedAsync("rates.trulic", rates);
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
        changed.Clear();
        await coordinator.OnDocumentChangedAsync("item.trulic", Parse(alias));
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
        Assert.Contains("rates.trulic", changed);
        var missing = Assert.Single(coordinator.ExtraDiagnosticsForFile("rates.trulic"), d => d.Code == "TRULIC3005");
        Assert.Equal("Fee: then branch of `rush ? …` (line 4) is reached by no verify row", missing.Message);
        Assert.Null(missing.SuggestedRow);
        var failure = Assert.Single(VerifyDiagnosticsConverter.Convert(coordinator.States.SnapshotForFile("item.trulic")),
            d => d.Code == "TRULIC3010");
        Assert.Equal("Item \"alias\" row 1 `2 == 3`. Item selected the true side of check `value > 0` at 3:26: expected: 3 — actual:   2", failure.Message);
        changed.Clear();
        await coordinator.OnDocumentChangedAsync("item.trulic", Parse(alias.Replace("== 3", "== 2", StringComparison.Ordinal)));
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
        Assert.Contains("rates.trulic", changed);
        Assert.NotNull(Assert.Single(coordinator.ExtraDiagnosticsForFile("rates.trulic"), d => d.Code == "TRULIC3005").SuggestedRow);
    }

    [Theory]
    [InlineData("match n { < 0 => true, _ => false }", "arm `< 0 => true`", 20)]
    [InlineData("match (n, n) { (< 0, _) => true, (_, _) => false }", "table row `(< 0, _) => true`", 25)]
    public async Task FailedBoundary_FollowsPrivateDecisionAcrossEdits(string decision, string arm, int column)
    {
        const string uri = "rates.trulic";
        var source = $$"""
            module Dx.Rates
            pure Band(n: Integer): Boolean
            {
              return Below(n)

              verify "boundary" {
                (-1) == false
                (0) == false
              }
            }
            private pure Below(n: Integer): Boolean
            { return {{decision}} }
            """;
        var workspace = new TrulicWorkspace();
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        workspace.OpenDocument(uri, source);
        async Task<string[]> Errors(string text)
        {
            workspace.UpdateDocument(uri, text);
            await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);
            await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
            return [.. TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri)
                .Where(d => d.Code?.String is "TRULIC3010" or "TRULIC3005")
                .Select(d => $"{d.Code?.String} {d.Range.Start.Line + 1}:{d.Range.Start.Character + 1} {d.Message}")];
        }
        string Failure(int line) => $"TRULIC3010 7:5 Band \"boundary\" row 1 (n = -1). Below selected {arm} at {line}:{column}: expected: false — actual:   true";
        string Missing(int line) => $"TRULIC3005 {line}:{column} Below: {arm} (line {line}) needs passing evidence. Band \"boundary\" row 1 at 7:5 reached it and failed.";
        Assert.Equal([Failure(12), Missing(12)], await Errors(source));
        var moved = source.Replace("{ return " + decision, "\n{ return " + decision, StringComparison.Ordinal);
        Assert.Equal([Failure(13), Missing(13)], await Errors(moved));
        var mixed = moved.Replace("(0) == false", "(-2) == true\n    (0) == false", StringComparison.Ordinal);
        Assert.Equal([Failure(14)], await Errors(mixed));
        Assert.Empty(await Errors(mixed.Replace("(-1) == false", "(-1) == true", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("match s { Status.Open => 1, _ => 4 }", 38)]
    [InlineData("match (s, s) { (Status.Open, _) => 1, (_, _) => 4 }", 48)]
    public async Task EnumFallback_FollowsTheCheckAcrossEdits(string decision, int column)
    {
        const string uri = "score.trulic";
        var workspace = new TrulicWorkspace();
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        var source = $$"""
            module M
            enum Status { Open, Closed }
            error E { Invalid }
            pure Score(s: Status): Integer
              rejects E check s != Status.Closed rejects E.Invalid
            {
              return {{decision}}

              verify "scores" {
                (Status.Open) == 1
                (Status.Closed) rejects E.Invalid
              }
            }
            """;
        workspace.OpenDocument(uri, source);
        async Task<(string?, int, int)[]> Errors(string text)
        {
            workspace.UpdateDocument(uri, text);
            await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);
            await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
            return [.. TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri)
                .Where(d => d.Severity == OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error)
                .Select(d => (d.Code?.String, d.Range.Start.Line + 1, d.Range.Start.Character + 1))];
        }

        Assert.Empty(await Errors(source));
        var open = source.Replace("rejects E check s != Status.Closed rejects E.Invalid", "", StringComparison.Ordinal)
            .Replace("(Status.Closed) rejects E.Invalid", "", StringComparison.Ordinal);
        Assert.Equal([("TRULIC3005", 7, column)], await Errors(open));
        Assert.Empty(await Errors(source));
    }

    [Theory]
    [InlineData("match s { Stat.Open => 1, Stat.Closed => 3, _ => 4 }", 54)]
    [InlineData("match (s, s) { (Stat.Open, _) => 1, (Stat.Closed, _) => 3, (_, _) => 4 }", 69)]
    public async Task NestedCheck_FollowsTheAliasAcrossImportAndRowEdits(string decision, int column)
    {
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync("lib.trulic", Parse("""
            module Hf.Lib
            enum Status { Open, Pending, Closed }
            type Stat: Status
            """));
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);

        async Task<(string, int, int)[]> Errors(string imports, string contract, string row)
        {
            await coordinator.OnDocumentChangedAsync("app.trulic", Parse($$"""
                module Hf.App
                import Hf.Lib { {{imports}} }
                error E { Invalid }
                pure Score(s: Stat): Integer
                  {{contract}}
                {
                  return {{decision}}

                  verify "scores" {
                    (Stat.Open) == 1
                    (Stat.Closed) == 3
                    {{row}}
                  }
                }
                """));
            await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
            return [.. coordinator.ExtraDiagnosticsForFile("app.trulic")
                .Where(d => d.Code is "TRULIC3005" or "TRULIC3022" or "TRULIC3027")
                .Select(d => (d.Code, d.Location.Line, d.Location.Column))];
        }

        const string check = "rejects E check match s { Stat.Pending => false, _ => true } rejects E.Invalid";
        const string rejection = "(Stat.Pending) rejects E.Invalid";
        Assert.Empty(await Errors("Stat, Status", check, rejection));
        Assert.Empty(await Errors("Stat", check, rejection));
        Assert.Equal([("TRULIC3005", 7, column)], await Errors("Stat", "", ""));
        Assert.Empty(await Errors("Stat", "", "(Stat.Pending) == 4"));
        Assert.Empty(await Errors("Stat", check, rejection));
    }

    [Fact]
    public async Task FailingEdit_PropagatesEnd_To_End_Through_All_Layers()
    {
        // 1. Spin up the coordinator + capture notifications.
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        var module = Parse("""
            module E2E.Verify

            pure F(n: Integer): Integer
            {
              return n + 100

              verify "F basic" {
                (2) == 4
              }
            }
            """);

        // 2. Drive through the document-change pipeline.
        await coordinator.OnDocumentChangedAsync("e2e.trulic", module);

        // 3. The notification carries one failed decoration row.
        var notification = Assert.Single(publisher.Notifications);
        Assert.Equal("e2e.trulic", notification.Uri);
        var failed = Assert.Single(notification.Decorations, d => d.State == LiveDecorationState.Failed);
        Assert.Contains("F_", failed.EntryName, StringComparison.Ordinal);

        // 4. The state store carries the same row.
        var stored = coordinator.States.TryGet("e2e.trulic", failed.EntryName);
        Assert.NotNull(stored);
        Assert.Equal(VerificationState.Failed, stored!.State);

        // 5. The CodeLens provider renders the short state-word form.
        var lens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module.Module, "e2e.trulic", coordinator.States));
        Assert.Equal("F", lens.FunctionName);
        Assert.Equal("1 failed", lens.Title);

        // 6. The diagnostics converter projects it to TRULIC3010 (VerifyFailed,
        // the executed-failure code) / Error — not TRULIC3001, which is the
        // static "missing happy-path verify" finding.
        var diag = VerifyDiagnosticsConverter.Convert(stored);
        Assert.NotNull(diag);
        Assert.Equal("TRULIC3010", diag!.Code);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error, diag.Severity);
    }

    [Fact]
    public async Task PassingEdit_LeavesNoFailureDiagnostic_AndShowsVerifiedLens()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        var module = Parse("""
            module E2E.Pass

            pure G(n: Integer): Integer
            {
              return n * 2

              verify "G basic" {
                (2) == 4
              }
            }
            """);

        await coordinator.OnDocumentChangedAsync("e2e-pass.trulic", module);

        var notification = Assert.Single(publisher.Notifications);
        var verified = Assert.Single(notification.Decorations);
        Assert.Equal(LiveDecorationState.Verified, verified.State);

        var lens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module.Module, "e2e-pass.trulic", coordinator.States));
        Assert.Equal("verified", lens.Title);

        var diag = VerifyDiagnosticsConverter.Convert(
            coordinator.States.TryGet("e2e-pass.trulic", verified.EntryName)!);
        Assert.Null(diag);
    }

    [Theory]
    [InlineData("match k { < 20 => 5, > 20 => 12 }", ModuleVcClaim.DecisionTableCoverage,
        "match in `Fee` is not exhaustive: no arm matches k = 20")]
    [InlineData("match (k, k) { (< 20, _) => 5, (> 20, _) => 12 }", ModuleVcClaim.DecisionTableCoverage,
        "decision table in `Fee` is not exhaustive: no row matches k = 20, k = 20")]
    [InlineData("match k { _ when k < 20 => 5, _ when k > 20 => 12 }", ModuleVcClaim.MatchExhaustivenessUnderGuards,
        "match in `Fee` has uncovered input under guards (subject: Integer)")]
    [InlineData("match k { < 20 => 5, > 20 => 12 }", ModuleVcClaim.DecisionTableCoverage, null)]
    [InlineData("match (k, k) { (< 20, _) => 5, (> 20, _) => 12 }", ModuleVcClaim.DecisionTableCoverage, null)]
    public async Task DecisionCoverageReachesProblemsUntilRepaired(string decision, ModuleVcClaim kind, string? gap)
    {
        const string uri = "e2e-decision.trulic";
        var source = gap is null ? $$"""
            module Audit.Bands
            pure Fees(ks: List<Integer>): List<Integer>
            {
              return ks.filter(k => k != 20).map(k => {{decision}})

              verify "rates" { ([19, 21, 20]) == [5, 12] }
            }
            """ : $$"""
            module Audit.Bands
            pure Fee(k: Integer): Integer
            {
              return {{decision}}

              verify "rates" { (19) == 5
                (21) == 12 }
            }
            """;
        var configPath = Path.GetTempFileName();
        try
        {
            File.WriteAllText(configPath, """
                { "diagnostics": { "TRULIC2030": "none", "TRULIC3027": "none" }, "verify": { "failOn": [] } }
                """);
            var (config, warnings) = TrulicProjectConfigLoader.Load(configPath);
            Assert.Equal("TRULIC4006", Assert.Single(warnings).Code);
            var workspace = new TrulicWorkspace { ProjectConfig = config };
            workspace.OpenDocument(uri, source);
            using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: () => config);
            await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);
            await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
            var claim = Assert.Single(coordinator.States.SnapshotForFile(uri), r => r.Claim == kind);
            Assert.Equal(gap is null ? VerificationState.Refused : VerificationState.Failed, claim.State);
            var diagnostic = Assert.Single(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri),
                d => d.Code?.String == "TRULIC3027");
            Assert.Equal("Error", diagnostic.Severity.ToString());
            Assert.Equal(gap is null ? (3, 42) : (3, 9), (diagnostic.Range.Start.Line, diagnostic.Range.Start.Character));
            Assert.Equal(gap is null
                ? "Cannot establish decision coverage. The verifier cannot determine which inputs reach this decision."
                    + "\nAdd an unguarded wildcard (_) fallback for all inputs."
                : gap + "\nCover the missing input or restrict the admitted inputs.", diagnostic.Message);

            var repaired = gap is null ? decision.Replace("> 20", "_", StringComparison.Ordinal)
                : decision.Replace("> 20", ">= 20", StringComparison.Ordinal);
            workspace.UpdateDocument(uri, source.Replace(decision, repaired, StringComparison.Ordinal));
            await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);
            await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
            var results = coordinator.States.SnapshotForFile(uri);
            Assert.Contains(results, r => r.EntryName.Contains("rates", StringComparison.Ordinal)
                && r.State == VerificationState.Verified);
            Assert.DoesNotContain(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri),
                d => d.Code?.String == "TRULIC3027");
        }
        finally
        {
            File.Delete(configPath);
        }
    }

    [Fact]
    public async Task ForallFilter_TheProblemsPanelPointsAtTheFailedCalculation()
    {
        const string uri = "e2e-filter.trulic";
        const string source = """
            module E2E.Filter
            pure Id(n: Integer): Integer
            {
              return n

              verify "one" { (1) == 1 }
              verify "all" forall (n) where n * n >= 0 { (n) == n }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);
        using var coordinator = new LiveVerificationCoordinator(
            new RecordingPublisher(), collectProofEvidence: true, configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);
        await WaitUntilAsync(() => coordinator.States.SnapshotForFile(uri).Any(r =>
            r.EntryName == "forall_Id_all" && r.CrossCheck is not null));

        var claim = Assert.Single(coordinator.States.SnapshotForFile(uri), r => r.EntryName == "forall_Id_all");
        Assert.Equal(VerificationState.Failed, claim.State);
        Assert.Null(claim.ProofEvidence);
        var diagnostic = Assert.Single(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri));
        Assert.Equal("TRULIC3026", diagnostic.Code?.String);
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal((6, 32), (diagnostic.Range.Start.Line, diagnostic.Range.Start.Character));
        Assert.Equal(claim.Message, diagnostic.Message);
    }

    [Fact]
    public async Task VacuousProof_ReachesTheProblemsWireAsTrulic3025()
    {
        const string uri = "e2e-vacuous.trulic";
        const string source = """
            module E2E.Vacuous

            pure Identity(n: Integer): Integer
            {
              return n

              verify "identity" { (1) == 1 }
              verify "contradictory domain" forall (n) where n > 0 && n < 0 {
                (n) == n
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(
            publisher, collectProofEvidence: true, configuredSeverities: null);

        await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);
        await WaitUntilAsync(() => coordinator.States.SnapshotForFile(uri).Any(r =>
            r.EntryName.StartsWith("forall_", StringComparison.Ordinal) && r.CrossCheck is not null));

        var proof = Assert.Single(coordinator.States.SnapshotForFile(uri), r =>
            r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Unverified, proof.State);
        Assert.Null(proof.ProofEvidence);
        // The editor runs the same check of the proof as `trulic compile`
        // (#1049): no input reaches the domain, so the Problems panel shows
        // the error TRULIC3025, in place of the TRULIC3018 note.
        Assert.Equal(CrossCheckKind.EmptyDomain, proof.CrossCheck?.Kind);
        var diagnostic = Assert.Single(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri));
        Assert.Equal("TRULIC3025", diagnostic.Code?.String);
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error,
            diagnostic.Severity);
        Assert.Equal(
            "Forall claim on `E2E.Vacuous.Identity`: no input reaches assertion 1. "
            + "Check the assertion's arguments, the `where` clause and the function's checks",
            diagnostic.Message);
    }

    [Fact]
    public async Task OptedInProof_AfterLineShift_RefreshesNestedEvidenceLocations()
    {
        const string uri = "e2e-vacuous-shift.trulic";
        const string source = """
            module E2E.VacuousShift

            pure Identity(n: Integer): Integer
            {
              return n

              verify "identity" { (1) == 1 }
              verify "positive" forall (n) where n > 0 {
                (n) > 0
              }
            }
            """;
        var cacheRoot = Path.Combine(Path.GetTempPath(), "trulic-lsp-evidence-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cacheRoot);
        try
        {
            var workspace = new TrulicWorkspace();
            workspace.OpenDocument(uri, source);
            var publisher = new RecordingPublisher();
            using var coordinator = new LiveVerificationCoordinator(
                publisher, cacheRoot: cacheRoot, collectProofEvidence: true, configuredSeverities: null);

            await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);
            await WaitUntilAsync(() => coordinator.States.SnapshotForFile(uri).Any(r =>
                r.EntryName.StartsWith("forall_", StringComparison.Ordinal) && r.ProofEvidence is not null));
            var before = Assert.Single(coordinator.States.SnapshotForFile(uri), r =>
                r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
            var beforeObligation = Assert.Single(before.ProofEvidence!.Obligations);
            var beforeAssumption = Assert.Single(beforeObligation.CoreAssumptions);

            const int shift = 2;
            workspace.UpdateDocument(uri, new string('\n', shift) + source);
            await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);
            await WaitUntilAsync(() => coordinator.States.SnapshotForFile(uri).Any(r =>
                r.EntryName.StartsWith("forall_", StringComparison.Ordinal)
                && r.ProofEvidence?.Obligations.Single().Line == beforeObligation.Line + shift));
            var after = Assert.Single(coordinator.States.SnapshotForFile(uri), r =>
                r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
            var afterObligation = Assert.Single(after.ProofEvidence!.Obligations);
            var afterAssumption = Assert.Single(afterObligation.CoreAssumptions);

            Assert.Equal(before.Line + shift, after.Line);
            Assert.Equal(beforeObligation.Line + shift, afterObligation.Line);
            Assert.Equal(beforeAssumption.Line + shift, afterAssumption.Line);
        }
        finally
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }

    [Fact]
    public async Task DefaultCoordinator_StripsEvidenceWrittenByOptedInCliRun()
    {
        const string source = """
            module E2E.CacheProjection

            pure Identity(n: Integer): Integer
            {
              return n

              verify "identity" { (1) == 1 }
              verify "positive" forall (n) where n > 0 {
                (n) > 0
              }
            }
            """;
        var cacheRoot = Path.Combine(Path.GetTempPath(), "trulic-lsp-cache-projection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cacheRoot);
        try
        {
            var file = Path.Combine(cacheRoot, "Module.trulic");
            File.WriteAllText(file, source);
            var optedInConfig = new TrulicProjectConfig(
                new Dictionary<string, string>(),
                new Dictionary<string, ConfigSeverityOverride>(),
                Verify: new VerifyConfig(CollectProofEvidence: true));
            var seeded = VerifyRunner.RunFiles([file], cacheRoot: cacheRoot, config: optedInConfig);
            Assert.NotNull(Assert.Single(seeded.Results, r =>
                r.EntryName.StartsWith("forall_", StringComparison.Ordinal)).ProofEvidence);

            var workspace = new TrulicWorkspace();
            workspace.OpenDocument(file, source);
            var publisher = new RecordingPublisher();
            using var coordinator = new LiveVerificationCoordinator(publisher, cacheRoot: cacheRoot, configuredSeverities: null);
            await coordinator.OnDocumentChangedAsync(file, workspace.GetDocumentSource(file)!);
            await WaitUntilAsync(() => coordinator.States.SnapshotForFile(file).Any(r =>
                r.EntryName.StartsWith("forall_", StringComparison.Ordinal)));

            var proof = Assert.Single(coordinator.States.SnapshotForFile(file), r =>
                r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
            Assert.Equal(VerificationState.Verified, proof.State);
            Assert.Null(proof.Message);
            Assert.Null(proof.ProofEvidence);
            Assert.DoesNotContain(
                TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, file),
                diagnostic => diagnostic.Code == "TRULIC3018");
        }
        finally
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }

    [Fact]
    public async Task FailingVerify_ReachesTheMergedPublishWire_NotJustTheConverter()
    {
        // The "converter exists but isn't wired" bug class: a failing verify was
        // projected correctly by VerifyDiagnosticsConverter yet never reached
        // textDocument/publishDiagnostics. Drive a real edit through BOTH the
        // workspace and the coordinator, then assert the actual merged publish
        // payload (TrulicLanguageServer.BuildMergedDiagnostics — the single path
        // to publishDiagnostics) carries the failed-verify diagnostic.
        const string uri = "wire.trulic";
        const string source = """
            module E2E.Wire

            pure F(n: Integer): Integer
            {
              return n + 100

              verify "F basic" {
                (2) == 4
              }
            }
            """;

        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var module = workspace.GetDocumentSource(uri);
        Assert.NotNull(module);
        await coordinator.OnDocumentChangedAsync(uri, module!);

        var merged = TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri);

        // The failed verify must be present as TRULIC3010 (VerifyFailed) — the
        // executed-failure code — proving the projection is wired into publish.
        Assert.Contains(merged, d => d.Code == "TRULIC3010");
        // And the parse path stays clean (no spurious parse diagnostics here).
        Assert.DoesNotContain(merged, d => d.Code == "TRULIC3001");
    }

    [Fact]
    public async Task PassingVerify_PublishesNoVerificationDiagnostic_OnTheWire()
    {
        const string uri = "wire-pass.trulic";
        const string source = """
            module E2E.WirePass

            pure G(n: Integer): Integer
            {
              return n * 2

              verify "G basic" {
                (2) == 4
              }
            }
            """;

        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);

        var merged = TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri);

        // A passing verify contributes no TRULIC3xxx verification diagnostic to
        // the wire (it's communicated via the decoration channel only).
        Assert.DoesNotContain(merged, d => d.Code?.ToString()?.StartsWith("TRULIC3", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task Trulic3005_SurvivesClosingTheImportedFilesTab()
    {
        // The TRULIC3005 resolution closure must come from the WORKSPACE's
        // parsed file set, not from which tabs happen to be open. Here A
        // imports B and genuinely shares a trace between two rows, so the
        // checker must report TRULIC3005 — and `trulic compile` does so
        // regardless of any editor state. Closing B's tab removes B from the
        // coordinator's open-document mirror; if that mirror is also the
        // resolution closure, A's import stops resolving, the transitive
        // resolvability gate declines, and the diagnostic silently vanishes
        // while the CLI still reports it.
        const string appUri = "wire-close-app.trulic";
        const string libUri = "wire-close-lib.trulic";
        const string libSource = "module Wire.CloseLib\n\ntype Flag: Boolean\n";
        const string appSource =
            "module Wire.CloseApp\n\nimport Wire.CloseLib { Flag }\n\n"
            + "pure Classify(n: Flag, k: Integer): Integer\n"
            + "{\n"
            + "  if (k > 100) { return 4; }\n"
            + "  if (k > 50)  { return 3; }\n"
            + "  if (k > 25)  { return 2; }\n"
            + "  return match n {\n"
            + "    true => 1\n"
            + "    false => 0\n"
            + "  };\n"
            + "\n"
            + "  verify \"row 1\" {\n    (true, 10) == 1\n  }\n"
            + "\n"
            + "  verify \"row 2\" {\n    (true, 10) == 1\n  }\n"
            + "}\n";

        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(libUri, libSource);
        workspace.MarkDocumentSaved(libUri); // disk-backed: survives the close
        workspace.OpenDocument(appUri, appSource);

        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(libUri, workspace.GetDocumentSource(libUri)!);
        await coordinator.OnDocumentChangedAsync(appUri, workspace.GetDocumentSource(appUri)!);

        // Premise: with both documents open, the shortfall is on the wire,
        // once the dead-outcome entry that runs the rows has answered.
        await WaitUntilAsync(() => TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, appUri)
            .Any(d => d.Code == "TRULIC3005"));

        // Close B's tab exactly as the DidClose handler does: the workspace
        // reverts to the disk-backed parse (B stays in the parsed set), the
        // coordinator drops it from the open-document mirror.
        workspace.CloseDocument(libUri);
        await coordinator.OnDocumentClosedAsync(libUri);

        // The diagnostic must STILL be present: nothing about A changed, and
        // the workspace can still resolve A's import.
        Assert.Contains(
            TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, appUri),
            d => d.Code == "TRULIC3005");
    }

    [Fact]
    public async Task ImportTheWorkspaceCannotSee_SaysSoOnTheWire_RatherThanGoingQuiet()
    {
        // A transitive import can be absent even when the workspace has both open files.
        const string appUri = "wire-absent-app.trulic";
        const string libUri = "wire-absent-lib.trulic";
        const string libSource =
            "module Wire.AbsentLib\n\nimport Wire.NotInThisWorkspace\n\ntype Flag: Boolean\n";
        const string appSource =
            "module Wire.AbsentApp\n\nimport Wire.AbsentLib { Flag }\n\n"
            + "pure Classify(n: Flag, k: Integer): Integer\n"
            + "{\n"
            + "  if (k > 100) { return 4; }\n"
            + "  if (k > 50)  { return 3; }\n"
            + "  if (k > 25)  { return 2; }\n"
            + "  return match n {\n"
            + "    true => 1\n"
            + "    false => 0\n"
            + "  };\n"
            + "\n"
            + "  verify \"row 1\" {\n    (true, 10) == 1\n  }\n"
            + "\n"
            + "  verify \"row 2\" {\n    (true, 10) == 1\n  }\n"
            + "}\n";

        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(libUri, libSource);
        workspace.OpenDocument(appUri, appSource);

        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(libUri, workspace.GetDocumentSource(libUri)!);
        await coordinator.OnDocumentChangedAsync(appUri, workspace.GetDocumentSource(appUri)!);
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);

        var appDiagnostics = TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, appUri);

        // The two verify rows run immediately. The two match arms have background reach checks.
        var locations = new[] { (11, 5), (12, 5), (16, 5), (20, 5) };
        Assert.Equal(locations, appDiagnostics.Select(d => (d.Range.Start.Line + 1, d.Range.Start.Character + 1)).Order());
        Assert.All(appDiagnostics, d =>
        {
            Assert.Equal("TRULIC3010", d.Code?.String);
            Assert.Equal("verification could not run: Module 'Wire.NotInThisWorkspace' not found", d.Message);
        });

        var states = coordinator.States.SnapshotForFile(appUri);
        Assert.Equal(locations, states.Select(r => (r.Line, r.Column)).Order());
        Assert.All(states, r => Assert.Equal(VerificationState.Unverified, r.State));
    }

    [Fact]
    public async Task FailedExamples_HideProtectedValuesAndKeepPublicFailuresOnTheSameFunction()
    {
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync("lib.trulic", Parse("""
            module Audit.Lib
            tag Secret
            shape Item {
                @Secret V: Integer
                example One { V: 93847162 }
            }
            """));
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
        await coordinator.OnDocumentChangedAsync("use.trulic", Parse("""
            module Audit.Use
            import Audit.Lib as L
            pure Read(n: Integer): Integer
            {
                return n

                verify "read" {
                    (L.Item.One.V) == 93847165
                    (24) == 25
                    (24) == Item.One.V
                }
            }
            """));
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
        var failures = VerifyDiagnosticsConverter.Convert(coordinator.States.SnapshotForFile("use.trulic"));
        Assert.Equal([
            "Read \"read\" row 1 ([redacted]): expected: [redacted] — actual:   [redacted]",
            "Read \"read\" row 2 (n = 24): expected: 25 — actual:   24",
            "Read \"read\" row 3 ([redacted]): expected: [redacted] — actual:   [redacted]",
        ], failures.OrderBy(d => d.Location.Line).Select(d => d.Message));
    }

    /// <summary>The Problems panel and the decorations show no value of a shape with a tag: an alias over it reads as
    /// its name, and a redacting tag hides the input.</summary>
    [Fact]
    public async Task AFailedExampleOverATaggedShape_ShowsNoValue()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync("alias.trulic", Parse("""
            module Audit.Alias
            tag PII
            tag Secret redacts
            @PII
            shape Card { Pin: Integer }
            type CardView: Card
            @Secret
            shape Key { Code: Integer }
            shape Open { Pin: Integer }
            type OpenView: Open
            pure Read(card: CardView): Integer
            {
                return 1

                verify "read" { (Card { Pin: 93847162 }) == 2 }
            }
            pure Turn(key: Key): Integer
            {
                return 1

                verify "turn" { (Key { Code: 93847162 }) == 2 }
            }
            pure Show(open: OpenView): Integer
            {
                return 1

                verify "show" { (Open { Pin: 24 }) == 2 }
            }
            """));
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
        var failures = VerifyDiagnosticsConverter.Convert(coordinator.States.SnapshotForFile("alias.trulic"));
        Assert.Equal([
            "Read \"read\" row 1 (card = <redacted CardView>): expected: 2 — actual:   1",
            "Turn \"turn\" row 1 ([redacted]): expected: [redacted] — actual:   [redacted]",
            "Show \"show\" row 1 (open = Open { Pin = 24 }): expected: 2 — actual:   1",
        ], failures.OrderBy(d => d.Location.Line).Select(d => d.Message));
        Assert.DoesNotContain("93847162", System.Text.Json.JsonSerializer.Serialize(publisher.Notifications), StringComparison.Ordinal);
    }

    /// <summary>The Problems panel and the decorations keep a claim's failure and replay outcome, and leave out a
    /// counterexample that a protected value decides, across edits to the tag (#1944).</summary>
    [Fact]
    public async Task AProtectedValueThatDecidesAClaim_StaysOutOfTheProblemsPanelAndTheDecorations()
    {
        const string uri = "keys.trulic";
        static string Source(string tag) => $$"""
            module Demo.Keys
            {{tag}}
            pure Pin(): @Credential Integer {
                return 917333
                verify "pin" { () == 917333 }
            }
            pure Scale(n: Integer): Integer {
                return n == Pin() + 5 ? n * 9223372036854775 : 0
                verify "one" { (1) == 0 }
                verify "positive" forall (n) where n > 0 { (n) >= 0 }
            }
            """;
        var workspace = new TrulicWorkspace();
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        async Task<string[]> Show(string tag, string expected)
        {
            workspace.UpdateDocument(uri, Source(tag));
            await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);
            await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
            await WaitUntilAsync(() => coordinator.States.SnapshotForFile(uri).Any(r =>
                r.EntryName == "forall_Scale_positive" && r.Message?.EndsWith(expected, StringComparison.Ordinal) == true));
            var claim = Assert.Single(coordinator.States.SnapshotForFile(uri), r => r.EntryName == "forall_Scale_positive");
            var decorations = System.Text.Json.JsonSerializer.Serialize(publisher.Notifications);
            publisher.Notifications.Clear();
            return [.. TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri)
                .Where(d => d.Code?.String == "TRULIC3026").Select(d => d.Message),
                claim.CrossCheck!.Detail, decorations.Contains("917338", StringComparison.Ordinal) ? "decorated" : "undecorated"];
        }

        workspace.OpenDocument(uri, Source("tag Credential redacts"));
        const string withheld = "arithmetic overflow is reachable — counter-example: [redacted]";
        string[] hidden = [withheld, "Z3's counterexample fails when run: [redacted]", "undecorated"];
        Assert.Equal(hidden, await Show("tag Credential redacts", "[redacted]"));
        Assert.Equal([
            "arithmetic overflow is reachable — counter-example: n = 917338",
            "Z3's counterexample fails when run: defect (arithmetic overflow): the result exceeds the Integer range; n = 917338",
            "decorated",
        ], await Show("tag Credential", "n = 917338"));
        Assert.Equal(hidden, await Show("tag Credential redacts", "[redacted]"));
    }

    [Fact]
    public async Task AnUnexpectedHandledRejection_HidesTheActualValueUntilTheTagIsRemoved()
    {
        const string uri = "probe.trulic";
        const string source = """
            module Probe.Guard
            tag Secret
            @Secret
            const Key: String = "KEY5550001"
            error Fault { Leak(Code: String) }
            error Refusal { Wrap(Code: String) }

            private pure Check(n: Integer): Integer
              rejects Fault
              check n > 0 rejects Fault.Leak(Key)
            {
              return n
            }

            pure Relay(n: Integer): Integer
              rejects Refusal
            {
              return match Check(n) {
                Leak(c) => reject Refusal.Wrap(c)
                v => v
              }

              verify "relay" {
                (-1) rejects Refusal.Wrap("KEY5550001")
                (0) == 1
                (1) == 1
              }
            }
            """;
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        async Task<string[]> Failures(string text)
        {
            await coordinator.OnDocumentChangedAsync(uri, Parse(text));
            await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
            var rows = coordinator.States.SnapshotForFile(uri);
            return [.. VerifyDiagnosticsConverter.Convert(rows.Where(r => r.State == VerificationState.Failed))
                .Select(d => d.Message)];
        }

        Assert.Equal([
            "Relay \"relay\" row 2 ([redacted]). Relay selected [redacted] at 19:5. Check selected [redacted] at 10:9: expected: [redacted] — actual:   [redacted]",
        ], await Failures(source));
        Assert.Empty(await Failures(source.Replace("(0) == 1", "(0) rejects Refusal.Wrap(\"KEY5550001\")", StringComparison.Ordinal)));
        Assert.Contains("KEY5550001", Assert.Single(await Failures(source.Replace("@Secret", "", StringComparison.Ordinal))), StringComparison.Ordinal);
    }

    private static SourceModule Parse(string source)
    {
        var (module, _) = SourceModule.TryParse(source);
        Assert.NotNull(module);
        return module;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = System.DateTime.UtcNow + HangGuard.Bound;
        while (!condition() && System.DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.True(condition(), "Timed out waiting for live verification.");
    }
}
