using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Ast;
using Trulic.Runtime.Verification;
using Trulic.Testing;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// How a variant's stage call is scheduled and how long the batch it runs in
/// lives. A one-slot scheduler over the pool stands for a pool with one free
/// worker; a hook on the production batch's entries holds a call inside its
/// rows. Every held call is released and its end observed before a test ends.
/// </summary>
public sealed class MutationStageLifetimeTests : IDisposable
{
    private static readonly TimeSpan WaitBudget = HangGuard.Bound;

    private static readonly AsyncLocal<string?> Flow = new();

    [ThreadStatic]
    private static int? t_selectorInRow;

    private readonly string _tempDir;

    public MutationStageLifetimeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-mutstage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>One variant reaches execution.</summary>
    private const string Single = """
        module Probe.StageSingle

        pure Grade(n: Integer): Integer
          verify "graded" {
            (5) == 0
            (20) == 1
          }
        {
          return if (n < 10) { 0 } else { 1 };
        }
        """;

    /// <summary>Several variants reach execution, some selecting several rows.</summary>
    private const string Boundary = """
        module Probe.StageBoundary

        pure Grade(n: Integer): Integer
          verify "boundary" {
            (9) == 0
            (10) == 1
            (19) == 1
            (20) == 2
          }
        {
          if (n < 10) { return 0; }
          if (n < 20) { return 1; }
          return 2;
        }
        """;

    private MutationBaseline Baseline(string source)
    {
        var path = Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".trulic");
        File.WriteAllText(path, source);
        var result = MutationBaseline.Run(new[] { path });
        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");
        return result.Value;
    }

    private static MutationRunOptions Options() => new() { CheckEquivalence = false };

    private static List<string> Render(MutationRunReport report) => report.Variants
        .Select(v => string.Join("|",
            v.Variant.TargetFqn, v.Variant.Location.Line, v.Variant.Location.Column,
            v.Variant.Op, v.Variant.Original, v.Variant.Replacement,
            v.Outcome, v.OracleRowCount, v.DisqualifiedRowCount, v.ExecutedRowCount, v.SiteReached))
        .ToList();

    public enum Route
    {
        Batch,
        PerVariant,
    }

    /// <summary>
    /// Runs queued tasks one at a time on pool threads and never inline, so a
    /// task that blocks its slot keeps every other task from starting.
    /// </summary>
    private sealed class OneSlotScheduler : TaskScheduler
    {
        private readonly ConcurrentQueue<Task> _queue = new();
        private int _running;

        public override int MaximumConcurrencyLevel => 1;

        protected override void QueueTask(Task task)
        {
            _queue.Enqueue(task);
            TryStart();
        }

        private void TryStart()
        {
            if (_queue.IsEmpty || Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                while (_queue.TryDequeue(out var task)) TryExecuteTask(task);
                Volatile.Write(ref _running, 0);
                TryStart();
            }, null);
        }

        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

        protected override IEnumerable<Task> GetScheduledTasks() => _queue.ToArray();
    }

    /// <summary>The production stage on one route, recording where each stage call ran.</summary>
    private sealed class ObservingStage(Route route) : IVariantExecutionStage, IVariantBatchStage
    {
        private readonly ExecutionStageAdapter _inner = new();
        private int _perVariant;
        private int _batched;
        private int _unloads;

        public ConcurrentQueue<(string? Flow, bool Pool)> Calls { get; } = new();

        public Route Route => route;

        public int PerVariantRuns => Volatile.Read(ref _perVariant);

        public int BatchRuns => Volatile.Read(ref _batched);

        public int Unloads => Volatile.Read(ref _unloads);

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _perVariant);
            Calls.Enqueue((Flow.Value, Thread.CurrentThread.IsThreadPoolThread));
            return _inner.Run(modules, modulePaths, config, references, entryFilter, cancellationToken);
        }

        public IVariantBatch Prepare(
            MutationScope scope,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            IReadOnlyList<VariantBatchRequest> requests,
            ParallelOptions parallelOptions,
            CancellationToken cancellationToken)
        {
            if (route == Route.PerVariant) return new NoBatch();
            var subscribed = 0;
            return new Observed(this, MutationSchemaStage.Prepare(
                scope, config, references, requests, parallelOptions, cancellationToken,
                wrapEntry: entry =>
                {
                    if (Interlocked.Exchange(ref subscribed, 1) == 0)
                        AssemblyLoadContext.GetLoadContext(entry.Run.Method.Module.Assembly)!.Unloading +=
                            _ => Interlocked.Increment(ref _unloads);
                    return entry;
                }));
        }

        private sealed class NoBatch : IVariantBatch
        {
            public bool Contains(int id) => false;

            public ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken) =>
                throw new InvalidOperationException("The per-variant route has no batch.");

            public void Dispose() { }
        }

        private sealed class Observed(ObservingStage owner, IVariantBatch inner) : IVariantBatch
        {
            public bool Contains(int id) => inner.Contains(id);

            public ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref owner._batched);
                owner.Calls.Enqueue((Flow.Value, Thread.CurrentThread.IsThreadPoolThread));
                return inner.Run(id, cancellationToken);
            }

            public void Dispose() => inner.Dispose();
        }
    }

    [Theory]
    [InlineData(Route.Batch)]
    [InlineData(Route.PerVariant)]
    public void WithOneFreeWorker_TheVariantIsAssessedThroughRealRows_OnAPoolThread_InTheCallersFlow(Route route)
    {
        // A waiter that blocks its worker until the stage call ends needs a
        // second worker to run that call. With one, the clock expires first.
        var baseline = Baseline(Single);
        var reference = new ObservingStage(route);
        List<string> expected;
        using (var runner = new MutationRunner(reference))
            expected = Render(runner.Run(baseline, Options()));

        var stage = new ObservingStage(route);
        Flow.Value = "caller";
        MutationRunReport report;
        using (var runner = new MutationRunner(stage, stageScheduler: new OneSlotScheduler()))
            report = runner.Run(baseline, Options());

        var variant = Assert.Single(report.Variants);
        Assert.NotEqual(MutationVariantOutcome.Unassessed, variant.Outcome);
        Assert.True(variant.ExecutedRowCount > 0, "the variant's rows did not run");
        Assert.Equal(expected, Render(report));
        Assert.Equal([("caller", true)], stage.Calls);
        Assert.Equal(
            route == Route.Batch ? (0, 1, 1) : (1, 0, 0),
            (stage.PerVariantRuns, stage.BatchRuns, stage.Unloads));
    }

    internal sealed record Call(int Id, Exception? Failure, int Rows, int? SelectorInRow, int SelectorAfter, bool PoolThread);

    /// <summary>
    /// The production batch, with a gate in front of each of its rows. While
    /// the gate is shut, every call that reaches a row waits there, inside the
    /// batch's <c>Execute</c>.
    /// </summary>
    private sealed class HeldBatchStage(bool forwardDispose, bool shut) : IVariantExecutionStage, IVariantBatchStage, IDisposable
    {
        private readonly bool _forwardDispose = forwardDispose;
        private readonly ExecutionStageAdapter _inner = new();
        private readonly ManualResetEventSlim _open = new(!shut);
        private readonly SemaphoreSlim _heldSignal = new(0);
        private readonly object _subscribe = new();
        private FieldInfo? _selector;
        private int _rowsFinished;
        private int _unloads;
        private volatile bool _released = !shut;

        public SemaphoreSlim CompletedSignal { get; } = new(0);

        public ConcurrentQueue<Call> Completed { get; } = new();

        public IVariantBatch? Real { get; private set; }

        public IReadOnlyList<VariantBatchRequest> Requests { get; private set; } = [];

        /// <summary>The requests the production batch serves: one stage call each.</summary>
        public List<int> BatchIds { get; private set; } = [];

        public int RowsFinished => Volatile.Read(ref _rowsFinished);

        public int Unloads => Volatile.Read(ref _unloads);

        public int RowsFinishedAtUnload { get; private set; } = -1;

        public bool ReleasedAtUnload { get; private set; }

        public int HeldAtDispose { get; private set; } = -1;

        public bool DisposeRequested { get; private set; }

        public void Dispose()
        {
            _open.Dispose();
            _heldSignal.Dispose();
            CompletedSignal.Dispose();
        }

        public void Shut()
        {
            _released = false;
            _open.Reset();
        }

        public void Open()
        {
            _released = true;
            _open.Set();
        }

        /// <summary>Waits until <paramref name="count"/> more calls wait at the gate, and
        /// returns how many did within the budget.</summary>
        public int CountHeld(int count)
        {
            var held = 0;
            while (held < count && _heldSignal.Wait(WaitBudget)) held++;
            return held;
        }

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken) =>
            _inner.Run(modules, modulePaths, config, references, entryFilter, cancellationToken);

        public IVariantBatch Prepare(
            MutationScope scope,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            IReadOnlyList<VariantBatchRequest> requests,
            ParallelOptions parallelOptions,
            CancellationToken cancellationToken)
        {
            var real = MutationSchemaStage.Prepare(
                scope, config, references, requests, parallelOptions, cancellationToken, wrapEntry: Wrap);
            Real = real;
            Requests = requests;
            BatchIds = requests.Where(r => real.Contains(r.Id)).Select(r => r.Id).ToList();
            return new Held(this);
        }

        private VerifyEntry Wrap(VerifyEntry entry)
        {
            lock (_subscribe)
            {
                if (_selector is null)
                {
                    var context = AssemblyLoadContext.GetLoadContext(entry.Run.Method.Module.Assembly)!;
                    _selector = context.Assemblies
                        .Select(a => a.GetType(MutationSchema.SwitchTypeName))
                        .OfType<Type>()
                        .Single()
                        .GetField("Active", BindingFlags.Public | BindingFlags.Static)!;
                    context.Unloading += _ => OnUnloading();
                }
            }
            return entry with
            {
                Run = runContext =>
                {
                    t_selectorInRow = Selector();
                    if (!_open.IsSet)
                    {
                        _heldSignal.Release();
                        _open.Wait(HangGuard.GateBound);
                    }
                    entry.Run(runContext);
                    Interlocked.Increment(ref _rowsFinished);
                },
            };
        }

        private void OnUnloading()
        {
            if (Interlocked.Increment(ref _unloads) != 1) return;
            RowsFinishedAtUnload = RowsFinished;
            ReleasedAtUnload = _released;
        }

        private int Selector() => (int)_selector!.GetValue(null)!;

        public int SelectedCount(int id) => Requests.Single(r => r.Id == id).Selected.Count;

        /// <summary>One call of the production batch on this thread, and what it left behind.</summary>
        public (Call Call, ExecutionStage.RunFragment? Fragment) Invoke(int id, CancellationToken cancellationToken)
        {
            t_selectorInRow = null;
            ExecutionStage.RunFragment? fragment = null;
            Exception? failure = null;
            try
            {
                fragment = Real!.Run(id, cancellationToken);
            }
            catch (Exception e)
            {
                failure = e;
            }
            return (new Call(id, failure, fragment?.Results.Count ?? -1, t_selectorInRow, Selector(),
                Thread.CurrentThread.IsThreadPoolThread), fragment);
        }

        private sealed class Held(HeldBatchStage owner) : IVariantBatch
        {
            public bool Contains(int id) => owner.Real!.Contains(id);

            public ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken)
            {
                var (call, fragment) = owner.Invoke(id, cancellationToken);
                owner.Completed.Enqueue(call);
                owner.CompletedSignal.Release();
                if (call.Failure is { } failure) ExceptionDispatchInfo.Throw(failure);
                return fragment!;
            }

            public void Dispose()
            {
                // With the gate shut, every call the runner abandoned is
                // inside a row before the batch goes.
                owner.HeldAtDispose = owner._released ? 0 : owner.CountHeld(owner.BatchIds.Count);
                owner.DisposeRequested = true;
                if (owner._forwardDispose) owner.Real!.Dispose();
            }
        }
    }

    [Fact]
    public void AnAbandonedBatchCall_KeepsItsBatchUntilItEnds_AndTheLastCallReleasesIt()
    {
        var baseline = Baseline(Boundary);
        using var stage = new HeldBatchStage(forwardDispose: true, shut: true);
        using var runner = new MutationRunner(stage);

        MutationRunReport report;
        try
        {
            report = runner.Run(baseline, Options() with { VariantWallClock = TimeSpan.FromMilliseconds(100) });
        }
        finally
        {
            stage.Open();
        }
        var ids = stage.BatchIds;
        for (var i = 0; i < ids.Count; i++)
            Assert.True(stage.CompletedSignal.Wait(WaitBudget), "an abandoned batch call never ended");

        Assert.True(ids.Count >= 2, $"the batch serves {ids.Count} variants");
        Assert.True(stage.DisposeRequested, "the runner never disposed the batch");
        Assert.Equal(ids.Count, stage.HeldAtDispose);
        for (var i = 0; i < report.Variants.Count; i++)
        {
            var v = report.Variants[i];
            if (ids.Contains(i + 1))
                Assert.Equal((MutationVariantOutcome.Unassessed, 0), (v.Outcome, v.ExecutedRowCount));
            else
                Assert.NotEqual(MutationVariantOutcome.Unassessed, v.Outcome);
        }

        var calls = stage.Completed.OrderBy(c => c.Id).ToList();
        Assert.Equal(ids.Order(), calls.Select(c => c.Id));
        Assert.Equal(
            calls.Select(c => new Call(c.Id, null, stage.SelectedCount(c.Id), c.Id, 0, true)),
            calls);
        Assert.Equal(1, stage.Unloads);
        Assert.True(stage.ReleasedAtUnload, "the batch unloaded while its calls were held");
        Assert.Equal(stage.RowsFinished, stage.RowsFinishedAtUnload);
    }

    [Fact]
    public async Task ADisposedBatch_RefusesNewCalls_AndKeepsWhatItsAdmittedCallsUse_UntilTheLastEnds()
    {
        var baseline = Baseline(Boundary);
        using var stage = new HeldBatchStage(forwardDispose: false, shut: false);
        using (var runner = new MutationRunner(stage))
            runner.Run(baseline, Options());
        Assert.True(stage.DisposeRequested, "the runner never let the batch go");
        var batch = stage.Real!;
        var cancelledId = stage.BatchIds.First(id => stage.SelectedCount(id) >= 2);
        var plainId = stage.BatchIds.First(id => id != cancelledId);

        stage.Shut();
        using var cancellation = new CancellationTokenSource();
        var cancelled = Task.Run(() => stage.Invoke(cancelledId, cancellation.Token).Call);
        var plain = Task.Run(() => stage.Invoke(plainId, CancellationToken.None).Call);
        Call[] calls;
        try
        {
            Assert.Equal(2, stage.CountHeld(2));
            // Neither Dispose waits for the held calls.
            await Task.Run(() =>
            {
                batch.Dispose();
                batch.Dispose();
            }).WaitAsync(WaitBudget);
            Assert.Equal(0, stage.Unloads);
            // A cancelled token makes a call the batch wrongly admits fail at once, not wait at the gate.
            Assert.Throws<ObjectDisposedException>(() => batch.Run(plainId, new CancellationToken(canceled: true)));
            cancellation.Cancel();
        }
        finally
        {
            stage.Open();
            calls = await Task.WhenAll(cancelled, plain).WaitAsync(WaitBudget);
        }

        var stopped = Assert.IsAssignableFrom<OperationCanceledException>(calls[0].Failure);
        Assert.Equal(cancellation.Token, stopped.CancellationToken);
        Assert.Equal(
            [
                new Call(cancelledId, calls[0].Failure, -1, cancelledId, 0, true),
                new Call(plainId, null, stage.SelectedCount(plainId), plainId, 0, true),
            ],
            calls);
        Assert.Equal(1, stage.Unloads);
        Assert.True(stage.ReleasedAtUnload, "the batch unloaded while its calls were held");
        Assert.Equal(stage.RowsFinished, stage.RowsFinishedAtUnload);
    }

    private static ExecutionStage.RunFragment Agreeing() => new(
        [],
        [
            new VerificationResult("Grade_graded_Case1", "single.trulic", 5, 5,
                VerificationState.Verified, TargetFunction: "Probe.StageSingle.Grade"),
        ],
        new Dictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>>(),
        Executed: true);

    /// <summary>A fake stage on one route. Each call counts itself, signals,
    /// waits at the gate, then runs <see cref="Body"/>.</summary>
    private sealed class FakeStage(Route route) : IVariantExecutionStage, IVariantBatchStage
    {
        private int _entries;
        private int _returned;

        public ManualResetEventSlim Entered { get; } = new(false);

        public ManualResetEventSlim Release { get; } = new(true);

        public SemaphoreSlim Ended { get; } = new(0);

        public Func<CancellationToken, ExecutionStage.RunFragment> Body { get; init; } = _ => Agreeing();

        public ConcurrentQueue<(string? Flow, bool Pool)> Calls { get; } = new();

        public int Entries => Volatile.Read(ref _entries);

        public int Returned => Volatile.Read(ref _returned);

        private ExecutionStage.RunFragment Call(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _entries);
            Calls.Enqueue((Flow.Value, Thread.CurrentThread.IsThreadPoolThread));
            Entered.Set();
            try
            {
                Release.Wait(HangGuard.GateBound, CancellationToken.None);
                var fragment = Body(cancellationToken);
                Interlocked.Increment(ref _returned);
                return fragment;
            }
            finally
            {
                Ended.Release();
            }
        }

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken) =>
            route == Route.PerVariant
                ? Call(cancellationToken)
                : throw new InvalidOperationException("Every variant belongs to the batch.");

        public IVariantBatch Prepare(
            MutationScope scope,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            IReadOnlyList<VariantBatchRequest> requests,
            ParallelOptions parallelOptions,
            CancellationToken cancellationToken) => new Batch(this, route == Route.Batch);

        private sealed class Batch(FakeStage owner, bool serves) : IVariantBatch
        {
            public bool Contains(int id) => serves;

            public ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken) =>
                owner.Call(cancellationToken);

            public void Dispose() { }
        }
    }

    [Theory]
    [InlineData(Route.Batch)]
    [InlineData(Route.PerVariant)]
    public void AStagesOwnTimeout_IsItsFailure_NotTheWallClock(Route route)
    {
        var thrown = new TimeoutException("the stage's own");
        var stage = new FakeStage(route) { Body = _ => throw thrown };
        using var runner = new MutationRunner(stage);

        var failure = Assert.Throws<AggregateException>(() => runner.Run(Baseline(Single), Options()));

        Assert.Same(thrown, Assert.Single(failure.InnerExceptions));
        Assert.Equal((1, 0), (stage.Entries, stage.Returned));
    }

    [Fact]
    public async Task ACancelledRun_StartsNoQueuedVariant()
    {
        var baseline = Baseline(Boundary);
        var counting = new FakeStage(Route.PerVariant);
        Flow.Value = "caller";
        using (var runner = new MutationRunner(counting))
            runner.Run(baseline, Options() with { MaxDegreeOfParallelism = 1 });
        Assert.True(counting.Entries >= 2, $"{counting.Entries} variants reach execution");
        // One at a time, every call after the first starts once the one before ends.
        Assert.Equal(Enumerable.Repeat<(string?, bool)>(("caller", true), counting.Entries), counting.Calls);

        var stage = new FakeStage(Route.PerVariant);
        stage.Release.Reset();
        using var held = new MutationRunner(stage);
        using var cancellation = new CancellationTokenSource();
        var run = Task.Run(() => held.Run(
            baseline, Options() with { MaxDegreeOfParallelism = 1 }, cancellation.Token));
        try
        {
            Assert.True(stage.Entered.Wait(WaitBudget), "the stage was never entered");
            cancellation.Cancel();
        }
        finally
        {
            stage.Release.Set();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(WaitBudget));
        Assert.Equal((1, 1), (stage.Entries, stage.Returned));
    }

    [Theory]
    [InlineData(Route.Batch)]
    [InlineData(Route.PerVariant)]
    public async Task ACancelledRun_DrainsAStuckCall_OnlyForTheWallClock(Route route)
    {
        var stage = new FakeStage(route);
        stage.Release.Reset();
        using var runner = new MutationRunner(stage);
        using var cancellation = new CancellationTokenSource();
        var run = Task.Run(() => runner.Run(
            Baseline(Single), Options() with { VariantWallClock = TimeSpan.FromMilliseconds(200) },
            cancellation.Token));
        try
        {
            Assert.True(stage.Entered.Wait(WaitBudget), "the stage was never entered");
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(WaitBudget));
            Assert.Equal(0, stage.Returned);
        }
        finally
        {
            stage.Release.Set();
        }

        Assert.True(await stage.Ended.WaitAsync(WaitBudget), "the drained call never ended");
        Assert.Equal((1, 1), (stage.Entries, stage.Returned));
    }
}
