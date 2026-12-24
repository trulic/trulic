using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Time.Testing;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax.Views;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

public sealed class ExplorationAndLiveMutationSurfaceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-explore-surface-" + Guid.NewGuid().ToString("N"));

    public ExplorationAndLiveMutationSurfaceTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed class RecordingProgressSink : IMutationProgressSink
    {
        private readonly object _gate = new();
        public List<(string Kind, string? Message)> Events { get; } = [];

        public void Begin(string message) { lock (_gate) Events.Add(("Begin", message)); }
        public void Report(string message) { lock (_gate) Events.Add(("Report", message)); }
        public void End() { lock (_gate) Events.Add(("End", null)); }
    }

    private sealed class GatedExecutor : ILiveMutationExecutor
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<LiveMutationBatchOutput> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<LiveMutationBatchOutput> ExecuteAsync(LiveMutationBatchRequest request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await using var reg = cancellationToken.Register(() => Release.TrySetCanceled(cancellationToken));
            return await Release.Task.ConfigureAwait(false);
        }

        public void Dispose() { }
    }

    [Fact]
    public async Task LiveMutationCoordinator_ReportsWorkDoneProgress_AndSurfacesLiveSurvivorsInCodeLens()
    {
        const string source = """
            module Probe.Live

            pure Fee(n: Integer): Integer {
              return n > 20 ? 12 : 5

              verify "low" {
                (10) == 5
              }
            }
            """;
        var path = Path.Combine(_root, "Live.trulic");
        File.WriteAllText(path, source);
        var uri = TrulicWorkspace.PathToUri(path);

        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, source, version: 1);

        var time = new FakeTimeProvider();
        var sink = new RecordingProgressSink();
        var executor = new GatedExecutor();
        LiveMutationRunRecord? completed = null;
        using var coordinator = new LiveMutationCoordinator(
            executor,
            timeProvider: time,
            idleDelay: TimeSpan.FromMilliseconds(100),
            maxWorkers: 1,
            onBatchCompleted: r => completed = r,
            progressSink: sink);
        coordinator.Initialize(workspace);

        var edited = source.Replace("12", "15", StringComparison.Ordinal);
        workspace.UpdateDocument(uri, edited, version: 2);
        coordinator.OnWorkspaceChanged(workspace, uri);
        time.Advance(TimeSpan.FromMilliseconds(100));

        await executor.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // While running, progress has begun and CodeLens shows checking.
        Assert.Contains(sink.Events, e => e.Kind == "Begin" && e.Message!.Contains("1 declaration", StringComparison.Ordinal));
        var checkingSnapshot = workspace.Snapshot(uri)!;
        var checkingLenses = MutationAndExplorationCodeLensProvider.GetCodeLenses(
            workspace, uri, checkingSnapshot.Module!, "Probe.Live", states: null, coordinator);
        Assert.Equal(["mutation: checking…"], checkingLenses.Select(l => l.Title));

        // Complete the batch with 1 surviving variant.
        var hashes = MutationStatus.CurrentHashes(workspace.GetAnalyzedScope("Probe.Live"), "Probe.Live.Fee")!.Value;
        executor.Release.SetResult(new LiveMutationBatchOutput(
            BaselineUnavailable: false,
            CountsByTarget: new Dictionary<string, DocMutationCounts>(StringComparer.Ordinal)
            {
                ["Probe.Live.Fee"] = new DocMutationCounts(Variants: 2, ByRow: 1, ByDefect: 0, ByAnalysis: 0, ByProof: 0, EquivalentZ3: 0, EquivalentExhaustive: 0, Survivors: 1, NoIndependentOracle: 0, Unassessed: 0),
            },
            MeasuredHashes: new Dictionary<string, (string Logic, string Rows)>(StringComparer.Ordinal)
            {
                ["Probe.Live.Fee"] = hashes,
            },
            SkippedDeclarations: new HashSet<string>(StringComparer.Ordinal),
            BaselineHostStamps: new Dictionary<string, string>(StringComparer.Ordinal),
            BaselineLoadCount: 0,
            EvaluatedBaseline: true,
            BaselineModules: ["Probe.Live"],
            BaselineRefusal: null,
            CompiledModules: [],
            ExecutedRows: [],
            VariantExecutedRowCount: 2,
            Timings: new LiveMutationStageTimings(0, 0, 0, 0, 0, 0, 0, 0)));

        await coordinator.WorkIdle.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(completed);
        Assert.True(completed!.Published);
        Assert.Equal("End", sink.Events[^1].Kind);

        var doneLenses = MutationAndExplorationCodeLensProvider.GetCodeLenses(
            workspace, uri, checkingSnapshot.Module!, "Probe.Live", states: null, coordinator);
        Assert.Equal(["mutation: 1 not told apart by rows"], doneLenses.Select(l => l.Title));

        // ADR-0046: live mutation must never publish TRULIC3017 in diagnostics.
        var diagnostics = TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator: null, uri);
        Assert.DoesNotContain(diagnostics, d => d.Code?.String == DiagnosticCodes.IndistinguishableMutationVariant);
    }

    [Fact]
    public void BuildExplorationDraftsAndConfirmedFailures_SurfaceInCodeLensAndDiagnostics()
    {
        const string source = """
            module Probe.Explore

            pure Fee(n: Integer): Integer {
              return n > 20 ? 12 : 5

              verify "low" {
                (10) == 5
              }
            }
            """;
        var path = Path.Combine(_root, "Explore.trulic");
        File.WriteAllText(path, source);
        var uri = TrulicWorkspace.PathToUri(path);

        var run = VerifyRunner.Run(_root);
        var config = new Compiler.Config.ExplorationConfig(Budget: 30);
        var checks = ProjectExploration.Run(run, config, default);
        var plan = ProjectExploration.Suggest(run, checks, [], config.Budget, default);
        var draft = ExplorationFeedback.Describe(Assert.Single(plan.Choices), new DocMutationRedaction(run.Modules));
        ExplorationFeedback.Write(_root, run with { Searches = DocWorkEntries.Searches(checks, config, 42) },
            checks, [draft]);

        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, source, version: 1);

        // Drafts surface via CodeLens without adding noise to diagnostics.
        var snapshot = workspace.Snapshot(uri)!;
        var draftLenses = MutationAndExplorationCodeLensProvider.GetCodeLenses(
            workspace, uri, snapshot.Module!, "Probe.Explore", states: null, liveMutation: null);
        Assert.Equal(["exploration: 1 draft available"], draftLenses.Select(l => l.Title));
        Assert.Empty(ExplorationStatus.Diagnostics(workspace, uri));

        // Now test a rule with a confirmed build exploration failure (ArithmeticOverflow on unconstrained n * 2).
        const string failingSource = """
            module Probe.ExploreFail

            pure Double(n: Integer): Integer {
              return n * 2

              verify "even" {
                (4) == 8
              }
            }
            """;
        var failRoot = Path.Combine(_root, "fail-proj");
        Directory.CreateDirectory(failRoot);
        File.WriteAllText(Path.Combine(failRoot, "trulic.json"), "{}");
        var failPath = Path.Combine(failRoot, "Fail.trulic");
        File.WriteAllText(failPath, failingSource);
        var failUri = TrulicWorkspace.PathToUri(failPath);

        var failRun = VerifyRunner.Run(failRoot);
        var failChecks = ProjectExploration.RunProject(failRun, new Compiler.Config.ExplorationConfig(Budget: 60), default);
        Assert.Contains(failChecks, c => c.Failed);
        ExplorationFeedback.Write(failRoot, failRun with { Searches = DocWorkEntries.Searches(failChecks, config, 42) },
            failChecks, []);

        var failWorkspace = new TrulicWorkspace();
        failWorkspace.InitializeRoot(failRoot, configPath: Path.Combine(failRoot, "trulic.json"));
        failWorkspace.OpenDocument(failUri, failingSource, version: 1);

        var failDiags = ExplorationStatus.Diagnostics(failWorkspace, failUri);
        Assert.NotEmpty(failDiags);
        Assert.All(failDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

        var failSnapshot = failWorkspace.Snapshot(failUri)!;
        var failLenses = MutationAndExplorationCodeLensProvider.GetCodeLenses(
            failWorkspace, failUri, failSnapshot.Module!, "Probe.ExploreFail", states: null, liveMutation: null);
        Assert.Contains(failLenses, l => l.Title.Contains("confirmed failure", StringComparison.Ordinal));
    }

    [Fact]
    public void ExploreRuleAt_RunsOnDemandWithoutConfig_AndWithholdsProtectedValues()
    {
        const string source = """
            module Probe.OnDemand

            tag Secret propagates redacts

            pure Sign(n: Integer): Integer {
              return n > 0 ? 1 : 0

              verify "basic" {
                (2) == 1
                (0) == 0
              }
            }

            pure Double(n: Integer): Integer {
              return n * 2

              verify "basic" {
                (2) == 4
              }
            }

            pure Hide(n: @Secret Integer): Integer {
              return n * 2

              verify "secret" {
                (987654) == 1975308
              }
            }
            """;
        var path = Path.Combine(_root, "OnDemand.trulic");
        File.WriteAllText(path, source);
        var uri = TrulicWorkspace.PathToUri(path);

        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, source, version: 1);

        // Safe pure function (line 6, column 3): no defect found.
        var safe = ExplorationStatus.ExploreRuleAt(workspace, uri, line: 6, column: 3, budget: 24, CancellationToken.None);
        Assert.NotNull(safe);
        Assert.Equal("Probe.OnDemand.Sign", safe!.Target);
        Assert.Equal("Sign", safe.FunctionName);
        Assert.False(safe.Withheld);
        Assert.True(safe.Checked > 0);
        Assert.Null(safe.Defect);

        // Unconstrained n * 2 (line 15, column 3): finds possible ArithmeticOverflow with a sample input.
        var overflow = ExplorationStatus.ExploreRuleAt(workspace, uri, line: 15, column: 3, budget: 24, CancellationToken.None);
        Assert.NotNull(overflow);
        Assert.Equal("Probe.OnDemand.Double", overflow!.Target);
        Assert.False(overflow.Withheld);
        Assert.Equal("ArithmeticOverflow", overflow.Defect);
        Assert.NotNull(overflow.SampleInput);

        // Protected function with overflow (line 23, column 3): evidence must still be withheld (ADR-0077).
        var secret = ExplorationStatus.ExploreRuleAt(workspace, uri, line: 23, column: 3, budget: 24, CancellationToken.None);
        Assert.NotNull(secret);
        Assert.Equal("Probe.OnDemand.Hide", secret!.Target);
        Assert.True(secret.Withheld);
        Assert.Null(secret.SampleInput);
        Assert.Null(secret.Defect);
        Assert.DoesNotContain("987654", secret.Summary, StringComparison.Ordinal);

        // Cursor on module header (line 1, column 1): no enclosing function -> null.
        Assert.Null(ExplorationStatus.ExploreRuleAt(workspace, uri, line: 1, column: 1, budget: 24, CancellationToken.None));
    }

    [Fact]
    public void ExploreRuleAt_RunsAContextualRule()
    {
        const string source = """
            module Probe.Clock

            contextual NextMonth(due: Date): Integer
              using [Moment]
            {
              return Moment.in(Zone.Utc).Date > due ? 9223372036854775807 + due.Month : 0

              verify "before the due date" {
                ("2026-01-31", Moment: "2026-01-01T00:00:00Z") == 0
              }
            }
            """;
        var path = Path.Combine(_root, "Clock.trulic");
        File.WriteAllText(path, source);
        var uri = TrulicWorkspace.PathToUri(path);
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, source, version: 1);

        var response = ExplorationStatus.ExploreRuleAt(workspace, uri, line: 6, column: 3, budget: 24, CancellationToken.None);

        Assert.Equal(("Probe.Clock.NextMonth", "ArithmeticOverflow"), (response?.Target, response?.Defect));
        Assert.Contains("Moment = ", response!.SampleInput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TrulicExploreRequest_ReturnsCamelCaseWirePayloadOverJsonRpc()
    {
        const string source = """
            module Probe.RpcExplore

            pure Double(n: Integer): Integer {
              return n * 2

              verify "basic" {
                (2) == 4
              }
            }
            """;
        var path = Path.Combine(_root, "RpcExplore.trulic");
        File.WriteAllText(path, source.ReplaceLineEndings("\n"));
        var uri = TrulicWorkspace.PathToUri(path);
        var rootUri = TrulicWorkspace.PathToUri(_root);

        var clientToServer = new System.IO.Pipelines.Pipe();
        var serverToClient = new System.IO.Pipelines.Pipe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var serverTask = TrulicLanguageServer.StartAsync(
            clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream(), cts.Token);
        var rpc = new StdioJsonRpcClient(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream());
        try
        {
            await rpc.SendRequestAsync("initialize", new { processId = Environment.ProcessId, rootUri, capabilities = new { } }, cts.Token);
            await rpc.SendNotificationAsync("initialized", new { }, cts.Token);
            await rpc.SendNotificationAsync("textDocument/didOpen", new
            {
                textDocument = new { uri, languageId = "trulic", version = 1, text = source.ReplaceLineEndings("\n") },
            }, cts.Token);

            var response = await rpc.SendRequestAsync(TrulicExploreMethod.Name, new { uri, line = 3, character = 2, budget = 24 }, cts.Token);
            var result = response.GetProperty("result");
            Assert.Equal("Probe.RpcExplore.Double", result.GetProperty("target").GetString());
            Assert.Equal("Double", result.GetProperty("functionName").GetString());
            Assert.False(result.GetProperty("withheld").GetBoolean());
            Assert.True(result.GetProperty("checked").GetInt32() > 0);
            Assert.Equal("ArithmeticOverflow", result.GetProperty("defect").GetString());
            Assert.True(result.GetProperty("elapsedMs").GetDouble() >= 0);
            Assert.Equal(System.Text.Json.JsonValueKind.Array, result.GetProperty("buildFindings").ValueKind);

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
}
