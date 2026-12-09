using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.Time.Testing;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Docs;
using Trulic.Lsp.Handlers;
using Trulic.Lsp.Verification;
using Trulic.Runtime.Internal.Verification;
using Trulic.Testing;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Xunit;
using Trulic.Compiler.Lowering;
using Policy = Trulic.Lsp.MutationFeedbackPolicy;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// Deterministic concurrency, cancellation, freshness, pool-bound, priority,
/// and shutdown-drain tests for <see cref="LiveMutationCoordinator"/> using a
/// gated <see cref="ILiveMutationExecutor"/> fake and
/// <see cref="FakeTimeProvider"/> (#1463 criterion 6).
/// </summary>
public sealed class LiveMutationConcurrencyTests : IDisposable
{
    private readonly string _root;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));

    public LiveMutationConcurrencyTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "trulic-live-mut-conc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private string WriteModule(string fileName, string source)
    {
        var path = Path.Combine(_root, fileName);
        File.WriteAllText(path, source);
        return TrulicWorkspace.PathToUri(path);
    }

    private static string SimpleModule(string name, int threshold) => $$"""
        module {{name}}

        pure Passes(n: Integer): Boolean
          verify "basic" {
            (5) == false
            (20) == true
          }
        {
          return n > {{threshold}};
        }
        """;

    [Fact]
    public async Task EditDuringCheck_CancelsObsoleteInFlightBatch()
    {
        var uri = WriteModule("Active.trulic", SimpleModule("Editor.Active", 10));
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, SimpleModule("Editor.Active", 10));

        using var fake = new GatedFakeExecutor(honorCancellation: true);
        using var coordinator = new LiveMutationCoordinator(fake, _time, TimeSpan.FromMilliseconds(200), maxWorkers: 2);
        coordinator.Initialize(workspace);

        workspace.UpdateDocument(uri, SimpleModule("Editor.Active", 12), version: 2);
        coordinator.OnWorkspaceChanged(workspace, uri);

        Assert.Equal(Policy.LiveEvidenceState.Pending, coordinator.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);

        _time.Advance(TimeSpan.FromMilliseconds(200));
        var first = await fake.WaitForCallAsync(0);
        Assert.Equal(Policy.LiveEvidenceState.Checking, coordinator.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);

        // Superseding edit cancels the in-flight batch immediately.
        workspace.UpdateDocument(uri, SimpleModule("Editor.Active", 14), version: 3);
        coordinator.OnWorkspaceChanged(workspace, uri);

        Assert.True(await first.WaitCancelledAsync(HangGuard.Bound),
            "Superseding edit did not cancel the in-flight mutation check.");
        Assert.Equal(Policy.LiveEvidenceState.Pending, coordinator.GetLiveEvidence(workspace, "Editor.Active", "Passes").State);

        // Idle fires again for snapshot 3 and publishes cleanly.
        _time.Advance(TimeSpan.FromMilliseconds(200));
        var second = await fake.WaitForCallAsync(1);
        second.Release(new DocMutationCounts(1, 1, 0, 0, 0, 0, 0, 0, 0, 0));
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);

        var evidence = coordinator.GetLiveEvidence(workspace, "Editor.Active", "Passes");
        Assert.Equal(Policy.LiveEvidenceState.Current, evidence.State);
        Assert.Equal(1, evidence.Counts!.ByRow);
    }

    [Fact]
    public async Task SupersededSnapshotResult_IsRejected_AndNegativeControlExposesBypass()
    {
        // First run with the production freshness guard: a late result from snapshot 1
        // must NOT overwrite snapshot 2's pending state, even if the executor ignores cancellation.
        var (rejectedState, rejectedPublished) = await RunSupersededScenarioAsync(publishGuard: null);
        Assert.False(rejectedPublished);
        Assert.Equal(Policy.LiveEvidenceState.Pending, rejectedState);

        // Negative control: disabling the freshness guard allows the stale snapshot 1
        // result to publish as Current — proving the assertion goes red without the guard.
        var (leakedState, leakedPublished) = await RunSupersededScenarioAsync(publishGuard: _ => true);
        Assert.True(leakedPublished);
        Assert.Equal(Policy.LiveEvidenceState.Current, leakedState);
    }

    private async Task<(Policy.LiveEvidenceState State, bool Published)> RunSupersededScenarioAsync(
        Func<LiveMutationPublishCheck, bool>? publishGuard)
    {
        var runRoot = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runRoot);
        File.WriteAllText(Path.Combine(runRoot, "trulic.json"), "{}");
        var filePath = Path.Combine(runRoot, "Superseded.trulic");
        File.WriteAllText(filePath, SimpleModule("Editor.Superseded", 10));
        var uri = TrulicWorkspace.PathToUri(filePath);

        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(runRoot, configPath: Path.Combine(runRoot, "trulic.json"));
        workspace.OpenDocument(uri, SimpleModule("Editor.Superseded", 10));

        var batchDone = new TaskCompletionSource<LiveMutationRunRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fake = new GatedFakeExecutor(honorCancellation: false);
        using var coordinator = new LiveMutationCoordinator(
            fake,
            _time,
            TimeSpan.FromMilliseconds(200),
            maxWorkers: 1,
            onBatchCompleted: r => batchDone.TrySetResult(r),
            publishGuard: publishGuard);
        coordinator.Initialize(workspace);

        // Snapshot 1 -> start check and hold it at the gate.
        workspace.UpdateDocument(uri, SimpleModule("Editor.Superseded", 12), version: 2);
        coordinator.OnWorkspaceChanged(workspace, uri);
        _time.Advance(TimeSpan.FromMilliseconds(200));
        var first = await fake.WaitForCallAsync(0);

        // Snapshot 2 arrives while snapshot 1 is still in flight; then revert text
        // to snapshot 1's exact hashes (snapshot 3) so only SnapshotVersion differs!
        workspace.UpdateDocument(uri, SimpleModule("Editor.Superseded", 14), version: 3);
        coordinator.OnWorkspaceChanged(workspace, uri);
        workspace.UpdateDocument(uri, SimpleModule("Editor.Superseded", 12), version: 4);
        coordinator.OnWorkspaceChanged(workspace, uri);

        // Release stale snapshot 1 result (do not advance timer for snapshot 3).
        first.Release(new DocMutationCounts(1, 0, 0, 0, 0, 0, 0, 1, 0, 0));
        var record = await batchDone.Task.WaitAsync(HangGuard.Bound);
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);

        var evidence = coordinator.GetLiveEvidence(workspace, "Editor.Superseded", "Passes");
        return (evidence.State, record.Published);
    }

    [Fact]
    public async Task Dispose_CancelsAndDrainsAdmittedWorkWithinBound()
    {
        var uri = WriteModule("Drain.trulic", SimpleModule("Editor.Drain", 10));
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, SimpleModule("Editor.Drain", 10));

        var fake = new GatedFakeExecutor(honorCancellation: true);
        var coordinator = new LiveMutationCoordinator(fake, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 1);
        coordinator.Initialize(workspace);

        workspace.UpdateDocument(uri, SimpleModule("Editor.Drain", 12), version: 2);
        coordinator.OnWorkspaceChanged(workspace, uri);
        _time.Advance(TimeSpan.FromMilliseconds(100));
        var call = await fake.WaitForCallAsync(0);

        var disposeTask = Task.Run(coordinator.Dispose);
        Assert.True(await call.WaitCancelledAsync(HangGuard.Bound),
            "Dispose did not cancel the admitted mutation batch.");
        await disposeTask.WaitAsync(HangGuard.Bound);
        await coordinator.DisposalCompleted.WaitAsync(HangGuard.Bound);
    }

    [Fact]
    public async Task WorkerPoolBound_CapsConcurrentBatches()
    {
        var uris = new[]
        {
            WriteModule("M1.trulic", SimpleModule("Editor.M1", 10)),
            WriteModule("M2.trulic", SimpleModule("Editor.M2", 10)),
            WriteModule("M3.trulic", SimpleModule("Editor.M3", 10)),
            WriteModule("M4.trulic", SimpleModule("Editor.M4", 10)),
        };
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        for (var i = 0; i < uris.Length; i++)
            workspace.OpenDocument(uris[i], SimpleModule($"Editor.M{i + 1}", 10));

        using var fake = new GatedFakeExecutor(honorCancellation: true);
        using var coordinator = new LiveMutationCoordinator(fake, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 2);
        coordinator.Initialize(workspace);

        for (var i = 0; i < uris.Length; i++)
        {
            workspace.UpdateDocument(uris[i], SimpleModule($"Editor.M{i + 1}", 12), version: 2);
            coordinator.OnWorkspaceChanged(workspace, uris[i]);
        }

        _time.Advance(TimeSpan.FromMilliseconds(100));

        var c0 = await fake.WaitForCallAsync(0);
        var c1 = await fake.WaitForCallAsync(1);

        // While two batches hold the pool slots, a third must not enter.
        Assert.False(await fake.TryWaitForCallAsync(2, TimeSpan.FromMilliseconds(200)),
            "More than maxWorkers (2) mutation batches entered concurrently.");
        Assert.Equal(2, fake.MaxObservedConcurrency);

        var ok = new DocMutationCounts(1, 1, 0, 0, 0, 0, 0, 0, 0, 0);
        c0.Release(ok);
        c1.Release(ok);

        var c2 = await fake.WaitForCallAsync(2);
        var c3 = await fake.WaitForCallAsync(3);
        c2.Release(ok);
        c3.Release(ok);

        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
        Assert.Equal(2, fake.MaxObservedConcurrency);
    }

    [Fact]
    public async Task InstantEditLane_ReturnsPromptly_WhileMutationBatchIsHeld()
    {
        var uri = WriteModule("Lane.trulic", SimpleModule("Editor.Lane", 10));
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, SimpleModule("Editor.Lane", 10));

        var publisher = new RecordingDecorationPublisher();
        using var liveVerify = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        // Wire the REAL LiveMutationExecutor to liveVerify + a gated IVariantExecutionStage
        // so the batch genuinely calls liveVerify.TryCaptureMutationBaselineAsync (real
        // _driverLock + DriverPool) before holding mid-flight inside MutationRunner.
        var gatedStage = new GatedVariantStage();
        using var executor = new LiveMutationExecutor(liveVerify, new MutationRunner(stage: gatedStage));
        using var mutation = new LiveMutationCoordinator(executor, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 1);
        mutation.Initialize(workspace);

        workspace.UpdateDocument(uri, SimpleModule("Editor.Lane", 12), version: 2);
        await liveVerify.OnDocumentChangedAsync(uri, workspace.GetDocumentModule(uri)!);
        mutation.OnWorkspaceChanged(workspace, uri);

        // Start a real mutation batch: warm baseline capture runs through liveVerify,
        // then variant execution pauses at gatedStage.
        _time.Advance(TimeSpan.FromMilliseconds(100));
        await gatedStage.WaitEnteredAsync(HangGuard.Bound);

        // Apply a fresh edit on the instant verification lane while mutation is held.
        workspace.UpdateDocument(uri, SimpleModule("Editor.Lane", 14), version: 3);
        var instantTask = liveVerify.OnDocumentChangedAsync(uri, workspace.GetDocumentModule(uri)!);
        var finished = await Task.WhenAny(instantTask, Task.Delay(HangGuard.Bound));

        Assert.True(finished == instantTask,
            "Instant verification lane stalled while a live mutation batch was held.");
        await instantTask;

        // Release the held variant cleanly and drain.
        gatedStage.Release();
        await mutation.WorkIdle.WaitAsync(HangGuard.Bound);
    }

    [Fact]
    public async Task CancelledMultiTargetBatch_RequeuesUneditedSibling_SoItReachesCurrent()
    {
        static string TwoFunctions(int a, int b) => $$"""
            module Editor.Pair

            pure First(n: Integer): Boolean
              verify "a" {
                (5) == false
                (20) == true
              }
            {
              return n > {{a}};
            }

            pure Second(n: Integer): Boolean
              verify "b" {
                (5) == false
                (20) == true
              }
            {
              return n > {{b}};
            }
            """;

        var uri = WriteModule("Pair.trulic", TwoFunctions(10, 10));
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, TwoFunctions(10, 10));

        using var fake = new GatedFakeExecutor(honorCancellation: true);
        using var coordinator = new LiveMutationCoordinator(fake, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 1);
        coordinator.Initialize(workspace);

        // Edit both First and Second so they run together in one batch.
        workspace.UpdateDocument(uri, TwoFunctions(12, 12), version: 2);
        coordinator.OnWorkspaceChanged(workspace, uri);
        _time.Advance(TimeSpan.FromMilliseconds(100));

        var batch1 = await fake.WaitForCallAsync(0);
        Assert.Equal(2, batch1.Request.Targets.Count);
        Assert.Equal(Policy.LiveEvidenceState.Checking, coordinator.GetLiveEvidence(workspace, "Editor.Pair", "First").State);
        Assert.Equal(Policy.LiveEvidenceState.Checking, coordinator.GetLiveEvidence(workspace, "Editor.Pair", "Second").State);

        // Edit ONLY First while the shared batch is in flight; Second's hashes do NOT move.
        workspace.UpdateDocument(uri, TwoFunctions(14, 12), version: 3);
        coordinator.OnWorkspaceChanged(workspace, uri);

        Assert.True(await batch1.WaitCancelledAsync(HangGuard.Bound));
        // Neither First nor unedited sibling Second may strand in Checking.
        Assert.Equal(Policy.LiveEvidenceState.Pending, coordinator.GetLiveEvidence(workspace, "Editor.Pair", "First").State);
        Assert.Equal(Policy.LiveEvidenceState.Pending, coordinator.GetLiveEvidence(workspace, "Editor.Pair", "Second").State);

        // Next idle tick re-runs both First and the re-queued sibling Second, so both reach Current.
        _time.Advance(TimeSpan.FromMilliseconds(100));
        var batch2 = await fake.WaitForCallAsync(1);
        Assert.Equal(
            ["Editor.Pair.First", "Editor.Pair.Second"],
            batch2.Request.Targets.Select(t => t.TargetFqn).OrderBy(n => n, StringComparer.Ordinal).ToArray());

        batch2.Release(new DocMutationCounts(1, 1, 0, 0, 0, 0, 0, 0, 0, 0));
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);

        Assert.Equal(Policy.LiveEvidenceState.Current, coordinator.GetLiveEvidence(workspace, "Editor.Pair", "First").State);
        Assert.Equal(Policy.LiveEvidenceState.Current, coordinator.GetLiveEvidence(workspace, "Editor.Pair", "Second").State);
    }

    [Fact]
    public async Task SchedulingOrder_RunsEditedPureBeforeAffectedPureBeforeHost()
    {
        var activeSource = SimpleModule("Editor.Active", 10);
        const string callerSource = """
            module Editor.Caller

            import Editor.Active

            pure Calls(n: Integer): Boolean
              verify "calls" {
                (20) == true
              }
            {
              return Passes(n);
            }
            """;
        var hostImpl = Path.Combine(_root, "Host.impl.cs");
        File.WriteAllText(hostImpl, """
            namespace Editor.Host;
            public static partial class HostFunctions
            {
                private static partial bool Wrap__Impl(long n) => n > 0;
            }
            """);
        const string hostSource = """
            extern module Editor.Host impl "Host.impl.cs"

            public extern Wrap(n: Integer): Boolean
              because "pure check"
              verify "wrap" {
                (1) == true
              }
            """;

        var activeUri = WriteModule("Active.trulic", activeSource);
        var callerUri = WriteModule("Caller.trulic", callerSource);
        var hostUri = WriteModule("Host.trulic", hostSource);

        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(activeUri, activeSource);
        workspace.OpenDocument(callerUri, callerSource);
        workspace.OpenDocument(hostUri, hostSource);

        using var fake = new GatedFakeExecutor(honorCancellation: true);
        using var mutation = new LiveMutationCoordinator(fake, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 1);
        mutation.Initialize(workspace);

        // Edit Host first (queued), then Active (edited file = Active; Caller is affected pure).
        workspace.UpdateDocument(hostUri, hostSource.Replace("(1) == true", "(2) == true", StringComparison.Ordinal), version: 2);
        mutation.OnWorkspaceChanged(workspace, hostUri);
        workspace.UpdateDocument(activeUri, SimpleModule("Editor.Active", 12), version: 2);
        mutation.OnWorkspaceChanged(workspace, activeUri);

        _time.Advance(TimeSpan.FromMilliseconds(100));

        var order = new List<string>();
        var ok = new DocMutationCounts(1, 1, 0, 0, 0, 0, 0, 0, 0, 0);
        for (var i = 0; i < 3; i++)
        {
            var call = await fake.WaitForCallAsync(i);
            order.Add(string.Join(",", call.Request.Targets.Select(t => t.TargetFqn)));
            call.Release(ok);
        }

        await mutation.WorkIdle.WaitAsync(HangGuard.Bound);
        Assert.Equal(
            [
                "Editor.Active.Passes",
                "Editor.Caller.Calls",
                "Editor.Host.Wrap",
            ],
            order);
    }

    [Fact]
    public async Task HostImplEditDuringInFlightCheck_RejectsStaleBatchResult()
    {
        var hostImpl = Path.Combine(_root, "InFlightHost.impl.cs");
        File.WriteAllText(hostImpl, """
            namespace Editor.Host;
            public static partial class HostFunctions
            {
                private static partial bool Wrap__Impl(long n) => n > 0;
            }
            """);
        var pinnedMtime = File.GetLastWriteTimeUtc(hostImpl);

        const string hostSource = """
            extern module Editor.Host impl "InFlightHost.impl.cs"

            public extern Wrap(n: Integer): Boolean
              because "pure check"
              verify "wrap" {
                (1) == true
              }
            """;
        var hostUri = WriteModule("InFlightHost.trulic", hostSource);

        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(hostUri, hostSource);

        var batchDone = new TaskCompletionSource<LiveMutationRunRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fake = new GatedFakeExecutor(honorCancellation: true);
        using var mutation = new LiveMutationCoordinator(
            fake, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 1,
            onBatchCompleted: r => batchDone.TrySetResult(r));
        mutation.Initialize(workspace);

        workspace.UpdateDocument(hostUri, hostSource.Replace("(1) == true", "(2) == true", StringComparison.Ordinal), version: 2);
        mutation.OnWorkspaceChanged(workspace, hostUri);
        _time.Advance(TimeSpan.FromMilliseconds(100));
        var call = await fake.WaitForCallAsync(0);

        // Modify the bound host impl file while the check is held in flight
        // (preserving mtime to prove content-SHA stamping catches it).
        File.WriteAllText(hostImpl, """
            namespace Editor.Host;
            public static partial class HostFunctions
            {
                private static partial bool Wrap__Impl(long n) => n > 10;
            }
            """);
        File.SetLastWriteTimeUtc(hostImpl, pinnedMtime);

        call.Release(new DocMutationCounts(1, 1, 0, 0, 0, 0, 0, 0, 0, 0));
        var record = await batchDone.Task.WaitAsync(HangGuard.Bound);
        await mutation.WorkIdle.WaitAsync(HangGuard.Bound);

        Assert.False(record.Published);
        Assert.Equal(Policy.LiveEvidenceState.Pending, mutation.GetLiveEvidence(workspace, "Editor.Host", "Wrap").State);

        // Next idle tick must re-run the rejected target so it never strands in Pending.
        _time.Advance(TimeSpan.FromMilliseconds(100));
        var retry = await fake.WaitForCallAsync(1);
        retry.Release(new DocMutationCounts(1, 1, 0, 0, 0, 0, 0, 0, 0, 0));
        await mutation.WorkIdle.WaitAsync(HangGuard.Bound);
        Assert.Equal(Policy.LiveEvidenceState.Current, mutation.GetLiveEvidence(workspace, "Editor.Host", "Wrap").State);
    }

    [Fact]
    public async Task EditArrivingDuringReconcile_IsNotLost_AndReachesCurrent()
    {
        var uri = WriteModule("Interleaved.trulic", SimpleModule("Editor.Interleaved", 10));
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, SimpleModule("Editor.Interleaved", 10));

        using var fake = new GatedFakeExecutor(honorCancellation: true);
        using var coordinator = new LiveMutationCoordinator(fake, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 1);
        coordinator.Initialize(workspace);

        // Edit 1 arms timer gen 1.
        workspace.UpdateDocument(uri, SimpleModule("Editor.Interleaved", 12), version: 2);
        coordinator.OnWorkspaceChanged(workspace, uri);

        // Inject Edit 2 right in the middle of ReconcileIfPending (after snapshot
        // capture, before commit) when timer gen 1 fires.
        var injected = 0;
        coordinator.BeforeReconcileCommitForTest = () =>
        {
            if (Interlocked.Exchange(ref injected, 1) == 0)
            {
                workspace.UpdateDocument(uri, SimpleModule("Editor.Interleaved", 14), version: 3);
                coordinator.OnWorkspaceChanged(workspace, uri);
            }
        };

        // Timer gen 1 fires: reconcile re-loops to pick up Edit 2, and timer gen 1
        // must NOT dispose timer gen 2 armed by Edit 2.
        _time.Advance(TimeSpan.FromMilliseconds(100));

        // Advancing idle once more fires timer gen 2 and dispatches Edit 2.
        _time.Advance(TimeSpan.FromMilliseconds(100));
        var call = await fake.WaitForCallAsync(0);
        call.Release(new DocMutationCounts(1, 1, 0, 0, 0, 0, 0, 0, 0, 0));
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);

        Assert.Equal(1, injected);
        Assert.Equal(Policy.LiveEvidenceState.Current, coordinator.GetLiveEvidence(workspace, "Editor.Interleaved", "Passes").State);
    }

    [Fact]
    public async Task OverlappingDisjointSnapshots_RespectWorkerBudget()
    {
        var uriA = WriteModule("A.trulic", SimpleModule("Editor.A", 10));
        var uriB = WriteModule("B.trulic", SimpleModule("Editor.B", 10));
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uriA, SimpleModule("Editor.A", 10));
        workspace.OpenDocument(uriB, SimpleModule("Editor.B", 10));

        using var fake = new GatedFakeExecutor(honorCancellation: true);
        using var coordinator = new LiveMutationCoordinator(fake, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 2);
        coordinator.Initialize(workspace);

        // Snapshot 1 edits A and enters the worker pool.
        workspace.UpdateDocument(uriA, SimpleModule("Editor.A", 12), version: 2);
        coordinator.OnWorkspaceChanged(workspace, uriA);
        _time.Advance(TimeSpan.FromMilliseconds(100));
        var callA = await fake.WaitForCallAsync(0);

        // Snapshot 2 edits disjoint B while A is still in flight.
        workspace.UpdateDocument(uriB, SimpleModule("Editor.B", 12), version: 2);
        coordinator.OnWorkspaceChanged(workspace, uriB);
        _time.Advance(TimeSpan.FromMilliseconds(100));
        var callB = await fake.WaitForCallAsync(1);

        Assert.True(
            callA.Request.MaxVariantParallelism + callB.Request.MaxVariantParallelism <= 2,
            $"Total requested variant parallelism ({callA.Request.MaxVariantParallelism} + {callB.Request.MaxVariantParallelism}) exceeded maxWorkers (2).");

        var ok = new DocMutationCounts(1, 1, 0, 0, 0, 0, 0, 0, 0, 0);
        callA.Release(ok);
        callB.Release(ok);
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
    }

    [Fact]
    public async Task InstantEditLane_ReturnsPromptly_WhileWarmBaselineRowsAreHeld()
    {
        var uri = WriteModule("BaselineLane.trulic", SimpleModule("Editor.BaselineLane", 10));
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, SimpleModule("Editor.BaselineLane", 10));

        var publisher = new RecordingDecorationPublisher();
        using var liveVerify = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        liveVerify.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        using var executor = new LiveMutationExecutor(liveVerify);
        using var mutation = new LiveMutationCoordinator(executor, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 1);
        mutation.Initialize(workspace);

        workspace.UpdateDocument(uri, SimpleModule("Editor.BaselineLane", 12), version: 2);
        await liveVerify.OnDocumentChangedAsync(uri, workspace.GetDocumentModule(uri)!);
        mutation.OnWorkspaceChanged(workspace, uri);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Trulic.Verification.IncrementalDriver.BeforeWarmBaselineRowsExecuteForTest = modules =>
        {
            if (!modules.Any(m => string.Equals(m.Name, "Editor.BaselineLane", StringComparison.Ordinal)))
                return;
            entered.TrySetResult();
#pragma warning disable VSTHRD002 // Deterministic gate inside baseline row execution hook.
            release.Task.Wait(HangGuard.Bound);
#pragma warning restore VSTHRD002
        };

        try
        {
            _time.Advance(TimeSpan.FromMilliseconds(100));
            await entered.Task.WaitAsync(HangGuard.Bound);

            // While warm baseline rows are actively held mid-flight, instant verification
            // MUST acquire _driverLock and complete without waiting on the baseline rows.
            workspace.UpdateDocument(uri, SimpleModule("Editor.BaselineLane", 14), version: 3);
            var instantTask = liveVerify.OnDocumentChangedAsync(uri, workspace.GetDocumentModule(uri)!);
            var finished = await Task.WhenAny(instantTask, Task.Delay(HangGuard.Bound));
            Assert.True(finished == instantTask,
                "Instant verification lane stalled while warm baseline row execution was held.");
            await instantTask;
        }
        finally
        {
            Trulic.Verification.IncrementalDriver.BeforeWarmBaselineRowsExecuteForTest = null;
            release.TrySetResult();
            await mutation.WorkIdle.WaitAsync(HangGuard.Bound);
        }
    }

    [Fact]
    public async Task LateHostWatcherAfterPublishRetry_StillInvalidatesSiblingAndSupersedesBuild()
    {
        var hostImpl = Path.Combine(_root, "LateWatcherHost.impl.cs");
        File.WriteAllText(hostImpl, """
            namespace Editor.Host;
            public static partial class HostFunctions
            {
                private static partial bool CheckViaHost__Impl(long n) => Editor.Active.ActiveFunctions.Passes(n);
            }
            """);
        const string hostSource = """
            extern module Editor.Host impl "LateWatcherHost.impl.cs"

            public extern CheckViaHost(n: Integer): Boolean
              because "delegates to Passes"
              verify "host boundary" {
                (12) == false
              }
            """;
        var activeUri = WriteModule("Active.trulic", SimpleModule("Editor.Active", 10));
        var hostUri = WriteModule("Host.trulic", hostSource);

        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(activeUri, SimpleModule("Editor.Active", 10));
        workspace.OpenDocument(hostUri, hostSource);

        // Seed a matching build projection for Editor.Host.CheckViaHost.
        var hostHashes = MutationStatus.CurrentHashes(workspace.GetAnalyzedModules(), "Editor.Host.CheckViaHost")!.Value;
        Directory.CreateDirectory(Path.Combine(_root, ".trulic"));
        File.WriteAllText(
            Path.Combine(_root, ".trulic", "mutation-results.json"),
            $$"""
            {
              "SchemaVersion": "3",
              "Catalog": {{MutationRatchet.CatalogVersion}},
              "Toolchain": "{{Trulic.Verification.TrulicVersion.ProofCacheKey}}",
              "Declarations": {
                "Editor.Host.CheckViaHost": {
                  "Logic": "{{hostHashes.Logic}}",
                  "Rows": "{{hostHashes.Rows}}",
                  "Variants": 1,
                  "Killed": 1,
                  "Equivalent": 0,
                  "Verdicts": { "Variants": 1, "ByRow": 1, "ByDefect": 0, "ByAnalysis": 0, "ByProof": 0, "EquivalentZ3": 0, "EquivalentSampled": 0, "Survivors": 0, "NoIndependentOracle": 0, "Unassessed": 0 },
                  "Survivors": []
                }
              }
            }
            """);

        var batchDone = new TaskCompletionSource<LiveMutationRunRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fake = new GatedFakeExecutor(honorCancellation: true);
        using var mutation = new LiveMutationCoordinator(
            fake, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 1,
            onBatchCompleted: r => batchDone.TrySetResult(r));
        mutation.Initialize(workspace);

        // Edit Active.Passes (which binds LateWatcherHost.impl.cs) and hold its batch.
        workspace.UpdateDocument(activeUri, SimpleModule("Editor.Active", 12), version: 2);
        mutation.OnWorkspaceChanged(workspace, activeUri);
        _time.Advance(TimeSpan.FromMilliseconds(100));
        var call = await fake.WaitForCallAsync(0);

        // Edit host impl on disk while batch is held; let publish reject BEFORE watcher fires!
        File.WriteAllText(hostImpl, """
            namespace Editor.Host;
            public static partial class HostFunctions
            {
                private static partial bool CheckViaHost__Impl(long n) => n > 12;
            }
            """);
        call.Release(new DocMutationCounts(1, 1, 0, 0, 0, 0, 0, 0, 0, 0));
        var record = await batchDone.Task.WaitAsync(HangGuard.Bound);
        await mutation.WorkIdle.WaitAsync(HangGuard.Bound);
        Assert.False(record.Published);

        // Now the late watcher notification arrives. Because publish retry did NOT
        // overwrite _lastHostStamps, CheckViaHost MUST still invalidate and supersede
        // its stale build verdict.
        mutation.OnHostFileChanged(workspace, hostImpl);
        Assert.Equal(Policy.LiveEvidenceState.Pending, mutation.GetLiveEvidence(workspace, "Editor.Host", "CheckViaHost").State);
        Assert.True(mutation.IsBuildResultSuperseded(workspace, "Editor.Host", "CheckViaHost"));
    }

    [Fact]
    public async Task ExecutorFault_RetriesOnceThenSettlesCleanly()
    {
        var uri = WriteModule("Faulty.trulic", SimpleModule("Editor.Faulty", 10));
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, SimpleModule("Editor.Faulty", 10));

        // 1. Transient fault on attempt 1 -> automatic bounded retry succeeds on attempt 2.
        using (var transient = new FaultingFakeExecutor(failCount: 1))
        using (var coordinator = new LiveMutationCoordinator(transient, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 1))
        {
            coordinator.Initialize(workspace);
            workspace.UpdateDocument(uri, SimpleModule("Editor.Faulty", 12), version: 2);
            coordinator.OnWorkspaceChanged(workspace, uri);

            _time.Advance(TimeSpan.FromMilliseconds(100));
            await transient.WaitForAttemptAsync(1);
            await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
            Assert.Equal(Policy.LiveEvidenceState.Pending, coordinator.GetLiveEvidence(workspace, "Editor.Faulty", "Passes").State);

            _time.Advance(TimeSpan.FromMilliseconds(100));
            await transient.WaitForAttemptAsync(2);
            await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
            Assert.Equal(2, transient.Attempts);
            Assert.Equal(Policy.LiveEvidenceState.Current, coordinator.GetLiveEvidence(workspace, "Editor.Faulty", "Passes").State);
        }

        // 2. Persistent fault beside a stale build projection -> retries once (2 total attempts),
        // then settles to UnavailableCheckFailed (hover must say "live check failed", never "pending"),
        // and a subsequent edit exits the failed state and reaches Current.
        Directory.CreateDirectory(Path.Combine(_root, ".trulic"));
        File.WriteAllText(
            Path.Combine(_root, ".trulic", "mutation-results.json"),
            $$"""
            {
              "SchemaVersion": "3",
              "Catalog": {{MutationRatchet.CatalogVersion}},
              "Toolchain": "{{Trulic.Verification.TrulicVersion.ProofCacheKey}}",
              "Declarations": {
                "Editor.Faulty.Passes": {
                  "Logic": "stale00000000000",
                  "Rows": "stale00000000000",
                  "Variants": 1,
                  "Killed": 1,
                  "Equivalent": 0,
                  "Verdicts": { "Variants": 1, "ByRow": 1, "ByDefect": 0, "ByAnalysis": 0, "ByProof": 0, "EquivalentZ3": 0, "EquivalentSampled": 0, "Survivors": 0, "NoIndependentOracle": 0, "Unassessed": 0 },
                  "Survivors": []
                }
              }
            }
            """);

        using (var persistent = new FaultingFakeExecutor(failCount: 2))
        using (var coordinator = new LiveMutationCoordinator(persistent, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 1))
        {
            coordinator.Initialize(workspace);
            workspace.UpdateDocument(uri, SimpleModule("Editor.Faulty", 14), version: 3);
            coordinator.OnWorkspaceChanged(workspace, uri);

            _time.Advance(TimeSpan.FromMilliseconds(100));
            await persistent.WaitForAttemptAsync(1);
            await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);

            _time.Advance(TimeSpan.FromMilliseconds(100));
            await persistent.WaitForAttemptAsync(2);
            await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);

            // Advancing further schedules zero extra attempts; hover reports explicit unavailability.
            _time.Advance(TimeSpan.FromSeconds(10));
            await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
            Assert.Equal(2, persistent.Attempts);
            Assert.Equal(Policy.LiveEvidenceState.UnavailableCheckFailed, coordinator.GetLiveEvidence(workspace, "Editor.Faulty", "Passes").State);
            var failedHover = HoverProvider.GetHover(workspace, uri, 3, 6, states: null, coordinator);
            Assert.NotNull(failedHover);
            Assert.Contains("mutation unavailable (live check failed)", failedHover.Markdown, StringComparison.Ordinal);

            // A subsequent edit resets the fault counter and recovers cleanly to Current.
            workspace.UpdateDocument(uri, SimpleModule("Editor.Faulty", 16), version: 4);
            coordinator.OnWorkspaceChanged(workspace, uri);
            _time.Advance(TimeSpan.FromMilliseconds(100));
            await persistent.WaitForAttemptAsync(3);
            await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);
            Assert.Equal(Policy.LiveEvidenceState.Current, coordinator.GetLiveEvidence(workspace, "Editor.Faulty", "Passes").State);
        }
    }

    [Fact]
    public async Task DisposeDuringIdlePlanning_DoesNotThrowOrLaunchUntrackedBatch()
    {
        var uri = WriteModule("DisposeRace.trulic", SimpleModule("Editor.DisposeRace", 10));
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, SimpleModule("Editor.DisposeRace", 10));

        using var fake = new GatedFakeExecutor(honorCancellation: true);
        var coordinator = new LiveMutationCoordinator(fake, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 1);
        coordinator.Initialize(workspace);

        workspace.UpdateDocument(uri, SimpleModule("Editor.DisposeRace", 12), version: 2);
        coordinator.OnWorkspaceChanged(workspace, uri);

        // Dispose right after Plan(...) finishes and before OnIdleTimerFired takes _gate to dispatch.
        coordinator.BeforeIdleDispatchForTest = () => coordinator.Dispose();

        _time.Advance(TimeSpan.FromMilliseconds(100));
        await coordinator.DisposalCompleted.WaitAsync(HangGuard.Bound);

        // No runner may have been launched after Dispose() (asserted directly at the dispatch seam).
        Assert.Equal(0, coordinator.RunnerLaunchesForTest);
        Assert.False(await fake.TryWaitForCallAsync(0, TimeSpan.FromMilliseconds(150)));
    }

    [Fact]
    public async Task SpuriousOperationCanceledException_RetriesOnceThenSettlesToUnavailableCheckFailed()
    {
        var uri = WriteModule("SpuriousCancel.trulic", SimpleModule("Editor.SpuriousCancel", 10));
        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root, configPath: Path.Combine(_root, "trulic.json"));
        workspace.OpenDocument(uri, SimpleModule("Editor.SpuriousCancel", 10));

        using var fake = new FaultingFakeExecutor(failCount: 2, throwOperationCanceled: true);
        using var coordinator = new LiveMutationCoordinator(fake, _time, TimeSpan.FromMilliseconds(100), maxWorkers: 1);
        coordinator.Initialize(workspace);

        workspace.UpdateDocument(uri, SimpleModule("Editor.SpuriousCancel", 12), version: 2);
        coordinator.OnWorkspaceChanged(workspace, uri);

        _time.Advance(TimeSpan.FromMilliseconds(100));
        await fake.WaitForAttemptAsync(1);
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);

        _time.Advance(TimeSpan.FromMilliseconds(100));
        await fake.WaitForAttemptAsync(2);
        await coordinator.WorkIdle.WaitAsync(HangGuard.Bound);

        Assert.Equal(2, fake.Attempts);
        Assert.Equal(
            Policy.LiveEvidenceState.UnavailableCheckFailed,
            coordinator.GetLiveEvidence(workspace, "Editor.SpuriousCancel", "Passes").State);
    }

    private sealed class FaultingFakeExecutor(int failCount, bool throwOperationCanceled = false) : ILiveMutationExecutor
    {
        private int _attempts;
        private readonly ConcurrentDictionary<int, TaskCompletionSource> _waiters = new();

        public int Attempts => Volatile.Read(ref _attempts);

        public Task WaitForAttemptAsync(int attempt) =>
            _waiters.GetOrAdd(attempt, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                .Task.WaitAsync(HangGuard.Bound);

        public Task<LiveMutationBatchOutput> ExecuteAsync(
            LiveMutationBatchRequest request,
            CancellationToken cancellationToken)
        {
            var n = Interlocked.Increment(ref _attempts);
            _waiters.GetOrAdd(n, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                .TrySetResult();
            if (n <= failCount)
            {
                if (throwOperationCanceled)
                    throw new OperationCanceledException("Spurious internal cancellation without batch token cancel.");
                throw new InvalidOperationException("Simulated transient executor fault.");
            }

            return Task.FromResult(SuccessfulBatch(request, new DocMutationCounts(1, 1, 0, 0, 0, 0, 0, 0, 0, 0)));
        }

        public void Dispose() { }
    }

    private sealed class GatedVariantStage : IVariantExecutionStage
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task WaitEnteredAsync(TimeSpan timeout) => _entered.Task.WaitAsync(timeout);

        public void Release() => _release.TrySetResult();

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken)
        {
            _entered.TrySetResult();
#pragma warning disable VSTHRD002 // Intentional synchronous block inside IVariantExecutionStage test seam.
            _release.Task.Wait(cancellationToken);
#pragma warning restore VSTHRD002
            return new ExecutionStage.RunFragment(
                [],
                [],
                new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal),
                Executed: true);
        }
    }

    private sealed class RecordingDecorationPublisher : ILiveDecorationPublisher
    {
        public void Publish(LiveDecorationsParams payload) { }
    }

    private sealed class GatedFakeExecutor(bool honorCancellation) : ILiveMutationExecutor
    {
        private readonly object _lock = new();
        private readonly List<GatedCall> _calls = [];
        private readonly List<(int Index, TaskCompletionSource<GatedCall> Waiter)> _waiters = [];
        private int _currentConcurrency;
        private int _maxConcurrency;

        public int MaxObservedConcurrency => Volatile.Read(ref _maxConcurrency);

        public async Task<LiveMutationBatchOutput> ExecuteAsync(
            LiveMutationBatchRequest request,
            CancellationToken cancellationToken)
        {
            var concurrent = Interlocked.Increment(ref _currentConcurrency);
            UpdateMax(concurrent);

            var call = new GatedCall(request, honorCancellation);
            lock (_lock)
            {
                var idx = _calls.Count;
                _calls.Add(call);
                for (var i = _waiters.Count - 1; i >= 0; i--)
                {
                    if (_waiters[i].Index == idx)
                    {
                        _waiters[i].Waiter.TrySetResult(call);
                        _waiters.RemoveAt(i);
                    }
                }
            }

            try
            {
                return await call.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _currentConcurrency);
            }
        }

        public async Task<GatedCall> WaitForCallAsync(int index)
        {
            Task<GatedCall> waitTask;
            lock (_lock)
            {
                if (index < _calls.Count)
                    return _calls[index];
                var tcs = new TaskCompletionSource<GatedCall>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((index, tcs));
                waitTask = tcs.Task;
            }
            return await waitTask.WaitAsync(HangGuard.Bound).ConfigureAwait(false);
        }

        public async Task<bool> TryWaitForCallAsync(int index, TimeSpan timeout)
        {
            Task<GatedCall> waitTask;
            lock (_lock)
            {
                if (index < _calls.Count)
                    return true;
                var tcs = new TaskCompletionSource<GatedCall>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((index, tcs));
                waitTask = tcs.Task;
            }
            var done = await Task.WhenAny(waitTask, Task.Delay(timeout)).ConfigureAwait(false);
            return done == waitTask;
        }

        private void UpdateMax(int value)
        {
            int prior;
            do
            {
                prior = Volatile.Read(ref _maxConcurrency);
                if (value <= prior) return;
            }
            while (Interlocked.CompareExchange(ref _maxConcurrency, value, prior) != prior);
        }

        public void Dispose() { }
    }

    private sealed class GatedCall(LiveMutationBatchRequest request, bool honorCancellation)
    {
        private readonly TaskCompletionSource<DocMutationCounts> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public LiveMutationBatchRequest Request { get; } = request;

        public void Release(DocMutationCounts counts) => _release.TrySetResult(counts);

        public async Task<bool> WaitCancelledAsync(TimeSpan timeout)
        {
            var done = await Task.WhenAny(_cancelled.Task, Task.Delay(timeout)).ConfigureAwait(false);
            return done == _cancelled.Task;
        }

        public async Task<LiveMutationBatchOutput> WaitAsync(CancellationToken cancellationToken)
        {
            using var reg = cancellationToken.Register(() =>
            {
                _cancelled.TrySetResult();
                if (honorCancellation)
                    _release.TrySetCanceled(cancellationToken);
            });

            var counts = await _release.Task.ConfigureAwait(false);
            return SuccessfulBatch(Request, counts);
        }
    }

    private static LiveMutationBatchOutput SuccessfulBatch(LiveMutationBatchRequest request, DocMutationCounts counts)
    {
        var countsByTarget = request.Targets.ToDictionary(t => t.TargetFqn, _ => counts, StringComparer.Ordinal);
        var allHashes = MutationStatus.CurrentHashes(request.AllModules);
        var measuredHashes = new Dictionary<string, (string Logic, string Rows)>(StringComparer.Ordinal);
        foreach (var target in request.Targets)
        {
            if (allHashes.TryGetValue(target.TargetFqn, out var entry))
                measuredHashes[target.TargetFqn] = (entry.Logic, entry.Rows);
        }
        return new LiveMutationBatchOutput(
            BaselineUnavailable: false,
            CountsByTarget: countsByTarget,
            MeasuredHashes: measuredHashes,
            SkippedDeclarations: new HashSet<string>(StringComparer.Ordinal),
            BaselineHostStamps: request.InitialHostStamps,
            BaselineLoadCount: 1,
            UsedWarmDriver: true,
            CompiledModules: request.RunModuleNames.OrderBy(n => n, StringComparer.Ordinal).ToList(),
            ExecutedRows: [],
            VariantExecutedRowCount: 0,
            Timings: new LiveMutationStageTimings(0, 0, 0, 0, 0, 0, 0, 0));
    }
}
