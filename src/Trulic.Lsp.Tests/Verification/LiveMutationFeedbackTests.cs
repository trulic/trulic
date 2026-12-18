using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Time.Testing;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Compiler.Config;
using Trulic.Lsp.Handlers;
using Trulic.Lsp.Verification;
using Trulic.Testing;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using Xunit;
using Policy = Trulic.Lsp.MutationFeedbackPolicy;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// End-to-end live editor mutation feedback tests (#1463): unsaved edits,
/// cross-file caller rows with exact target/compiled-module/executed-row sets,
/// precise invalidation across all triggers, host C# scopes and content-stamp
/// freshness, unavailable states, build-evidence precedence, and a full stdio
/// language-server protocol check.
/// </summary>
public sealed class LiveMutationFeedbackTests : IDisposable
{
    private readonly string _root;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));

    private const string ActiveSource = """
        module Editor.Active

        pure Passes(n: Integer): Boolean
        {
          return n > 12

          verify "boundary" {
            (5) == false
            (20) == true
          }
        }
        """;

    private const string ActiveInitialSource = """
        module Editor.Active

        pure Passes(n: Integer): Boolean
        {
          return n > 10

          verify "boundary" {
            (5) == false
            (20) == true
          }
        }
        """;

    private const string CallerWeakSource = """
        module Editor.Caller

        import Editor.Active

        pure Calls(n: Integer): Boolean
        {
          return Passes(n)

          verify "through caller" {
            (20) == true
          }
        }
        """;

    private const string CallerStrongSource = """
        module Editor.Caller

        import Editor.Active

        pure Calls(n: Integer): Boolean
        {
          return Passes(n)

          verify "through caller" {
            (12) == false
          }
        }
        """;

    private const string UnrelatedSource = """
        module Editor.Unrelated

        pure Other(n: Integer): Integer
        {
          return n + 1

          verify "adds" {
            (1) == 2
          }
        }
        """;

    private const string PassesHoverHead = "```trulic\npure Passes(n: Integer): Boolean\n```\n---\n";

    public LiveMutationFeedbackTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "trulic-live-mut-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private string WriteFile(string relativePath, string content)
    {
        var full = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content.ReplaceLineEndings("\n"));
        return TrulicWorkspace.PathToUri(full);
    }

    private (TrulicWorkspace Workspace, LiveVerificationCoordinator LiveVerify, LiveMutationCoordinator Mutation, ConcurrentQueue<LiveMutationRunRecord> Runs, string ActiveUri, string CallerUri, string UnrelatedUri)
        CreateFixture(string? configJson = null)
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), configJson ?? "{}");

        var activeUri = WriteFile("Active.trulic", ActiveInitialSource);
        var callerUri = WriteFile("Caller.trulic", CallerWeakSource);
        var unrelatedUri = WriteFile("Unrelated.trulic", UnrelatedSource);

        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(activeUri, ActiveInitialSource.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(callerUri, CallerWeakSource.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(unrelatedUri, UnrelatedSource.ReplaceLineEndings("\n"), version: 1);

        var liveVerify = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        var runs = new ConcurrentQueue<LiveMutationRunRecord>();
        var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(),
            _time,
            TimeSpan.FromMilliseconds(200),
            maxWorkers: 1,
            onBatchCompleted: runs.Enqueue);
        mutation.Initialize(workspace);

        return (workspace, liveVerify, mutation, runs, activeUri, callerUri, unrelatedUri);
    }

    private async Task AdvanceAndWaitAsync(LiveMutationCoordinator mutation)
    {
        _time.Advance(TimeSpan.FromMilliseconds(250));
        // Yield briefly so the timer callback registers its task in WorkIdle.
        await Task.Delay(25);
        await mutation.WorkIdle.WaitAsync(HangGuard.Bound);
    }

    /// <summary>In a workspace, the rows of another member that calls a declaration do not judge it: `trulic compile`
    /// measures Lib.Gate.Big in Lib, where no row holds 20, so `>` -> `>=` survives there although App's row would
    /// kill it (ADR-0050).</summary>
    [Fact]
    public async Task InAWorkspace_TheRowsOfAnotherMember_DoNotKillAVariant()
    {
        var evidence = await MeasureLibGateAsync("return Big(n);");

        Assert.Equal(Policy.LiveEvidenceState.Current, evidence.State);
        Assert.Equal(1, evidence.Counts!.Variants);
        Assert.Equal(0, evidence.Counts.ByRow);
        Assert.Equal(1, evidence.Counts.Survivors);
    }

    /// <summary>`trulic compile` in Lib measures Lib.Gate.Big although App, which imports it, does not compile.</summary>
    [Fact]
    public async Task InAWorkspace_AnErrorInAnotherMember_DoesNotBlockMeasurement()
    {
        var evidence = await MeasureLibGateAsync("return \"no\";");

        Assert.Equal(Policy.LiveEvidenceState.Current, evidence.State);
    }

    /// <summary>A workspace of Lib, whose Lib.Gate.Big has no row at 20, and App, which imports it with
    /// <paramref name="appBody"/> as the body of a function whose row holds 20; then an edit of Lib's rows.</summary>
    private async Task<LiveMutationSnapshot> MeasureLibGateAsync(string appBody)
    {
        var ws = Path.Combine(_root, "ws");
        Directory.CreateDirectory(Path.Combine(ws, ".git"));
        void Write(string relative, string text)
        {
            var full = Path.Combine(ws, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text.ReplaceLineEndings("\n"));
        }
        static string Gate(int big) => $$"""
            module Lib.Gate

            pure Big(n: Integer): Boolean
            {
              return n > 20

              verify "sizes" {
                ({{big}}) == true
                (10) == false
              }
            }
            """;
        Write("trulic.json", """{ "projects": ["Lib", "App"] }""");
        Write("Lib/trulic.json", "{}");
        Write("Lib/Gate.trulic", Gate(30));
        Write("App/trulic.json", """{ "references": ["../Lib"] }""");
        Write("App/Orders.trulic", """
            module App.Orders

            import Lib.Gate

            pure AtTwenty(n: Integer): Boolean
            {
              BODY

              verify "edge" {
                (20) == false
              }
            }
            """.Replace("BODY", appBody, StringComparison.Ordinal));
        var workspace = new TrulicWorkspace();
        TrulicLanguageServer.OpenFolder(workspace, ws);
        var uri = TrulicWorkspace.PathToUri(Path.Combine(ws, "Lib", "Gate.trulic"));
        workspace.OpenDocument(uri, Gate(30).ReplaceLineEndings("\n"), version: 1);

        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1);
        mutation.Initialize(workspace);
        workspace.UpdateDocument(uri, Gate(40).ReplaceLineEndings("\n"), version: 2);
        mutation.OnWorkspaceChanged(workspace, uri);
        await AdvanceAndWaitAsync(mutation);

        return mutation.GetLiveEvidence(workspace, "Lib.Gate", "Big");
    }

    [Fact]
    public async Task UnsavedEdit_AndCrossFileCallerRow_UpdateHover_EvaluateTheBaseline_AndExcludeUnrelated()
    {
        var (workspace, liveVerify, mutation, runs, activeUri, callerUri, unrelatedUri) = CreateFixture();
        using var _v = liveVerify;
        using var _m = mutation;

        // 1. Unsaved edit to Editor.Active (Passes threshold 10 -> 12).
        var activeEdited = ActiveSource.ReplaceLineEndings("\n");
        workspace.UpdateDocument(activeUri, activeEdited, version: 2);
        await liveVerify.OnDocumentChangedAsync(activeUri, workspace.GetDocumentSource(activeUri)!);
        mutation.OnWorkspaceChanged(workspace, activeUri);

        // Before idle fires, hover shows pending (never clean).
        var pendingHover = HoverProvider.GetHover(workspace, activeUri, 3, 6, liveVerify.States, mutation);
        Assert.NotNull(pendingHover);
        Assert.Equal(PassesHoverHead + "**Status:** rows 2/2 verified · mutation pending\n", pendingHover.Markdown);

        await AdvanceAndWaitAsync(mutation);

        var weakHover = HoverProvider.GetHover(workspace, activeUri, 3, 6, liveVerify.States, mutation);
        Assert.NotNull(weakHover);
        Assert.Equal(
            PassesHoverHead + "**Status:** rows 2/2 verified · mutation current (rows only): 1 variants · 1 not told apart by rows\n",
            weakHover.Markdown);

        // No build artifacts written, no live TRULIC3017 published.
        Assert.False(File.Exists(Path.Combine(_root, ".trulic", "mutation-results.json")));
        Assert.False(File.Exists(Path.Combine(_root, "mutation-baseline.json")));
        Assert.DoesNotContain(
            TrulicLanguageServer.BuildMergedDiagnostics(workspace, liveVerify, activeUri),
            d => d.Code?.String == Trulic.Compiler.Diagnostics.DiagnosticCodes.IndistinguishableMutationVariant);

        var editBatches = runs.ToArray();
        Assert.NotEmpty(editBatches);
        // The scope is pure, so its baseline rows and its variant run on the Core-IR evaluator and compile no module
        // (ADR-0049); the rows below still come from the scope alone.
        Assert.All(editBatches, r => Assert.True(r.EvaluatedBaseline));
        Assert.All(editBatches, r => Assert.Equal(0, r.BaselineLoadCount));
        var activeEditBatch = Assert.Single(editBatches, r => r.Targets.Contains("Editor.Active.Passes"));
        Assert.Equal(["Editor.Active", "Editor.Caller"], activeEditBatch.BaselineModules);
        // A run over an evaluated baseline writes nothing to the outcome cache the build trusts.
        Assert.Empty(CachedOutcomes());
        Assert.Empty(activeEditBatch.CompiledModules);
        Assert.Equal(
            [
                "Editor.Active.Passes::Passes_boundary_Case1",
                "Editor.Active.Passes::Passes_boundary_Case2",
                "Editor.Caller.Calls::Calls_through_caller",
            ],
            activeEditBatch.ExecutedRows.OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.All(editBatches, r => Assert.DoesNotContain("Editor.Unrelated", r.CompiledModules));
        Assert.All(editBatches, r => Assert.DoesNotContain(r.ExecutedRows, row => row.StartsWith("Editor.Unrelated", StringComparison.Ordinal)));

        runs.Clear();

        // 2. Replace caller row with (12) == false without editing Editor.Active.
        var callerEdited = CallerStrongSource.ReplaceLineEndings("\n");
        workspace.UpdateDocument(callerUri, callerEdited, version: 2);
        await liveVerify.OnDocumentChangedAsync(callerUri, workspace.GetDocumentSource(callerUri)!);
        mutation.OnWorkspaceChanged(workspace, callerUri);
        await AdvanceAndWaitAsync(mutation);

        var strongHover = HoverProvider.GetHover(workspace, activeUri, 3, 6, liveVerify.States, mutation);
        Assert.NotNull(strongHover);
        Assert.Equal(
            PassesHoverHead + "**Status:** rows 2/2 verified · mutation current (rows only): 1 variants · 1 by rows\n",
            strongHover.Markdown);

        // Pin exact target, compiled-module, and executed-row sets for the caller-row check.
        var callerRuns = runs.ToArray();
        Assert.Equal(
            ["Editor.Active.Passes", "Editor.Caller.Calls"],
            callerRuns.SelectMany(r => r.Targets).OrderBy(t => t, StringComparer.Ordinal).ToArray());
        Assert.All(callerRuns, r => Assert.True(r.EvaluatedBaseline));
        Assert.All(callerRuns, r => Assert.Equal(0, r.BaselineLoadCount));

        // Calls has no mutation variants, so its batch compiles zero modules and runs zero variant rows.
        var callsRun = Assert.Single(callerRuns, r => r.Targets.Contains("Editor.Caller.Calls"));
        Assert.Empty(callsRun.CompiledModules);
        Assert.Empty(callsRun.ExecutedRows);

        // Passes runs on the Core-IR evaluator over its scope (Active + Caller), so it compiles no module, and runs strictly
        // the covering rows.
        var passesRun = Assert.Single(callerRuns, r => r.Targets.Contains("Editor.Active.Passes"));
        Assert.Empty(passesRun.CompiledModules);
        Assert.Equal(
            [
                "Editor.Active.Passes::Passes_boundary_Case1",
                "Editor.Active.Passes::Passes_boundary_Case2",
                "Editor.Caller.Calls::Calls_through_caller",
            ],
            passesRun.ExecutedRows.OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("Editor.Unrelated", passesRun.CompiledModules);
        Assert.DoesNotContain(passesRun.ExecutedRows, row => row.StartsWith("Editor.Unrelated", StringComparison.Ordinal));

        // Editor.Unrelated stayed untouched throughout.
        Assert.Equal(Policy.LiveEvidenceState.Unmeasured, mutation.GetLiveEvidence(workspace, "Editor.Unrelated", "Other").State);
    }

    [Fact]
    public async Task PreciseInvalidation_MovesAffectedOutOfCurrent_WhileUnrelatedStaysCurrent()
    {
        var (workspace, liveVerify, mutation, runs, activeUri, callerUri, unrelatedUri) = CreateFixture();
        using var _v = liveVerify;
        using var _m = mutation;

        // Prime Editor.Unrelated and Editor.Active to Current.
        workspace.UpdateDocument(unrelatedUri, UnrelatedSource.Replace("n + 1", "n + 2", StringComparison.Ordinal).Replace("(1) == 2", "(1) == 3", StringComparison.Ordinal).ReplaceLineEndings("\n"), version: 2);
        await liveVerify.OnDocumentChangedAsync(unrelatedUri, workspace.GetDocumentSource(unrelatedUri)!);
        mutation.OnWorkspaceChanged(workspace, unrelatedUri);

        workspace.UpdateDocument(activeUri, ActiveSource.ReplaceLineEndings("\n"), version: 2);
        await liveVerify.OnDocumentChangedAsync(activeUri, workspace.GetDocumentSource(activeUri)!);
        mutation.OnWorkspaceChanged(workspace, activeUri);
        await AdvanceAndWaitAsync(mutation);

        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Unrelated", "Other").State);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        runs.Clear();

        void AssertUnrelatedUntouched()
        {
            Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Unrelated", "Other").State);
            Assert.DoesNotContain(runs.SelectMany(r => r.Targets), t => t == "Editor.Unrelated.Other");
        }

        // (a) Logic edit in Active.
        workspace.UpdateDocument(activeUri, ActiveSource.Replace("n > 12", "n > 13", StringComparison.Ordinal).ReplaceLineEndings("\n"), version: 3);
        await liveVerify.OnDocumentChangedAsync(activeUri, workspace.GetDocumentSource(activeUri)!);
        mutation.OnWorkspaceChanged(workspace, activeUri);
        Assert.Equal(Policy.LiveEvidenceState.Pending, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        AssertUnrelatedUntouched();
        await AdvanceAndWaitAsync(mutation);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        AssertUnrelatedUntouched();

        // (b) Row edit in Caller.
        workspace.UpdateDocument(callerUri, CallerStrongSource.ReplaceLineEndings("\n"), version: 2);
        await liveVerify.OnDocumentChangedAsync(callerUri, workspace.GetDocumentSource(callerUri)!);
        mutation.OnWorkspaceChanged(workspace, callerUri);
        Assert.Equal(Policy.LiveEvidenceState.Pending, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        AssertUnrelatedUntouched();
        await AdvanceAndWaitAsync(mutation);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        AssertUnrelatedUntouched();

        // (c) Removed import in Caller.
        const string callerNoImport = """
            module Editor.Caller

            pure Calls(n: Integer): Boolean
            {
              return n > 0

              verify "standalone" {
                (12) == true
              }
            }
            """;
        workspace.UpdateDocument(callerUri, callerNoImport.ReplaceLineEndings("\n"), version: 3);
        await liveVerify.OnDocumentChangedAsync(callerUri, workspace.GetDocumentSource(callerUri)!);
        mutation.OnWorkspaceChanged(workspace, callerUri);
        Assert.Equal(Policy.LiveEvidenceState.Pending, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        AssertUnrelatedUntouched();
        await AdvanceAndWaitAsync(mutation);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        AssertUnrelatedUntouched();

        // (d) Created and deleted .trulic file importing Active.
        var extraSource = """
            module Editor.Extra

            import Editor.Active

            pure ExtraCheck(n: Integer): Boolean
            {
              return Passes(n)

              verify "extra" {
                (13) == false
              }
            }
            """.ReplaceLineEndings("\n");
        var extraUri = WriteFile("Extra.trulic", extraSource);
        workspace.LoadDiskDocument(extraUri, extraSource);
        await liveVerify.OnDocumentChangedAsync(extraUri, workspace.GetDocumentSource(extraUri)!);
        mutation.OnWorkspaceChanged(workspace, extraUri);
        Assert.Equal(Policy.LiveEvidenceState.Pending, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        AssertUnrelatedUntouched();
        await AdvanceAndWaitAsync(mutation);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        AssertUnrelatedUntouched();

        File.Delete(Path.Combine(_root, "Extra.trulic"));
        workspace.DeleteDocument(extraUri);
        await liveVerify.InvalidateFileAsync(extraUri);
        mutation.OnWorkspaceChanged(workspace, extraUri);
        Assert.Equal(Policy.LiveEvidenceState.Pending, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        AssertUnrelatedUntouched();
        await AdvanceAndWaitAsync(mutation);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        AssertUnrelatedUntouched();

        // (e) trulic.json change excluding a caller file (disk-only) moves Active out of current while Unrelated stays current.
        var extra2Uri = WriteFile("Extra2.trulic", extraSource.Replace("Editor.Extra", "Editor.Extra2", StringComparison.Ordinal));
        workspace.LoadDiskDocument(extra2Uri, extraSource.Replace("Editor.Extra", "Editor.Extra2", StringComparison.Ordinal));
        await liveVerify.OnDocumentChangedAsync(extra2Uri, workspace.GetDocumentSource(extra2Uri)!);
        mutation.OnWorkspaceChanged(workspace, extra2Uri);
        await AdvanceAndWaitAsync(mutation);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        AssertUnrelatedUntouched();

        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "exclude": ["Extra2.trulic"] }""");
        TrulicLanguageServer.ReloadProjectConfig(workspace, _root, static (_, _) => { });
        await liveVerify.InvalidateFileAsync(extra2Uri);
        mutation.OnWorkspaceChanged(workspace, checkHostStamps: true);
        Assert.Equal(Policy.LiveEvidenceState.Pending, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        AssertUnrelatedUntouched();
    }

    [Fact]
    public async Task UnavailableCases_NeverAppearClean_AndAlwaysStateReason()
    {
        // 1. Folder-derived module names.
        var folderConfig = """{ "module_names": { "mode": "folders" } }""";
        var (folderWs, folderVerify, folderMut, _, folderActiveUri, _, _) = CreateFixture(folderConfig);
        using (folderVerify)
        using (folderMut)
        {
            var folderHover = HoverProvider.GetHover(folderWs, folderActiveUri, 3, 6, states: null, folderMut);
            Assert.NotNull(folderHover);
            Assert.Equal(PassesHoverHead + "**Status:** mutation unavailable (folder-derived module names)\n", folderHover.Markdown);

            // Editing under folder mode still reports unavailable (never clean, never drops line).
            folderWs.UpdateDocument(folderActiveUri, ActiveSource.ReplaceLineEndings("\n"), version: 2);
            folderMut.OnWorkspaceChanged(folderWs, folderActiveUri);
            var afterEdit = HoverProvider.GetHover(folderWs, folderActiveUri, 3, 6, states: null, folderMut);
            Assert.Equal(PassesHoverHead + "**Status:** mutation unavailable (folder-derived module names)\n", afterEdit!.Markdown);
        }

        // 2. No workspace root.
        var noRootWs = new TrulicWorkspace();
        noRootWs.OpenDocument("file:///standalone.trulic", ActiveSource.ReplaceLineEndings("\n"));
        using var noRootMut = new LiveMutationCoordinator(new LiveMutationExecutor(), _time);
        var noRootHover = HoverProvider.GetHover(noRootWs, "file:///standalone.trulic", 3, 6, states: null, noRootMut);
        Assert.Equal(PassesHoverHead + "**Status:** mutation unavailable (no workspace root)\n", noRootHover!.Markdown);

        // 3. Errors in import closure vs healthy unrelated module.
        var (errWs, errVerify, errMut, _, errActiveUri, errCallerUri, errUnrelatedUri) = CreateFixture();
        using (errVerify)
        using (errMut)
        {
            errWs.UpdateDocument(errUnrelatedUri, UnrelatedSource.Replace("n + 1", "n + 2", StringComparison.Ordinal).Replace("(1) == 2", "(1) == 3", StringComparison.Ordinal).ReplaceLineEndings("\n"), version: 2);
            await errVerify.OnDocumentChangedAsync(errUnrelatedUri, errWs.GetDocumentSource(errUnrelatedUri)!);
            errMut.OnWorkspaceChanged(errWs, errUnrelatedUri);
            await AdvanceAndWaitAsync(errMut);
            Assert.Equal(Policy.LiveEvidenceState.Current, errMut.GetLiveEvidence(errWs, "Editor.Unrelated", "Other").State);

            // Introduce semantic error in Editor.Active.
            var brokenActive = ActiveSource.Replace("return n > 12", "return \"bad\"", StringComparison.Ordinal).ReplaceLineEndings("\n");
            errWs.UpdateDocument(errActiveUri, brokenActive, version: 2);
            errMut.OnWorkspaceChanged(errWs, errActiveUri);

            var closureErrHover = HoverProvider.GetHover(errWs, errActiveUri, 3, 6, states: null, errMut);
            Assert.Equal(PassesHoverHead + "**Status:** mutation unavailable (errors in import closure)\n", closureErrHover!.Markdown);
            Assert.Equal(Policy.LiveEvidenceState.Current, errMut.GetLiveEvidence(errWs, "Editor.Unrelated", "Other").State);

            // 4. Own verify row fails -> unavailable (own verify rows do not pass).
            var failingRowActive = ActiveSource.Replace("(5) == false", "(5) == true", StringComparison.Ordinal).ReplaceLineEndings("\n");
            errWs.UpdateDocument(errActiveUri, failingRowActive, version: 3);
            await errVerify.OnDocumentChangedAsync(errActiveUri, errWs.GetDocumentSource(errActiveUri)!);
            errMut.OnWorkspaceChanged(errWs, errActiveUri);
            await AdvanceAndWaitAsync(errMut);

            var ownRowsFailedHover = HoverProvider.GetHover(errWs, errActiveUri, 3, 6, states: null, errMut);
            Assert.Equal(PassesHoverHead + "**Status:** mutation unavailable (own verify rows do not pass)\n", ownRowsFailedHover!.Markdown);
        }
    }

    [Fact]
    public async Task HostCSharpScope_JudgesCalleeVariant_AndInvalidatesOnHostEdit()
    {
        var hostImplPath = Path.Combine(_root, "Host.impl.cs");
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckViaHost__Impl(long n) => Editor.Active.ActiveFunctions.Passes(n);
            }
            """.ReplaceLineEndings("\n"));

        const string hostSource = """
            extern module Editor.Host impl "Host.impl.cs"

            public extern CheckViaHost(n: Integer): Boolean
              because "delegates directly to Editor.Active.Passes"
              verify "host boundary" {
                (12) == false
              }
            """;

        var activeUri = WriteFile("Active.trulic", ActiveInitialSource);
        var hostUri = WriteFile("Host.trulic", hostSource);
        var unrelatedUri = WriteFile("Unrelated.trulic", UnrelatedSource);

        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(activeUri, ActiveInitialSource.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(hostUri, hostSource.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(unrelatedUri, UnrelatedSource.ReplaceLineEndings("\n"), version: 1);

        using var liveVerify = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1);
        mutation.Initialize(workspace);

        // Prime Unrelated to Current.
        workspace.UpdateDocument(unrelatedUri, UnrelatedSource.Replace("n + 1", "n + 2", StringComparison.Ordinal).Replace("(1) == 2", "(1) == 3", StringComparison.Ordinal).ReplaceLineEndings("\n"), version: 2);
        await liveVerify.OnDocumentChangedAsync(unrelatedUri, workspace.GetDocumentSource(unrelatedUri)!);
        mutation.OnWorkspaceChanged(workspace, unrelatedUri);

        // Edit Active to threshold 12: Active's own rows (5, 20) do NOT kill `>` -> `>=`,
        // ONLY the C# host row CheckViaHost(12) == false kills it!
        workspace.UpdateDocument(activeUri, ActiveSource.ReplaceLineEndings("\n"), version: 2);
        await liveVerify.OnDocumentChangedAsync(activeUri, workspace.GetDocumentSource(activeUri)!);
        mutation.OnWorkspaceChanged(workspace, activeUri);
        await AdvanceAndWaitAsync(mutation);

        var hover = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation current (rows only): 1 variants · 1 by rows\n",
            hover!.Markdown);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Unrelated", "Other").State);

        // No watcher notification has queued a check yet.
        var mtime = File.GetLastWriteTimeUtc(hostImplPath);
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckViaHost__Impl(long n) => n > 12;
            }
            """.ReplaceLineEndings("\n"));
        File.SetLastWriteTimeUtc(hostImplPath, mtime);

        var afterHostEdit = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(PassesHoverHead + "**Status:** mutation unavailable (inputs changed)\n", afterHostEdit!.Markdown);

        // Notify host file change -> re-measures Active without host call into Passes -> now not told apart by rows; Unrelated stays current.
        mutation.OnHostFileChanged(workspace, hostImplPath);
        await AdvanceAndWaitAsync(mutation);

        var afterRemeasure = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation current (rows only): 1 variants · 1 not told apart by rows\n",
            afterRemeasure!.Markdown);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Unrelated", "Other").State);
    }

    [Fact]
    public async Task BuildEvidence_OutranksLiveEvidence_WhenHashesMatch()
    {
        var (workspace, liveVerify, mutation, _, activeUri, _, _) = CreateFixture();
        using var _v = liveVerify;
        using var _m = mutation;

        workspace.UpdateDocument(activeUri, ActiveSource.ReplaceLineEndings("\n"), version: 2);
        await liveVerify.OnDocumentChangedAsync(activeUri, workspace.GetDocumentSource(activeUri)!);
        mutation.OnWorkspaceChanged(workspace, activeUri);
        await AdvanceAndWaitAsync(mutation);

        // Live evidence is current.
        var liveHover = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation current (rows only): 1 variants · 1 not told apart by rows\n",
            liveHover!.Markdown);

        // Now write a matching build projection (.trulic/mutation-results.json) for the same hashes.
        var hashes = MutationStatus.CurrentHashes(workspace.GetAnalyzedModules(), "Editor.Active.Passes")!.Value;
        Directory.CreateDirectory(Path.Combine(_root, ".trulic"));
        File.WriteAllText(
            Path.Combine(_root, ".trulic", "mutation-results.json"),
            $$"""
            {
              "SchemaVersion": "4",
              "Catalog": {{MutationRatchet.CatalogVersion}},
              "Toolchain": "{{Trulic.Verification.TrulicVersion.ProofCacheKey}}",
              "Declarations": {
                "Editor.Active.Passes": {
                  "Logic": "{{hashes.Logic}}",
                  "Rows": "{{hashes.Rows}}",
                  "Variants": 1,
                  "Killed": 0,
                  "Equivalent": 0,
                  "Verdicts": { "Variants": 1, "ByRow": 0, "ByDefect": 0, "ByAnalysis": 0, "ByProof": 0, "EquivalentZ3": 0, "EquivalentExhaustive": 0, "Survivors": 1, "NoIndependentOracle": 0, "Unassessed": 0 },
                  "Survivors": []
                }
              }
            }
            """);

        // Build verdict mix outranks live evidence for identical hashes.
        var buildHover = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation 1 variants · 1 survivors\n",
            buildHover!.Markdown);
    }

    [Fact]
    public async Task HostCSharpScope_SingleShard_UsesIsolatedFallbackAssembly()
    {
        var hostImplPath = Path.Combine(_root, "SingleShardHost.impl.cs");
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckViaHost__Impl(long n) => Editor.Active.ActiveFunctions.Passes(n);
            }
            """.ReplaceLineEndings("\n"));

        const string hostSource = """
            extern module Editor.Host impl "SingleShardHost.impl.cs"

            import Editor.Active { Passes }

            public extern CheckViaHost(n: Integer): Boolean
              because "delegates directly to Editor.Active.Passes"
              verify "host boundary" {
                (12) == false
              }
            """;

        var activeUri = WriteFile("Active.trulic", ActiveInitialSource);
        var hostUri = WriteFile("Host.trulic", hostSource);
        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(activeUri, ActiveInitialSource.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(hostUri, hostSource.ReplaceLineEndings("\n"), version: 1);

        using var liveVerify = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        var hostRuns = new ConcurrentQueue<LiveMutationRunRecord>();
        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1,
            onBatchCompleted: hostRuns.Enqueue);
        mutation.Initialize(workspace);

        // A scope that binds host C# compiles its own baseline; the evaluator does not run host code.
        workspace.UpdateDocument(activeUri, ActiveSource.ReplaceLineEndings("\n"), version: 2);
        await liveVerify.OnDocumentChangedAsync(activeUri, workspace.GetDocumentSource(activeUri)!);
        mutation.OnWorkspaceChanged(workspace, activeUri);
        await AdvanceAndWaitAsync(mutation);

        var hostBatch = Assert.Single(hostRuns, r => r.Targets.Contains("Editor.Active.Passes"));
        Assert.False(hostBatch.EvaluatedBaseline);
        Assert.NotEmpty(hostBatch.CompiledModules);
        var hover = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation current (rows only): 1 variants · 1 by rows\n",
            hover!.Markdown);
    }

    [Fact]
    public async Task PureScopeTheEvaluatorRefuses_CompilesItsBaseline_AndReachesCurrent()
    {
        // The evaluator holds no Date, so it refuses the baseline rows of this pure scope, and the baseline compiles.
        const string sizeInitial = """
            module Editor.Days

            pure Size(day: Date): Integer
            {
              if (day.Day == 3) {
                return 3
              }
              return 2

              verify "size" {
                ("2026-01-02") == 2
                ("2026-01-03") == 3
              }
            }
            """;
        var daysUri = WriteFile("Days.trulic", sizeInitial);
        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(daysUri, sizeInitial.ReplaceLineEndings("\n"), version: 1);

        var runs = new ConcurrentQueue<LiveMutationRunRecord>();
        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1,
            onBatchCompleted: runs.Enqueue);
        mutation.Initialize(workspace);

        workspace.UpdateDocument(daysUri, sizeInitial.Replace("day.Day == 3", "day.Day >= 3", StringComparison.Ordinal).ReplaceLineEndings("\n"), version: 2);
        mutation.OnWorkspaceChanged(workspace, daysUri);
        await AdvanceAndWaitAsync(mutation);

        var batch = Assert.Single(runs, r => r.Targets.Contains("Editor.Days.Size"));
        Assert.False(batch.EvaluatedBaseline);
        Assert.Contains("Editor.Days.Size", batch.BaselineRefusal, StringComparison.Ordinal);
        Assert.Equal(1, batch.BaselineLoadCount);
        Assert.Contains("Editor.Days", batch.CompiledModules);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Days", "Size").State);
        // A compiled baseline is checked by emitted C#, so its variant outcomes go to the shared cache.
        Assert.NotEmpty(CachedOutcomes());
    }

    [Fact]
    public async Task ClosureWithAnExternModule_CompilesItsBaseline_EvenWhenNoRowReachesTheExtern()
    {
        const string externSource = """
            extern module Editor.Ext

            public extern Twice(n: Integer): Integer
              because "the host doubles"
            """;
        const string activeSource = """
            module Editor.Active

            import Editor.Ext { Twice }

            pure Passes(n: Integer): Boolean
            {
              return n > 10

              verify "boundary" {
                (10) == false
                (20) == true
              }
            }
            """;
        WriteFile("Ext.trulic", externSource);
        var activeUri = WriteFile("Active.trulic", activeSource);
        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(activeUri, activeSource.ReplaceLineEndings("\n"), version: 1);

        var runs = new ConcurrentQueue<LiveMutationRunRecord>();
        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1,
            onBatchCompleted: runs.Enqueue);
        mutation.Initialize(workspace);

        workspace.UpdateDocument(activeUri, activeSource.Replace("n > 10", "n > 12", StringComparison.Ordinal).ReplaceLineEndings("\n"), version: 2);
        mutation.OnWorkspaceChanged(workspace, activeUri);
        await AdvanceAndWaitAsync(mutation);

        // The load is what reports a missing host implementation, so the evaluator does not take this baseline.
        var batch = Assert.Single(runs, r => r.Targets.Contains("Editor.Active.Passes"));
        Assert.False(batch.EvaluatedBaseline);
        Assert.Equal(1, batch.BaselineLoadCount);
        Assert.Equal(Policy.LiveEvidenceState.UnavailableClosureErrors, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
    }

    [Fact]
    public async Task EvaluatedBaseline_ReadsTheOutcomeCache_AndWritesNothingToIt()
    {
        const string source = """
            module Editor.Active

            pure Passes(n: Integer): Boolean
            {
              return n > 10

              verify "boundary" {
                (10) == false
                (20) == true
              }
            }
            """;
        var activeUri = WriteFile("Active.trulic", source);
        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(activeUri, source.ReplaceLineEndings("\n"), version: 1);

        var compiledRuns = new ConcurrentQueue<LiveMutationRunRecord>();
        using var compiled = new LiveMutationCoordinator(
            new LiveMutationExecutor(evaluateBaseline: false), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1,
            onBatchCompleted: compiledRuns.Enqueue);
        compiled.Initialize(workspace);
        var evaluatedRuns = new ConcurrentQueue<LiveMutationRunRecord>();
        using var evaluated = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1,
            onBatchCompleted: evaluatedRuns.Enqueue);
        evaluated.Initialize(workspace);

        workspace.UpdateDocument(activeUri, source.Replace("n > 10", "n > 12", StringComparison.Ordinal).ReplaceLineEndings("\n"), version: 2);

        // A compiled baseline runs its variants and writes their outcomes, as a build does.
        compiled.OnWorkspaceChanged(workspace, activeUri);
        await AdvanceAndWaitAsync(compiled);
        var seeding = Assert.Single(compiledRuns);
        Assert.False(seeding.EvaluatedBaseline);
        Assert.NotEmpty(seeding.ExecutedRows);
        var seeded = CachedOutcomes();
        Assert.NotEmpty(seeded);

        // An evaluated baseline finds every variant there, runs no row, and adds nothing.
        evaluated.OnWorkspaceChanged(workspace, activeUri);
        await AdvanceAndWaitAsync(evaluated);
        var reading = Assert.Single(evaluatedRuns);
        Assert.True(reading.EvaluatedBaseline);
        Assert.Empty(reading.ExecutedRows);
        Assert.Equal(seeded, CachedOutcomes());
        Assert.Equal(Policy.LiveEvidenceState.Current, evaluated.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
    }

    private string[] CachedOutcomes()
    {
        var directory = Path.Combine(_root, ".trulic", "mutation-cache");
        return Directory.Exists(directory) ? Directory.GetFiles(directory, "*", SearchOption.AllDirectories) : [];
    }

    [Fact]
    public async Task EditNotYetVerifiedLive_MeasuresTheCurrentSnapshot_NeverAnOldVerdict()
    {
        // Initial source has row (10) == false which kills `>` -> `>=` for `n > 10`.
        const string killedAtTen = """
            module Editor.Active

            pure Passes(n: Integer): Boolean
            {
              return n > 10

              verify "boundary" {
                (10) == false
                (20) == true
              }
            }
            """;
        var activeUri = WriteFile("Active.trulic", killedAtTen);
        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(activeUri, killedAtTen.ReplaceLineEndings("\n"), version: 1);

        using var liveVerify = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));
        // Live verify sees `n > 10` (where the variant is killed by `(10) == false`).
        await liveVerify.OnDocumentChangedAsync(activeUri, workspace.GetDocumentSource(activeUri)!);

        var runs = new ConcurrentQueue<LiveMutationRunRecord>();
        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(),
            _time,
            TimeSpan.FromMilliseconds(200),
            maxWorkers: 1,
            onBatchCompleted: runs.Enqueue);
        mutation.Initialize(workspace);

        // Edit workspace to `n > 12` (where `(10) == false` no longer kills `>` -> `>=`),
        // WITHOUT updating liveVerify first: live mutation measures the workspace snapshot, never what live
        // verify last saw.
        var unkilledAtTwelve = killedAtTen.Replace("n > 10", "n > 12", StringComparison.Ordinal).ReplaceLineEndings("\n");
        workspace.UpdateDocument(activeUri, unkilledAtTwelve, version: 2);
        mutation.OnWorkspaceChanged(workspace, activeUri);
        await AdvanceAndWaitAsync(mutation);

        var hover = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation current (rows only): 1 variants · 1 not told apart by rows\n",
            hover!.Markdown);
        Assert.All(runs, r => Assert.True(r.EvaluatedBaseline));
    }

    [Fact]
    public async Task UneditedDeclaration_ReportsUnavailable_ForClosureErrorAndFailingOwnRows()
    {
        // (a) Unedited importer reports closure error when imported module gets a semantic error in another function.
        const string activeWithHelper = """
            module Editor.Active

            pure Passes(n: Integer): Boolean
            {
              return n > 10

              verify "boundary" {
                (5) == false
                (20) == true
              }
            }

            pure Helper(n: Integer): Integer
            {
              return n + 1
            }
            """;
        var activeUri = WriteFile("Active.trulic", activeWithHelper);
        var callerUri = WriteFile("Caller.trulic", CallerWeakSource);
        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(activeUri, activeWithHelper.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(callerUri, CallerWeakSource.ReplaceLineEndings("\n"), version: 1);

        using var liveVerify = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1);
        mutation.Initialize(workspace);

        // Break Helper in Active without changing Passes or Caller.
        var brokenHelper = activeWithHelper.Replace("return n + 1", "return \"bad\"", StringComparison.Ordinal).ReplaceLineEndings("\n");
        workspace.UpdateDocument(activeUri, brokenHelper, version: 2);
        mutation.OnWorkspaceChanged(workspace, activeUri);

        var callerHover = HoverProvider.GetHover(workspace, callerUri, 5, 6, liveVerify.States, mutation);
        Assert.NotNull(callerHover);
        Assert.Contains("mutation unavailable (errors in import closure)", callerHover.Markdown, StringComparison.Ordinal);

        // (b) Unedited declaration whose own verify row fails reports unavailable (own verify rows do not pass).
        var failingActive = ActiveSource.Replace("(5) == false", "(5) == true", StringComparison.Ordinal).ReplaceLineEndings("\n");
        var failRoot = Path.Combine(_root, "fail-unedited");
        Directory.CreateDirectory(failRoot);
        File.WriteAllText(Path.Combine(failRoot, "trulic.json"), "{}");
        var failPath = Path.Combine(failRoot, "Active.trulic");
        File.WriteAllText(failPath, failingActive);
        var failUri = TrulicWorkspace.PathToUri(failPath);

        var failWs = new TrulicWorkspace { WorkspaceFolder = failRoot, ProjectConfig = config };
        failWs.InitializeRoot(failRoot, config.Exclude, Path.Combine(failRoot, "trulic.json"));
        failWs.OpenDocument(failUri, failingActive, version: 1);

        using var failVerify = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => failWs.ProjectConfig);
        failVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(failWs));
        await failVerify.OnDocumentChangedAsync(failUri, failWs.GetDocumentSource(failUri)!);

        using var failMut = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1);
        failMut.Initialize(failWs);

        // Never edited after Initialize — hover still reports unavailable (never omits mutation status).
        var failHover = HoverProvider.GetHover(failWs, failUri, 3, 6, failVerify.States, failMut);
        Assert.NotNull(failHover);
        Assert.Equal(
            PassesHoverHead + "**Status:** rows 1/2 verified (1 failed) · mutation unavailable (own verify rows do not pass)\n",
            failHover.Markdown);
    }

    [Fact]
    public async Task StaleBuildResults_DoNotMask_HostImplEdit_OrFolderModuleNames()
    {
        var hostImplPath = Path.Combine(_root, "BuildHost.impl.cs");
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckViaHost__Impl(long n) => Editor.Active.ActiveFunctions.Passes(n);
            }
            """.ReplaceLineEndings("\n"));

        const string hostSource = """
            extern module Editor.Host impl "BuildHost.impl.cs"

            public extern CheckViaHost(n: Integer): Boolean
              because "delegates to Passes"
              verify "host boundary" {
                (12) == false
              }
            """;

        var activeUri = WriteFile("Active.trulic", ActiveSource);
        var hostUri = WriteFile("Host.trulic", hostSource);
        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(activeUri, ActiveSource.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(hostUri, hostSource.ReplaceLineEndings("\n"), version: 1);

        // Write a matching build projection (.trulic/mutation-results.json) claiming `1 by rows`.
        var hashes = MutationStatus.CurrentHashes(workspace.GetAnalyzedModules(), "Editor.Active.Passes")!.Value;
        Directory.CreateDirectory(Path.Combine(_root, ".trulic"));
        File.WriteAllText(
            Path.Combine(_root, ".trulic", "mutation-results.json"),
            $$"""
            {
              "SchemaVersion": "4",
              "Catalog": {{MutationRatchet.CatalogVersion}},
              "Toolchain": "{{Trulic.Verification.TrulicVersion.ProofCacheKey}}",
              "Declarations": {
                "Editor.Active.Passes": {
                  "Logic": "{{hashes.Logic}}",
                  "Rows": "{{hashes.Rows}}",
                  "Variants": 1,
                  "Killed": 1,
                  "Equivalent": 0,
                  "Verdicts": { "Variants": 1, "ByRow": 1, "ByDefect": 0, "ByAnalysis": 0, "ByProof": 0, "EquivalentZ3": 0, "EquivalentExhaustive": 0, "Survivors": 0, "NoIndependentOracle": 0, "Unassessed": 0 },
                  "Survivors": []
                }
              }
            }
            """);

        using var liveVerify = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1);
        mutation.Initialize(workspace);

        // Before any edit, build result outranks live.
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation 1 variants · 1 by rows\n",
            HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation)!.Markdown);

        // Edit Host.impl.cs so it no longer calls Passes — Logic and Rows hashes do NOT change,
        // yet stale build evidence MUST NOT mask the pending/live result!
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckViaHost__Impl(long n) => n > 12;
            }
            """.ReplaceLineEndings("\n"));
        mutation.OnHostFileChanged(workspace, hostImplPath);

        Assert.Equal(
            PassesHoverHead + "**Status:** mutation pending\n",
            HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation)!.Markdown);

        await AdvanceAndWaitAsync(mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation current (rows only): 1 variants · 1 not told apart by rows\n",
            HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation)!.Markdown);

        // Switch trulic.json to module_names: folders while .trulic/mutation-results.json still exists:
        // hover MUST show unavailable (folder-derived module names), never the stale build mix.
        File.WriteAllText(configPath, """{ "module_names": { "mode": "folders" } }""");
        TrulicLanguageServer.ReloadProjectConfig(workspace, _root, static (_, _) => { });
        mutation.OnWorkspaceChanged(workspace, checkHostStamps: true);

        Assert.Equal(
            PassesHoverHead + "**Status:** mutation unavailable (folder-derived module names)\n",
            HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation)!.Markdown);
    }

    [Fact]
    public async Task HostCSharpScope_SiblingPureHelperEdit_InvalidatesCallee()
    {
        const string helperInitial = """
            module Editor.Helper

            pure Allows(n: Integer): Boolean
            {
              return n > 0

              verify "allows" {
                (12) == true
              }
            }
            """;
        var hostImplPath = Path.Combine(_root, "SiblingHost.impl.cs");
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckBoth__Impl(long n) =>
                    Editor.Helper.HelperFunctions.Allows(n) && Editor.Active.ActiveFunctions.Passes(n);
            }
            """.ReplaceLineEndings("\n"));

        const string hostSource = """
            extern module Editor.Host impl "SiblingHost.impl.cs"

            public extern CheckBoth(n: Integer): Boolean
              because "combines helper and active"
              verify "host boundary" {
                (12) == false
              }
            """;

        var activeUri = WriteFile("Active.trulic", ActiveInitialSource);
        var helperUri = WriteFile("Helper.trulic", helperInitial);
        var hostUri = WriteFile("Host.trulic", hostSource);
        var unrelatedUri = WriteFile("Unrelated.trulic", UnrelatedSource);

        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(activeUri, ActiveInitialSource.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(helperUri, helperInitial.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(hostUri, hostSource.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(unrelatedUri, UnrelatedSource.ReplaceLineEndings("\n"), version: 1);

        using var liveVerify = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1);
        mutation.Initialize(workspace);

        // Prime Unrelated and Active to Current.
        workspace.UpdateDocument(unrelatedUri, UnrelatedSource.Replace("n + 1", "n + 2", StringComparison.Ordinal).Replace("(1) == 2", "(1) == 3", StringComparison.Ordinal).ReplaceLineEndings("\n"), version: 2);
        workspace.UpdateDocument(activeUri, ActiveSource.ReplaceLineEndings("\n"), version: 2);
        mutation.OnWorkspaceChanged(workspace, activeUri);
        await AdvanceAndWaitAsync(mutation);

        Assert.Equal(
            PassesHoverHead + "**Status:** mutation current (rows only): 1 variants · 1 by rows\n",
            HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation)!.Markdown);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Unrelated", "Other").State);

        // Edit sibling pure helper Editor.Helper.Allows so Allows(12) == false (short-circuiting Passes(12)!).
        var helperShortCircuit = helperInitial
            .Replace("(12) == true", "(12) == false", StringComparison.Ordinal)
            .Replace("return n > 0", "return n > 15", StringComparison.Ordinal)
            .ReplaceLineEndings("\n");
        workspace.UpdateDocument(helperUri, helperShortCircuit, version: 2);
        mutation.OnWorkspaceChanged(workspace, helperUri);

        // Active.Passes must invalidate to Pending, while pure Unrelated stays Current.
        Assert.Equal(Policy.LiveEvidenceState.Pending, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Unrelated", "Other").State);

        await AdvanceAndWaitAsync(mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation current (rows only): 1 variants · 1 not told apart by rows\n",
            HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation)!.Markdown);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Unrelated", "Other").State);
    }

    [Fact]
    public async Task EvaluatedBaseline_WithNamespacePrefix_IgnoresDisconnectedModuleErrors()
    {
        var (workspace, liveVerify, mutation, runs, activeUri, _, unrelatedUri) =
            CreateFixture("""{ "namespace_prefix": "MyApp" }""");
        using var _v = liveVerify;
        using var _m = mutation;

        // Break disconnected Editor.Unrelated with a semantic error.
        var brokenUnrelated = UnrelatedSource
            .Replace("return n + 1", "return \"bad\"", StringComparison.Ordinal)
            .ReplaceLineEndings("\n");
        workspace.UpdateDocument(unrelatedUri, brokenUnrelated, version: 2);
        mutation.OnWorkspaceChanged(workspace, unrelatedUri);

        // Edit Editor.Active.Passes: the namespace prefix does not matter to the evaluator, so the baseline runs
        // there; it MUST scope to Active+Caller and reach Current despite the disconnected error.
        workspace.UpdateDocument(activeUri, ActiveSource.ReplaceLineEndings("\n"), version: 2);
        mutation.OnWorkspaceChanged(workspace, activeUri);
        await AdvanceAndWaitAsync(mutation);

        var hover = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation current (rows only): 1 variants · 1 not told apart by rows\n",
            hover!.Markdown);

        var passesBatch = Assert.Single(runs, r => r.Targets.Contains("Editor.Active.Passes"));
        Assert.True(passesBatch.EvaluatedBaseline);
        Assert.Equal(["Editor.Active", "Editor.Caller"], passesBatch.BaselineModules);
        Assert.Empty(passesBatch.CompiledModules);
    }

    [Fact]
    public void FreshBuildWrittenBeforeReconcile_KeepsBuildPrecedence()
    {
        var (workspace, liveVerify, mutation, _, activeUri, _, _) = CreateFixture();
        using var _v = liveVerify;
        using var _m = mutation;

        var hashes = MutationStatus.CurrentHashes(workspace.GetAnalyzedModules(), "Editor.Active.Passes")!.Value;
        var resultsPath = Path.Combine(_root, ".trulic", "mutation-results.json");
        Directory.CreateDirectory(Path.GetDirectoryName(resultsPath)!);

        // Initial build S0 written before config reload.
        File.WriteAllText(
            resultsPath,
            $$"""
            {
              "SchemaVersion": "4",
              "Catalog": {{MutationRatchet.CatalogVersion}},
              "Toolchain": "{{Trulic.Verification.TrulicVersion.ProofCacheKey}}",
              "Declarations": {
                "Editor.Active.Passes": {
                  "Logic": "{{hashes.Logic}}",
                  "Rows": "{{hashes.Rows}}",
                  "Variants": 1,
                  "Killed": 0,
                  "Equivalent": 0,
                  "Verdicts": { "Variants": 1, "ByRow": 0, "ByDefect": 0, "ByAnalysis": 0, "ByProof": 0, "EquivalentZ3": 0, "EquivalentExhaustive": 0, "Survivors": 1, "NoIndependentOracle": 0, "Unassessed": 0 },
                  "Survivors": []
                }
              }
            }
            """);

        // Config reload arrives while S0 is on disk (reconcile is deferred).
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "diagnostics": { "TRULIC3006": "warning" } }""");
        TrulicLanguageServer.ReloadProjectConfig(workspace, _root, static (_, _) => { });
        mutation.OnWorkspaceChanged(workspace, checkHostStamps: true);

        // A fresh build S1 replaces mutation-results.json BEFORE reconcile runs.
        File.WriteAllText(
            resultsPath,
            $$"""
            {
              "SchemaVersion": "4",
              "Catalog": {{MutationRatchet.CatalogVersion}},
              "Toolchain": "{{Trulic.Verification.TrulicVersion.ProofCacheKey}}",
              "Declarations": {
                "Editor.Active.Passes": {
                  "Logic": "{{hashes.Logic}}",
                  "Rows": "{{hashes.Rows}}",
                  "Variants": 1,
                  "Killed": 1,
                  "Equivalent": 0,
                  "Verdicts": { "Variants": 1, "ByRow": 1, "ByDefect": 0, "ByAnalysis": 0, "ByProof": 0, "EquivalentZ3": 0, "EquivalentExhaustive": 0, "Survivors": 0, "NoIndependentOracle": 0, "Unassessed": 0 },
                  "Survivors": []
                }
              }
            }
            """ + "\n");
        File.SetLastWriteTimeUtc(resultsPath, System.DateTime.UtcNow.AddSeconds(5));

        // Fresh build S1 must keep build precedence on hover (never superseded by earlier S0 config event).
        var hover = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation 1 variants · 1 by rows\n",
            hover!.Markdown);
    }

    [Fact]
    public async Task HostCSharpScope_DeletedHelperModule_InvalidatesCallee()
    {
        const string helperSource = """
            module Editor.Helper

            pure Allows(n: Integer): Boolean
            {
              return n > 0

              verify "allows" {
                (12) == true
              }
            }
            """;
        var hostImplPath = Path.Combine(_root, "DelHelperHost.impl.cs");
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckBoth__Impl(long n) =>
                    Editor.Helper.HelperFunctions.Allows(n) && Editor.Active.ActiveFunctions.Passes(n);
            }
            """.ReplaceLineEndings("\n"));

        const string hostSource = """
            extern module Editor.Host impl "DelHelperHost.impl.cs"

            public extern CheckBoth(n: Integer): Boolean
              because "combines helper and active"
              verify "host boundary" {
                (12) == false
              }
            """;

        var activeUri = WriteFile("Active.trulic", ActiveInitialSource);
        var helperUri = WriteFile("Helper.trulic", helperSource);
        var hostUri = WriteFile("Host.trulic", hostSource);

        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(activeUri, ActiveInitialSource.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(hostUri, hostSource.ReplaceLineEndings("\n"), version: 1);

        using var liveVerify = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1);
        mutation.Initialize(workspace);

        workspace.UpdateDocument(activeUri, ActiveSource.ReplaceLineEndings("\n"), version: 2);
        mutation.OnWorkspaceChanged(workspace, activeUri);
        await AdvanceAndWaitAsync(mutation);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);

        // Delete the C#-called helper module from the workspace.
        File.Delete(Path.Combine(_root, "Helper.trulic"));
        workspace.DeleteDocument(helperUri);
        mutation.OnWorkspaceChanged(workspace, helperUri);

        // Active.Passes MUST move out of Current (never keep stale "1 by rows").
        Assert.Equal(Policy.LiveEvidenceState.Pending, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
        await AdvanceAndWaitAsync(mutation);
        Assert.Equal(Policy.LiveEvidenceState.UnavailableClosureErrors, mutation.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);
    }

    [Fact]
    public async Task HostCSharpScope_DeletedHelperModule_SupersedesBuildOnlyEvidence()
    {
        const string helperSource = """
            module Editor.Helper

            pure Allows(n: Integer): Boolean
            {
              return n > 0

              verify "allows" {
                (12) == true
              }
            }
            """;
        var hostImplPath = Path.Combine(_root, "DelHelperBuildOnlyHost.impl.cs");
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckBoth__Impl(long n) =>
                    Editor.Helper.HelperFunctions.Allows(n) && Editor.Active.ActiveFunctions.Passes(n);
            }
            """.ReplaceLineEndings("\n"));

        const string hostSource = """
            extern module Editor.Host impl "DelHelperBuildOnlyHost.impl.cs"

            public extern CheckBoth(n: Integer): Boolean
              because "combines helper and active"
              verify "host boundary" {
                (12) == false
              }
            """;

        var activeUri = WriteFile("Active.trulic", ActiveSource);
        var helperUri = WriteFile("Helper.trulic", helperSource);
        var hostUri = WriteFile("Host.trulic", hostSource);

        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(activeUri, ActiveSource.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(hostUri, hostSource.ReplaceLineEndings("\n"), version: 1);

        var hashes = MutationStatus.CurrentHashes(workspace.GetAnalyzedModules(), "Editor.Active.Passes")!.Value;
        var resultsPath = Path.Combine(_root, ".trulic", "mutation-results.json");
        Directory.CreateDirectory(Path.GetDirectoryName(resultsPath)!);
        File.WriteAllText(
            resultsPath,
            $$"""
            {
              "SchemaVersion": "4",
              "Catalog": {{MutationRatchet.CatalogVersion}},
              "Toolchain": "{{Trulic.Verification.TrulicVersion.ProofCacheKey}}",
              "Declarations": {
                "Editor.Active.Passes": {
                  "Logic": "{{hashes.Logic}}",
                  "Rows": "{{hashes.Rows}}",
                  "Variants": 1,
                  "Killed": 1,
                  "Equivalent": 0,
                  "Verdicts": { "Variants": 1, "ByRow": 1, "ByDefect": 0, "ByAnalysis": 0, "ByProof": 0, "EquivalentZ3": 0, "EquivalentExhaustive": 0, "Survivors": 0, "NoIndependentOracle": 0, "Unassessed": 0 },
                  "Survivors": []
                }
              }
            }
            """);

        using var liveVerify = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1);
        mutation.Initialize(workspace);

        // Before deletion (build-only, zero live edits): hover shows the build verdict.
        var beforeHover = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation 1 variants · 1 by rows\n",
            beforeHover!.Markdown);

        // Delete the C#-called helper module while Active.Passes has NO live _evidence entry.
        File.Delete(Path.Combine(_root, "Helper.trulic"));
        workspace.DeleteDocument(helperUri);
        mutation.OnWorkspaceChanged(workspace, helperUri);

        // Build-only evidence MUST be superseded immediately (never stay at stale "1 by rows").
        var pendingHover = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation pending\n",
            pendingHover!.Markdown);

        await AdvanceAndWaitAsync(mutation);
        var afterHover = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation unavailable (errors in import closure)\n",
            afterHover!.Markdown);
    }

    [Fact]
    public void HostEditThenFreshBuildThenTimestampOnlyTouch_PreservesFreshBuildVerdict()
    {
        var hostImplPath = Path.Combine(_root, "TouchAfterBuildHost.impl.cs");
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckViaHost__Impl(long n) => Editor.Active.ActiveFunctions.Passes(n);
            }
            """.ReplaceLineEndings("\n"));

        const string hostSource = """
            extern module Editor.Host impl "TouchAfterBuildHost.impl.cs"

            public extern CheckViaHost(n: Integer): Boolean
              because "delegates to Passes"
              verify "host boundary" {
                (12) == false
              }
            """;

        var activeUri = WriteFile("Active.trulic", ActiveSource);
        var hostUri = WriteFile("Host.trulic", hostSource);
        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(activeUri, ActiveSource.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(hostUri, hostSource.ReplaceLineEndings("\n"), version: 1);

        var hashes = MutationStatus.CurrentHashes(workspace.GetAnalyzedModules(), "Editor.Active.Passes")!.Value;
        var resultsPath = Path.Combine(_root, ".trulic", "mutation-results.json");
        Directory.CreateDirectory(Path.GetDirectoryName(resultsPath)!);

        string MakeBuildResults(int byRow, int survivors, string pad) =>
            $$"""
            {
              "SchemaVersion": "4",
              "Catalog": {{MutationRatchet.CatalogVersion}},
              "Toolchain": "{{Trulic.Verification.TrulicVersion.ProofCacheKey}}",
              "Declarations": {
                "Editor.Active.Passes": {
                  "Logic": "{{hashes.Logic}}",
                  "Rows": "{{hashes.Rows}}",
                  "Variants": 1,
                  "Killed": {{byRow}},
                  "Equivalent": 0,
                  "Verdicts": { "Variants": 1, "ByRow": {{byRow}}, "ByDefect": 0, "ByAnalysis": 0, "ByProof": 0, "EquivalentZ3": 0, "EquivalentExhaustive": 0, "Survivors": {{survivors}}, "NoIndependentOracle": 0, "Unassessed": 0 },
                  "Survivors": []
                }
              }
            }{{pad}}
            """;

        // Initial build S0.
        File.WriteAllText(resultsPath, MakeBuildResults(byRow: 0, survivors: 1, pad: ""));

        using var liveVerify = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1);
        mutation.Initialize(workspace);

        // Host edit 1 (bytes change) before reconcile.
        const string editedHost = """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                // edit 1
                private static partial bool CheckViaHost__Impl(long n) => Editor.Active.ActiveFunctions.Passes(n);
            }
            """;
        File.WriteAllText(hostImplPath, editedHost.ReplaceLineEndings("\n"));
        mutation.OnHostFileChanged(workspace, hostImplPath);

        // Fresh build S1 writes updated mutation-results.json (1 by rows) covering edit 1.
        File.WriteAllText(resultsPath, MakeBuildResults(byRow: 1, survivors: 0, pad: "   \n"));
        File.SetLastWriteTimeUtc(resultsPath, System.DateTime.UtcNow.AddSeconds(5));

        // Timestamp-only touch on the same impl file with identical bytes must NOT supersede S1.
        File.SetLastWriteTimeUtc(hostImplPath, System.DateTime.UtcNow.AddSeconds(10));
        mutation.OnHostFileChanged(workspace, hostImplPath);

        var hover = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation 1 variants · 1 by rows\n",
            hover!.Markdown);
    }

    [Fact]
    public async Task TwoHostEditsWithInterveningBuild_SecondHostEditSupersedesInterveningBuild()
    {
        var hostImplPath = Path.Combine(_root, "InterveningBuildHost.impl.cs");
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckViaHost__Impl(long n) => Editor.Active.ActiveFunctions.Passes(n);
            }
            """.ReplaceLineEndings("\n"));

        const string hostSource = """
            extern module Editor.Host impl "InterveningBuildHost.impl.cs"

            public extern CheckViaHost(n: Integer): Boolean
              because "delegates to Passes"
              verify "host boundary" {
                (12) == false
              }
            """;

        var activeUri = WriteFile("Active.trulic", ActiveSource);
        var hostUri = WriteFile("Host.trulic", hostSource);
        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(activeUri, ActiveSource.ReplaceLineEndings("\n"), version: 1);
        workspace.OpenDocument(hostUri, hostSource.ReplaceLineEndings("\n"), version: 1);

        var hashes = MutationStatus.CurrentHashes(workspace.GetAnalyzedModules(), "Editor.Active.Passes")!.Value;
        var resultsPath = Path.Combine(_root, ".trulic", "mutation-results.json");
        Directory.CreateDirectory(Path.GetDirectoryName(resultsPath)!);

        string MakeBuildResults(int byRow, int survivors, string pad) =>
            $$"""
            {
              "SchemaVersion": "4",
              "Catalog": {{MutationRatchet.CatalogVersion}},
              "Toolchain": "{{Trulic.Verification.TrulicVersion.ProofCacheKey}}",
              "Declarations": {
                "Editor.Active.Passes": {
                  "Logic": "{{hashes.Logic}}",
                  "Rows": "{{hashes.Rows}}",
                  "Variants": 1,
                  "Killed": {{byRow}},
                  "Equivalent": 0,
                  "Verdicts": { "Variants": 1, "ByRow": {{byRow}}, "ByDefect": 0, "ByAnalysis": 0, "ByProof": 0, "EquivalentZ3": 0, "EquivalentExhaustive": 0, "Survivors": {{survivors}}, "NoIndependentOracle": 0, "Unassessed": 0 },
                  "Survivors": []
                }
              }
            }{{pad}}
            """;

        // Initial build S0.
        File.WriteAllText(resultsPath, MakeBuildResults(byRow: 1, survivors: 0, pad: ""));

        using var liveVerify = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1);
        mutation.Initialize(workspace);

        // Host edit 1 (before reconcile): still calls Passes.
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                // edit 1
                private static partial bool CheckViaHost__Impl(long n) => Editor.Active.ActiveFunctions.Passes(n);
            }
            """.ReplaceLineEndings("\n"));
        mutation.OnHostFileChanged(workspace, hostImplPath);

        // Intervening build S1 writes updated mutation-results.json (1 survivors) BEFORE reconcile.
        File.WriteAllText(resultsPath, MakeBuildResults(byRow: 0, survivors: 1, pad: "   \n"));
        File.SetLastWriteTimeUtc(resultsPath, System.DateTime.UtcNow.AddSeconds(5));

        // Host edit 2 arrives in the same idle window AFTER S1!
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                // edit 2
                private static partial bool CheckViaHost__Impl(long n) => Editor.Active.ActiveFunctions.Passes(n);
            }
            """.ReplaceLineEndings("\n"));
        mutation.OnHostFileChanged(workspace, hostImplPath);

        // Even if a host `.trulic` row edit also arrives before reconcile, it must NOT
        // overwrite edit 2's S1 build stamp with edit 1's older S0 stamp.
        const string hostSourceEdited = """
            extern module Editor.Host impl "InterveningBuildHost.impl.cs"

            public extern CheckViaHost(n: Integer): Boolean
              because "delegates to Passes"
              verify "host boundary" {
                (12) == false
                (20) == true
              }
            """;
        workspace.UpdateDocument(hostUri, hostSourceEdited.ReplaceLineEndings("\n"), version: 2);
        mutation.OnWorkspaceChanged(workspace, hostUri);

        // Before idle finishes, hover must immediately move off intervening build S1 to pending.
        var pendingHover = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation pending\n",
            pendingHover!.Markdown);

        await AdvanceAndWaitAsync(mutation);

        // Second host edit MUST supersede intervening build S1 and display the fresh live verdict.
        var hover = HoverProvider.GetHover(workspace, activeUri, 3, 6, states: null, mutation);
        Assert.Equal(
            PassesHoverHead + "**Status:** mutation current (rows only): 1 variants · 1 by rows\n",
            hover!.Markdown);
    }

    [Fact]
    public async Task HostCSharpScope_HostEditBreakingOwnRow_MovesToUnavailableOwnRowsFailed()
    {
        var hostImplPath = Path.Combine(_root, "BreakRowHost.impl.cs");
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckViaHost__Impl(long n) => n > 12;
            }
            """.ReplaceLineEndings("\n"));

        const string hostSource = """
            extern module Editor.Host impl "BreakRowHost.impl.cs"

            public extern CheckViaHost(n: Integer): Boolean
              because "pure host threshold"
              verify "host boundary" {
                (12) == false
              }
            """;

        var hostUri = WriteFile("Host.trulic", hostSource);
        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(hostUri, hostSource.ReplaceLineEndings("\n"), version: 1);

        using var liveVerify = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1);
        mutation.Initialize(workspace);

        // Prime CheckViaHost to Current.
        workspace.UpdateDocument(hostUri, hostSource.Replace("(12) == false", "(12) == false\n    (20) == true", StringComparison.Ordinal).ReplaceLineEndings("\n"), version: 2);
        mutation.OnWorkspaceChanged(workspace, hostUri);
        await AdvanceAndWaitAsync(mutation);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Host", "CheckViaHost").State);

        // Edit Host.impl.cs so its own verify row (12) == false FAILS.
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckViaHost__Impl(long n) => n >= 12;
            }
            """.ReplaceLineEndings("\n"));
        mutation.OnHostFileChanged(workspace, hostImplPath);
        await AdvanceAndWaitAsync(mutation);

        var hover = HoverProvider.GetHover(workspace, hostUri, 3, 16, states: null, mutation);
        Assert.NotNull(hover);
        Assert.Contains("mutation unavailable (own verify rows do not pass)", hover.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WatchedHostSave_RefreshesRowsAndHoverWithoutRerunningProofs()
    {
        var hostUri = WriteFile("Host.trulic", WatchedHostSource);
        var implUri = WriteHostImplementation("n >= 12");
        var callerUri = WriteFile("Caller.trulic", """
            module Editor.Caller
            import Editor.Host

            pure ViaHost(n: Integer): Boolean
            {
                return match CheckViaHost(n) {
                    Unexpected => true,
                    value => value,
                }

                verify "through host" { (12) == false }
            }

            pure Same(n: Integer): Integer
            {
              return n

              verify "same row" { (1) == 1 }
              verify "same proof" forall (n) where n >= -100 && n <= 100 { (n) == n }
            }
            """);
        var unrelatedUri = WriteFile("Unrelated.trulic", """
            module Editor.Unrelated

            pure Same(n: Integer): Integer
            {
              return n

              verify "same row" { (1) == 1 }
              verify "same proof" forall (n) where n >= -100 && n <= 100 { (n) == n }
            }
            """);
        var workspace = OpenWatchedHostWorkspace(hostUri);
        var publisher = new RecordingDecorationPublisher();
        using var verification = new LiveVerificationCoordinator(publisher, configuredSeverities: () => workspace.ProjectConfig);
        verification.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));
        using var mutation = new LiveMutationCoordinator(
            new LiveMutationExecutor(), _time, TimeSpan.FromMilliseconds(200), maxWorkers: 1);
        mutation.Initialize(workspace);
        await verification.OnDocumentChangedAsync(hostUri, workspace.GetDocumentSource(hostUri)!);
        await verification.OnDocumentChangedAsync(unrelatedUri, workspace.GetDocumentSource(unrelatedUri)!);
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);

        Assert.Equal(VerificationState.Failed, Assert.Single(verification.States.SnapshotForFile(hostUri)).State);
        var callerBefore = verification.States.SnapshotForFile(callerUri);
        Assert.Equal(VerificationState.Failed, Assert.Single(callerBefore, r => r.TargetFunction == "Editor.Caller.ViaHost").State);
        var proofBefore = Assert.Single(callerBefore, VerificationStatePolicy.IsForall);
        Assert.Equal(VerificationState.Verified, proofBefore.State);
        var unrelatedBefore = verification.States.SnapshotForFile(unrelatedUri);
        Assert.Equal(2, unrelatedBefore.Count);
        Assert.Equal(VerificationState.Verified, Assert.Single(unrelatedBefore, VerificationStatePolicy.IsForall).State);
        Assert.Contains("mutation unavailable (own verify rows do not pass)",
            HoverProvider.GetHover(workspace, hostUri, 3, 16, verification.States, mutation)!.Markdown,
            StringComparison.Ordinal);
        publisher.Notifications.Clear();

        var implPath = TrulicWorkspace.UriToPath(implUri)!;
        var mtime = File.GetLastWriteTimeUtc(implPath);
        WriteHostImplementation("n > 12");
        File.SetLastWriteTimeUtc(implPath, mtime);
        var handler = new TrulicWatchedFilesHandler(workspace, () => verification, () => mutation, () => null, null!, new());
        await SaveWatchedFileAsync(handler, implUri);
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);

        Assert.Equal(VerificationState.Verified, Assert.Single(verification.States.SnapshotForFile(hostUri)).State);
        var callerAfter = verification.States.SnapshotForFile(callerUri);
        Assert.Equal(VerificationState.Verified, Assert.Single(callerAfter, r => r.TargetFunction == "Editor.Caller.ViaHost").State);
        Assert.Same(proofBefore, Assert.Single(callerAfter, VerificationStatePolicy.IsForall));
        Assert.DoesNotContain(publisher.Notifications, notification => notification.Uri == unrelatedUri);
        var hostDecorations = publisher.Notifications.Last(notification => notification.Uri == hostUri).Decorations;
        Assert.Equal(LiveDecorationState.Verified, Assert.Single(hostDecorations).State);
        var hover = HoverProvider.GetHover(workspace, hostUri, 3, 16, verification.States, mutation)!.Markdown;
        Assert.Contains("rows 1/1 verified", hover, StringComparison.Ordinal);
        Assert.DoesNotContain("mutation unavailable (own verify rows do not pass)", hover, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UnknownName", "TRULIC0001", "UnknownName")]
    [InlineData("System.DateTime.Now.Ticks > n", "TRULIC3011", "System.DateTime")]
    public async Task WatchedHostSave_ClearsRunDiagnosticsAndRecoversRows(
        string brokenExpression, string diagnosticCode, string offendingName)
    {
        var hostUri = WriteFile("Host.trulic", WatchedHostSource);
        var implUri = WriteHostImplementation(brokenExpression, leadingCommentLines: 10);
        var callerUri = WriteFile("Caller.trulic", """
            module Editor.Caller
            import Editor.Host

            pure Same(n: Integer): Integer
            {
              return n

              verify "same row" { (1) == 1 }
              verify "same proof" forall (n) where n >= -100 && n <= 100 { (n) == n }
            }
            """);
        var workspace = OpenWatchedHostWorkspace(hostUri);
        using var verification = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        verification.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));
        await verification.OnDocumentChangedAsync(hostUri, workspace.GetDocumentSource(hostUri)!);
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);
        Assert.Equal(VerificationState.Unverified, Assert.Single(verification.States.SnapshotForFile(hostUri)).State);
        Assert.All(verification.States.SnapshotForFile(callerUri), result => Assert.Equal(VerificationState.Unverified, result.State));
        Assert.Equal(2, verification.States.SnapshotForFile(callerUri).Count);
        var diagnostics = TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, hostUri);
        var diagnostic = Assert.Single(diagnostics, d => d.Code?.String == diagnosticCode);
        Assert.Contains("Host.impl.cs", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(offendingName, diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(0, diagnostic.Range.Start.Line);
        Assert.DoesNotContain(
            TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, callerUri),
            d => d.Code?.String == diagnosticCode);

        WriteHostImplementation("n > 12");
        var handler = new TrulicWatchedFilesHandler(workspace, () => verification, () => null, () => null, null!, new());
        await SaveWatchedFileAsync(handler, implUri);
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);

        Assert.Empty(TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, hostUri));
        Assert.Equal(VerificationState.Verified, Assert.Single(verification.States.SnapshotForFile(hostUri)).State);
        Assert.Empty(TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, callerUri));
        var callerResults = verification.States.SnapshotForFile(callerUri);
        Assert.Equal(2, callerResults.Count);
        Assert.All(callerResults, result => Assert.Equal(VerificationState.Verified, result.State));
        var lens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(
            workspace.GetDocumentModule(callerUri)!, callerUri, verification.States));
        Assert.Equal("verified", lens.Title);
    }

    [Fact]
    public async Task WatchedHostSave_MovedStoppedProof_RecoversAtShiftedLocation()
    {
        var hostUri = WriteFile("Host.trulic", WatchedHostSource);
        var implUri = WriteHostImplementation("UnknownName");
        const string callerSource = """
            module Editor.Caller
            import Editor.Host

            pure Same(n: Integer): Integer
            {
              return n

              verify "same row" { (1) == 1 }
              verify "same proof" forall (n) where n >= -100 && n <= 100 { (n) == n }
            }
            """;
        var callerUri = WriteFile("Caller.trulic", callerSource);
        var workspace = OpenWatchedHostWorkspace(hostUri);
        workspace.OpenDocument(callerUri, callerSource.ReplaceLineEndings("\n"), version: 1);
        using var verification = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        verification.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));
        await verification.OnDocumentChangedAsync(hostUri, workspace.GetDocumentSource(hostUri)!);
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);

        var stoppedBefore = Assert.Single(verification.States.SnapshotForFile(callerUri), VerificationStatePolicy.IsForall);
        Assert.Equal(VerificationState.Unverified, stoppedBefore.State);

        var shiftedSource = "// comment 1\n// comment 2\n// comment 3\n" + callerSource.ReplaceLineEndings("\n");
        workspace.UpdateDocument(callerUri, shiftedSource, version: 2);
        await verification.OnDocumentChangedAsync(callerUri, workspace.GetDocumentSource(callerUri)!);
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);

        var repositioned = Assert.Single(verification.States.SnapshotForFile(callerUri), VerificationStatePolicy.IsForall);
        Assert.Equal(VerificationState.Unverified, repositioned.State);
        Assert.Equal(stoppedBefore.Line + 3, repositioned.Line);

        WriteHostImplementation("n > 12");
        var handler = new TrulicWatchedFilesHandler(workspace, () => verification, () => null, () => null, null!, new());
        await SaveWatchedFileAsync(handler, implUri);
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);

        Assert.Empty(TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, callerUri));
        var recovered = Assert.Single(verification.States.SnapshotForFile(callerUri), VerificationStatePolicy.IsForall);
        Assert.Equal(VerificationState.Verified, recovered.State);
        Assert.Equal(stoppedBefore.Line + 3, recovered.Line);
        var lens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(
            workspace.GetDocumentModule(callerUri)!, callerUri, verification.States));
        Assert.Equal("verified", lens.Title);
    }

    [Fact]
    public async Task WatchedHostSave_RefreshesCallerOutcomeCoverage_WithoutRerunningProofs()
    {
        var hostUri = WriteFile("Host.trulic", WatchedHostSource);
        var implUri = WriteHostImplementation("n == 1");
        const string callerSource = """
            module Editor.Caller
            import Editor.Host

            pure Classify(n: Integer): Integer
            {
              return match CheckViaHost(n) {
                Unexpected => 0,
                value => value ? 1 : 1,
              }

              verify "branches" {
                (1) == 1
                (2) == 1
              }
            }

            pure Same(n: Integer): Integer
            {
              return n

              verify "same row" { (1) == 1 }
              verify "same proof" forall (n) where n >= -100 && n <= 100 { (n) == n }
            }
            """;
        var callerUri = WriteFile("Caller.trulic", callerSource);
        var workspace = OpenWatchedHostWorkspace(hostUri);
        workspace.OpenDocument(callerUri, callerSource.ReplaceLineEndings("\n"), version: 1);
        using var verification = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        verification.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));
        await verification.OnDocumentChangedAsync(hostUri, workspace.GetDocumentSource(hostUri)!);
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);

        var proofBefore = Assert.Single(verification.States.SnapshotForFile(callerUri), VerificationStatePolicy.IsForall);
        Assert.Equal(VerificationState.Verified, proofBefore.State);
        var coverageBefore = TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, callerUri)
            .Where(d => d.Code?.String == "TRULIC3005")
            .ToList();

        // Both Classify rows now take the true branch; the false branch becomes uncovered.
        WriteHostImplementation("true");
        var handler = new TrulicWatchedFilesHandler(workspace, () => verification, () => null, () => null, null!, new());
        await SaveWatchedFileAsync(handler, implUri);
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);

        var coverageAfterLoss = TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, callerUri)
            .Where(d => d.Code?.String == "TRULIC3005")
            .ToList();
        Assert.True(coverageAfterLoss.Count > coverageBefore.Count,
            $"Expected an added TRULIC3005 after host change dropped the false branch (before={coverageBefore.Count}, after={coverageAfterLoss.Count}).");
        Assert.Same(proofBefore, Assert.Single(verification.States.SnapshotForFile(callerUri), VerificationStatePolicy.IsForall));

        // Restoring the host implementation restores branch coverage and clears the added TRULIC3005.
        WriteHostImplementation("n == 1");
        await SaveWatchedFileAsync(handler, implUri);
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);

        var coverageAfterRestore = TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, callerUri)
            .Where(d => d.Code?.String == "TRULIC3005")
            .ToList();
        Assert.Equal(coverageBefore.Count, coverageAfterRestore.Count);
        Assert.Same(proofBefore, Assert.Single(verification.States.SnapshotForFile(callerUri), VerificationStatePolicy.IsForall));
    }

    [Fact]
    public async Task ShardRunDiagnostics_ClearAfterTrulicRepair_AndConfigReverifyAll()
    {
        var hostUri = WriteFile("Host.trulic", WatchedHostSource);
        var implUri = WriteHostImplementation("UnknownName");
        WriteFile("Good.impl.cs", """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckViaHost__Impl(long n) => n > 12;
            }
            """);
        var callerUri = WriteFile("Caller.trulic", """
            module Editor.Caller
            import Editor.Host

            pure Same(n: Integer): Integer
            {
              return n

              verify "same row" { (1) == 1 }
              verify "same proof" forall (n) where n >= -100 && n <= 100 { (n) == n }
            }
            """);
        var workspace = OpenWatchedHostWorkspace(hostUri);
        using var verification = new LiveVerificationCoordinator(
            new NullDecorationPublisher(), configuredSeverities: () => workspace.ProjectConfig);
        verification.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));
        await verification.OnDocumentChangedAsync(hostUri, workspace.GetDocumentSource(hostUri)!);
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);
        Assert.Contains(
            TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, hostUri),
            d => d.Code?.String == "TRULIC0001");

        // 1. Repair via .trulic edit (repointing impl to Good.impl.cs) clears shard run diagnostics and recovers proofs.
        var repairedHost = WatchedHostSource.Replace("Host.impl.cs", "Good.impl.cs", StringComparison.Ordinal).ReplaceLineEndings("\n");
        workspace.UpdateDocument(hostUri, repairedHost, version: 2);
        await verification.OnDocumentChangedAsync(hostUri, workspace.GetDocumentSource(hostUri)!);
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);

        Assert.Empty(TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, hostUri));
        Assert.Empty(TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, callerUri));
        Assert.Equal(2, verification.States.SnapshotForFile(callerUri).Count);
        Assert.All(verification.States.SnapshotForFile(callerUri), r => Assert.Equal(VerificationState.Verified, r.State));

        // 2. Point back to broken Host.impl.cs, then fix Host.impl.cs on disk and run ReverifyAllAsync (config reload path).
        workspace.UpdateDocument(hostUri, WatchedHostSource.ReplaceLineEndings("\n"), version: 3);
        await verification.OnDocumentChangedAsync(hostUri, workspace.GetDocumentSource(hostUri)!);
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);
        Assert.Contains(
            TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, hostUri),
            d => d.Code?.String == "TRULIC0001");

        WriteHostImplementation("n > 12");
        await verification.ReverifyAllAsync();
        await verification.WorkIdle.WaitAsync(HangGuard.Bound);

        Assert.Empty(TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, hostUri));
        Assert.Empty(TrulicLanguageServer.BuildMergedDiagnostics(workspace, verification, callerUri));
        Assert.Equal(VerificationState.Verified, Assert.Single(verification.States.SnapshotForFile(hostUri)).State);
    }

    private const string WatchedHostSource = """
        extern module Editor.Host impl "Host.impl.cs"

        public extern CheckViaHost(n: Integer): Boolean
          because "pure host threshold"
          verify "host boundary" { (12) == false }
        """;

    private string WriteHostImplementation(string expression, int leadingCommentLines = 0)
    {
        var header = leadingCommentLines > 0
            ? string.Join("\n", Enumerable.Range(1, leadingCommentLines).Select(i => $"// leading comment {i}")) + "\n"
            : "";
        return WriteFile("Host.impl.cs", header + $$"""
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckViaHost__Impl(long n) => {{expression}};
            }
            """);
    }

    private TrulicWorkspace OpenWatchedHostWorkspace(string hostUri)
    {
        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        workspace.OpenDocument(hostUri, WatchedHostSource.ReplaceLineEndings("\n"), version: 1);
        return workspace;
    }

    private static Task SaveWatchedFileAsync(TrulicWatchedFilesHandler handler, string uri) =>
        handler.Handle(new DidChangeWatchedFilesParams
        {
            Changes = new Container<FileEvent>(new FileEvent { Uri = DocumentUri.From(uri), Type = FileChangeType.Changed }),
        }, CancellationToken.None);

    private sealed class RecordingDecorationPublisher : ILiveDecorationPublisher
    {
        public ConcurrentQueue<LiveDecorationsParams> Notifications { get; } = new();

        public void Publish(LiveDecorationsParams payload) => Notifications.Enqueue(payload);
    }

    [Fact]
    public async Task StdioLanguageServer_ShowsCurrentLiveMutationEvidence_AfterUnsavedEdits()
    {
        var activeUri = WriteFile("Active.trulic", ActiveInitialSource);
        var callerUri = WriteFile("Caller.trulic", CallerWeakSource);
        var rootUri = TrulicWorkspace.PathToUri(_root);

        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));

        var serverTask = TrulicLanguageServer.StartAsync(
            clientToServer.Reader.AsStream(),
            serverToClient.Writer.AsStream(),
            cts.Token);

        var rpc = new JsonRpcClient(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream());
        try
        {
            await rpc.SendRequestAsync("initialize", new
            {
                processId = Environment.ProcessId,
                rootUri,
                capabilities = new { },
            }, cts.Token);
            await rpc.SendNotificationAsync("initialized", new { }, cts.Token);

            await rpc.SendNotificationAsync("textDocument/didOpen", new
            {
                textDocument = new { uri = activeUri, languageId = "trulic", version = 1, text = ActiveInitialSource.ReplaceLineEndings("\n") },
            }, cts.Token);
            await rpc.SendNotificationAsync("textDocument/didOpen", new
            {
                textDocument = new { uri = callerUri, languageId = "trulic", version = 1, text = CallerWeakSource.ReplaceLineEndings("\n") },
            }, cts.Token);

            // Unsaved edit to Active (threshold 10 -> 12).
            await rpc.SendNotificationAsync("textDocument/didChange", new
            {
                textDocument = new { uri = activeUri, version = 2 },
                contentChanges = new[] { new { text = ActiveSource.ReplaceLineEndings("\n") } },
            }, cts.Token);

            var expectedWeakHover = PassesHoverHead
                + "**Status:** rows 2/2 verified · mutation current (rows only): 1 variants · 1 not told apart by rows\n";
            var hoverWeak = await PollHoverAsync(
                rpc, activeUri, line: 2, character: 5,
                expectedSubstring: "mutation current (rows only): 1 variants · 1 not told apart by rows",
                cts.Token);
            Assert.Equal(expectedWeakHover, hoverWeak);

            // Unsaved edit to Caller row ((20) == true -> (12) == false), no edit to Active.
            await rpc.SendNotificationAsync("textDocument/didChange", new
            {
                textDocument = new { uri = callerUri, version = 2 },
                contentChanges = new[] { new { text = CallerStrongSource.ReplaceLineEndings("\n") } },
            }, cts.Token);

            var expectedStrongHover = PassesHoverHead
                + "**Status:** rows 2/2 verified · mutation current (rows only): 1 variants · 1 by rows\n";
            var hoverStrong = await PollHoverAsync(
                rpc, activeUri, line: 2, character: 5,
                expectedSubstring: "mutation current (rows only): 1 variants · 1 by rows",
                cts.Token);
            Assert.Equal(expectedStrongHover, hoverStrong);

            // Confirm no build projection or baseline file was written.
            Assert.False(File.Exists(Path.Combine(_root, ".trulic", "mutation-results.json")));
            Assert.False(File.Exists(Path.Combine(_root, "mutation-baseline.json")));

            await rpc.SendRequestAsync("shutdown", new { }, cts.Token);
            await rpc.SendNotificationAsync("exit", new { }, cts.Token);
            await clientToServer.Writer.CompleteAsync();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await cts.CancelAsync();
            await clientToServer.Writer.CompleteAsync();
            await serverToClient.Reader.CompleteAsync();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch { /* expected on cancel */ }
        }
    }

    private static async Task<string> PollHoverAsync(
        JsonRpcClient rpc, string uri, int line, int character, string expectedSubstring, CancellationToken ct)
    {
        var deadline = System.DateTime.UtcNow + TimeSpan.FromSeconds(20);
        var last = string.Empty;
        while (System.DateTime.UtcNow < deadline)
        {
            var response = await rpc.SendRequestAsync("textDocument/hover", new
            {
                textDocument = new { uri },
                position = new { line, character },
            }, ct);
            if (response.TryGetProperty("result", out var result)
                && result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("contents", out var contents)
                && contents.TryGetProperty("value", out var value))
            {
                last = value.GetString() ?? string.Empty;
                if (last.Contains(expectedSubstring, StringComparison.Ordinal))
                    return last;
            }
            await Task.Delay(100, ct);
        }
        throw new TimeoutException($"Hover never reached '{expectedSubstring}'. Last hover:\n{last}");
    }

    private sealed class NullDecorationPublisher : ILiveDecorationPublisher
    {
        public void Publish(LiveDecorationsParams payload) { }
    }

    private sealed class JsonRpcClient(Stream writeStream, Stream readStream)
    {
        private int _nextId;

        public async Task SendNotificationAsync(string method, object? parameters, CancellationToken ct)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", method, @params = parameters });
            await WriteMessageAsync(payload, ct);
        }

        public async Task<JsonElement> SendRequestAsync(string method, object? parameters, CancellationToken ct)
        {
            var id = Interlocked.Increment(ref _nextId);
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, method, @params = parameters });
            await WriteMessageAsync(payload, ct);

            while (true)
            {
                using var doc = await ReadMessageAsync(ct);
                var root = doc.RootElement;
                if (root.TryGetProperty("id", out var respId)
                    && respId.ValueKind == JsonValueKind.Number
                    && respId.GetInt32() == id)
                {
                    return root.Clone();
                }
            }
        }

        private async Task WriteMessageAsync(byte[] body, CancellationToken ct)
        {
            var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
            await writeStream.WriteAsync(header, ct);
            await writeStream.WriteAsync(body, ct);
            await writeStream.FlushAsync(ct);
        }

        private async Task<JsonDocument> ReadMessageAsync(CancellationToken ct)
        {
            var contentLength = -1;
            var lineBytes = new List<byte>();
            var one = new byte[1];
            while (true)
            {
                lineBytes.Clear();
                while (true)
                {
                    var read = await readStream.ReadAsync(one, ct);
                    if (read == 0) throw new EndOfStreamException("LSP server closed stdout.");
                    if (one[0] == '\n') break;
                    if (one[0] != '\r') lineBytes.Add(one[0]);
                }
                if (lineBytes.Count == 0)
                    break;
                var line = Encoding.ASCII.GetString(lineBytes.ToArray());
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    contentLength = int.Parse(line["Content-Length:".Length..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
            }

            if (contentLength < 0)
                throw new InvalidDataException("Missing Content-Length header from LSP server.");

            var buffer = new byte[contentLength];
            var offset = 0;
            while (offset < contentLength)
            {
                var read = await readStream.ReadAsync(buffer.AsMemory(offset, contentLength - offset), ct);
                if (read == 0) throw new EndOfStreamException("Truncated LSP payload.");
                offset += read;
            }
            return JsonDocument.Parse(buffer);
        }
    }
}
