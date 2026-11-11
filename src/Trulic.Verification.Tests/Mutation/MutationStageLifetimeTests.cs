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

    [ThreadStatic]
    private static ManualResetEventSlim? t_gate;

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

    private static bool IsStageCall(Task task) => task is Task<ExecutionStage.RunFragment>;

    /// <summary>
    /// Runs queued tasks one at a time on pool threads and never inline, so a
    /// task that blocks its slot keeps every other task from starting. It
    /// counts what it was given: stage calls, and the other tasks (variant bodies).
    /// </summary>
    private sealed class OneSlotScheduler : TaskScheduler
    {
        private readonly ConcurrentQueue<Task> _queue = new();
        private int _running;
        private int _stageCalls;
        private int _others;

        public override int MaximumConcurrencyLevel => 1;

        public (int Others, int StageCalls) Admitted => (Volatile.Read(ref _others), Volatile.Read(ref _stageCalls));

        protected override void QueueTask(Task task)
        {
            Interlocked.Increment(ref IsStageCall(task) ? ref _stageCalls : ref _others);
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
    public void WithOneFreeWorker_EveryVariantIsAssessedThroughRealRows_OnAPoolThread_InTheCallersFlow(Route route)
    {
        // Every variant body and every stage call takes the one slot in turn.
        // A body that held its slot until its stage call ended would leave the
        // call no slot, so the clock would expire and the variant be Unassessed.
        var baseline = Baseline(Boundary);
        var options = Options() with { MaxDegreeOfParallelism = 2 };
        var reference = new ObservingStage(route);
        List<string> expected;
        using (var runner = new MutationRunner(reference))
            expected = Render(runner.Run(baseline, options));

        var stage = new ObservingStage(route);
        var scheduler = new OneSlotScheduler();
        Flow.Value = "caller";
        MutationRunReport report;
        using (var runner = new MutationRunner(stage, variantScheduler: scheduler))
            report = runner.Run(baseline, options);

        Assert.DoesNotContain(report.Variants, v => v.Outcome == MutationVariantOutcome.Unassessed);
        Assert.Equal(expected, Render(report));
        var calls = stage.Calls.Count;
        Assert.True(calls >= 3, $"{calls} variants reach execution; two workers then take more than one each");
        Assert.Equal(calls, report.Variants.Count(v => v.ExecutedRowCount > 0));
        Assert.Equal(Enumerable.Repeat<(string?, bool)>(("caller", true), calls), stage.Calls);
        // Each variant's body and its stage call went through the scheduler.
        Assert.Equal((calls, calls), scheduler.Admitted);
        Assert.Equal(
            route == Route.Batch ? (0, calls, 1) : (calls, 0, 0),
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
                    var gate = t_gate ?? _open;
                    if (!gate.IsSet)
                    {
                        _heldSignal.Release();
                        gate.Wait(HangGuard.GateBound);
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

        /// <summary>One call of the production batch on this thread, and what it left behind.
        /// With <paramref name="gate"/>, the call's rows wait at that gate, not the shared one.</summary>
        public (Call Call, ExecutionStage.RunFragment? Fragment) Invoke(
            int id, CancellationToken cancellationToken, ManualResetEventSlim? gate = null)
        {
            t_selectorInRow = null;
            t_gate = gate;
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
            finally
            {
                t_gate = null;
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
    /// waits at the gate, then runs <see cref="Body"/> with its entry ordinal
    /// (1 for the first call to enter).</summary>
    private sealed class FakeStage(Route route) : IVariantExecutionStage, IVariantBatchStage
    {
        private int _entries;
        private int _returned;

        public ManualResetEventSlim Entered { get; } = new(false);

        public ManualResetEventSlim Release { get; } = new(true);

        public SemaphoreSlim Ended { get; } = new(0);

        public Func<int, CancellationToken, ExecutionStage.RunFragment> Body { get; init; } = (_, _) => Agreeing();

        public ConcurrentQueue<CancellationToken> Tokens { get; } = new();

        public ConcurrentQueue<(string? Flow, bool Pool)> Calls { get; } = new();

        public int Entries => Volatile.Read(ref _entries);

        public int Returned => Volatile.Read(ref _returned);

        private ExecutionStage.RunFragment Call(CancellationToken cancellationToken)
        {
            var ordinal = Interlocked.Increment(ref _entries);
            Calls.Enqueue((Flow.Value, Thread.CurrentThread.IsThreadPoolThread));
            Tokens.Enqueue(cancellationToken);
            Entered.Set();
            try
            {
                Release.Wait(HangGuard.GateBound, CancellationToken.None);
                var fragment = Body(ordinal, cancellationToken);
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
        var stage = new FakeStage(route) { Body = (_, _) => throw thrown };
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

    /// <summary>
    /// Runs every queued task on the pool, and counts the stage calls among
    /// them that were queued and that have ended. When it counts a stage call
    /// as ended, the call's task has completed, so a bounded wait that starts
    /// or resolves later sees the call end. A held scheduler starts no stage
    /// call until <see cref="Open"/>; other tasks (variant bodies) start at
    /// once. It does not order the call against the runner's wait.
    /// </summary>
    private sealed class StageCallScheduler(bool held = false) : TaskScheduler
    {
        private readonly object _gate = new();
        private readonly List<Task> _pending = [];
        private bool _open = !held;

        public SemaphoreSlim Queued { get; } = new(0);

        public SemaphoreSlim Ended { get; } = new(0);

        public void Open()
        {
            List<Task> pending;
            lock (_gate)
            {
                _open = true;
                pending = [.. _pending];
                _pending.Clear();
            }
            pending.ForEach(Start);
        }

        protected override void QueueTask(Task task)
        {
            if (!IsStageCall(task))
            {
                ThreadPool.UnsafeQueueUserWorkItem(_ => TryExecuteTask(task), null);
                return;
            }
            bool start;
            lock (_gate)
            {
                start = _open;
                if (!start) _pending.Add(task);
            }
            Queued.Release();
            if (start) Start(task);
        }

        private void Start(Task task) =>
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                TryExecuteTask(task);
                Ended.Release();
            }, null);

        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

        protected override IEnumerable<Task> GetScheduledTasks()
        {
            lock (_gate) return [.. _pending];
        }
    }

    private static MutationRunOptions TwoAtOnce() => Options() with { MaxDegreeOfParallelism = 2 };

    /// <summary>The one exception in <paramref name="inner"/> besides the run's own
    /// cancellation, which carries <paramref name="runToken"/>.</summary>
    private static Exception BesideTheRunsCancellation(
        System.Collections.ObjectModel.ReadOnlyCollection<Exception> inner, CancellationToken runToken)
    {
        Assert.Equal(2, inner.Count);
        var own = Assert.Single(inner, e => e is OperationCanceledException oce && oce.CancellationToken == runToken);
        Assert.Equal(typeof(OperationCanceledException), own.GetType());
        Assert.Null(own.InnerException);
        return Assert.Single(inner, e => !ReferenceEquals(e, own));
    }

    /// <summary>
    /// Two calls at once: the first to enter waits for the second, then throws
    /// <paramref name="first"/>; the second waits at its gate. Once the first
    /// call's task has ended, the run is cancelled, and then the gate opens.
    /// </summary>
    private async Task<(Exception Thrown, CancellationToken RunToken)> FirstThrowsThenTheRunIsCancelled(
        Route route, Exception first)
    {
        using var secondIn = new ManualResetEventSlim(false);
        using var hold = new ManualResetEventSlim(false);
        var stage = new FakeStage(route)
        {
            Body = (ordinal, _) =>
            {
                if (ordinal == 1)
                {
                    secondIn.Wait(HangGuard.GateBound, CancellationToken.None);
                    throw first;
                }
                secondIn.Set();
                hold.Wait(HangGuard.GateBound, CancellationToken.None);
                return Agreeing();
            },
        };
        var scheduler = new StageCallScheduler();
        using var runner = new MutationRunner(stage, variantScheduler: scheduler);
        using var cancellation = new CancellationTokenSource();
        var baseline = Baseline(Boundary);
        var run = Task.Run(() => runner.Run(baseline, TwoAtOnce(), cancellation.Token));
        try
        {
            Assert.True(await scheduler.Ended.WaitAsync(WaitBudget), "the first call never ended");
            cancellation.Cancel();
        }
        finally
        {
            secondIn.Set();
            hold.Set();
        }

        var thrown = await Record.ExceptionAsync(() => run.WaitAsync(WaitBudget));
        Assert.NotNull(thrown);
        var token = Assert.Single(stage.Tokens.Distinct());
        Assert.True(token.IsCancellationRequested);
        Assert.NotEqual(cancellation.Token, token);
        Assert.Equal((2, 1), (stage.Entries, stage.Returned));
        return (thrown, token);
    }

    [Theory]
    [InlineData(Route.Batch)]
    [InlineData(Route.PerVariant)]
    public async Task AFaultAndACancellation_BothReachTheCaller(Route route)
    {
        var fault = new InvalidOperationException("the first call's fault");
        var (thrown, runToken) = await FirstThrowsThenTheRunIsCancelled(route, fault);

        var failure = Assert.IsType<AggregateException>(thrown);
        Assert.Same(fault, BesideTheRunsCancellation(failure.InnerExceptions, runToken));
    }

    [Theory]
    [InlineData(Route.Batch)]
    [InlineData(Route.PerVariant)]
    public async Task AForeignCancellationAndTheRunsOwn_ReachTheCallerAsOneCancellation_ThatHoldsBoth(Route route)
    {
        // The run's own catch turns an aggregate of cancellations into one,
        // and keeps the aggregate as its inner exception.
        var foreign = new OperationCanceledException("another token", new CancellationToken(canceled: true));
        var (thrown, runToken) = await FirstThrowsThenTheRunIsCancelled(route, foreign);

        var cancelled = Assert.IsType<OperationCanceledException>(thrown);
        Assert.Equal(runToken, cancelled.CancellationToken);
        var inner = Assert.IsType<AggregateException>(cancelled.InnerException);
        Assert.Same(foreign, BesideTheRunsCancellation(inner.InnerExceptions, runToken));
    }

    [Theory]
    [InlineData(Route.Batch)]
    [InlineData(Route.PerVariant)]
    public void TwoFaults_BothReachTheCaller_AndNoOtherVariantStarts(Route route)
    {
        var first = new InvalidOperationException("first");
        var second = new FormatException("second");
        using var bothIn = new CountdownEvent(2);
        var stage = new FakeStage(route)
        {
            Body = (ordinal, _) =>
            {
                bothIn.Signal();
                bothIn.Wait(HangGuard.GateBound, CancellationToken.None);
                throw ordinal == 1 ? first : second;
            },
        };
        using var runner = new MutationRunner(stage);

        var failure = Assert.Throws<AggregateException>(() => runner.Run(Baseline(Boundary), TwoAtOnce()));

        Assert.Equal(2, failure.InnerExceptions.Count);
        Assert.Contains(failure.InnerExceptions, e => ReferenceEquals(e, first));
        Assert.Contains(failure.InnerExceptions, e => ReferenceEquals(e, second));
        Assert.Equal((2, 0), (stage.Entries, stage.Returned));
    }

    [Theory]
    [InlineData(Route.Batch)]
    [InlineData(Route.PerVariant)]
    public async Task ACancellationAlone_ReachesTheCallerAsTheRunsCancellation(Route route)
    {
        using var bothIn = new CountdownEvent(2);
        using var hold = new ManualResetEventSlim(false);
        var stage = new FakeStage(route)
        {
            Body = (_, _) =>
            {
                bothIn.Signal();
                hold.Wait(HangGuard.GateBound, CancellationToken.None);
                return Agreeing();
            },
        };
        using var runner = new MutationRunner(stage);
        using var cancellation = new CancellationTokenSource();
        var baseline = Baseline(Boundary);
        var run = Task.Run(() => runner.Run(baseline, TwoAtOnce(), cancellation.Token));
        try
        {
            Assert.True(bothIn.Wait(WaitBudget), "two calls never ran at once");
            cancellation.Cancel();
        }
        finally
        {
            hold.Set();
        }

        var cancelled = await Assert.ThrowsAsync<OperationCanceledException>(() => run.WaitAsync(WaitBudget));
        Assert.Null(cancelled.InnerException);
        Assert.Equal(Assert.Single(stage.Tokens.Distinct()), cancelled.CancellationToken);
        Assert.NotEqual(cancellation.Token, cancelled.CancellationToken);
        Assert.Equal((2, 2), (stage.Entries, stage.Returned));
    }

    public enum CancellationSource
    {
        Foreign,
        TheRun,
    }

    [Theory]
    [InlineData(Route.Batch, CancellationSource.Foreign)]
    [InlineData(Route.Batch, CancellationSource.TheRun)]
    [InlineData(Route.PerVariant, CancellationSource.Foreign)]
    [InlineData(Route.PerVariant, CancellationSource.TheRun)]
    public void ACancellationTheStageThrows_WhileTheRunGoesOn_IsAFault_AndStopsTheRun(
        Route route, CancellationSource source)
    {
        // One at a time: no variant starts after the first one fails.
        var baseline = Baseline(Boundary);
        var counting = new FakeStage(route);
        using (var runner = new MutationRunner(counting))
            runner.Run(baseline, Options() with { MaxDegreeOfParallelism = 1 });
        Assert.True(counting.Entries >= 2, $"{counting.Entries} variants reach execution");

        OperationCanceledException? thrown = null;
        var stage = new FakeStage(route)
        {
            Body = (_, runToken) =>
            {
                thrown = source == CancellationSource.Foreign
                    ? new OperationCanceledException("another token", new CancellationToken(canceled: true))
                    : new OperationCanceledException("the run's token", runToken);
                throw thrown;
            },
        };
        using var failing = new MutationRunner(stage);

        var failure = Assert.Throws<AggregateException>(
            () => failing.Run(baseline, Options() with { MaxDegreeOfParallelism = 1 }));

        Assert.Same(thrown, Assert.Single(failure.InnerExceptions));
        Assert.Equal(source == CancellationSource.TheRun, thrown!.CancellationToken == Assert.Single(stage.Tokens));
        Assert.Equal((1, 0), (stage.Entries, stage.Returned));
    }

    [Theory]
    [InlineData(Route.Batch)]
    [InlineData(Route.PerVariant)]
    public void AFault_StopsTheRun_NoQueuedVariantStarts(Route route)
    {
        var baseline = Baseline(Boundary);
        var counting = new FakeStage(route);
        using (var runner = new MutationRunner(counting))
            runner.Run(baseline, Options() with { MaxDegreeOfParallelism = 1 });
        Assert.True(counting.Entries >= 2, $"{counting.Entries} variants reach execution");

        var fault = new InvalidOperationException("the first call's fault");
        var stage = new FakeStage(route) { Body = (_, _) => throw fault };
        using var failing = new MutationRunner(stage);

        var failure = Assert.Throws<AggregateException>(
            () => failing.Run(baseline, Options() with { MaxDegreeOfParallelism = 1 }));

        Assert.Same(fault, Assert.Single(failure.InnerExceptions));
        Assert.Equal((1, 0), (stage.Entries, stage.Returned));
    }

    [Theory]
    [InlineData(Route.Batch)]
    [InlineData(Route.PerVariant)]
    public async Task AFault_AfterTheCancellationWon_IsDiscarded(Route route)
    {
        // The call may run only once the runner's wait has given it up to the
        // cancellation and the drain is about to start. The hook then holds
        // the runner until the call has thrown, so the fault reaches the drain,
        // which drops it.
        var late = new InvalidOperationException("after the cancellation");
        var stage = new FakeStage(route) { Body = (_, _) => throw late };
        var scheduler = new StageCallScheduler(held: true);
        var drains = 0;
        using var runner = new MutationRunner(stage, variantScheduler: scheduler, drainStarting: () =>
        {
            Interlocked.Increment(ref drains);
            scheduler.Open();
            scheduler.Ended.Wait(WaitBudget);
        });
        using var cancellation = new CancellationTokenSource();
        var baseline = Baseline(Single);
        var run = Task.Run(() => runner.Run(baseline, Options(), cancellation.Token));
        OperationCanceledException cancelled;
        try
        {
            Assert.True(await scheduler.Queued.WaitAsync(WaitBudget), "the stage call was never queued");
            cancellation.Cancel();
            cancelled = await Assert.ThrowsAsync<OperationCanceledException>(() => run.WaitAsync(WaitBudget));
        }
        finally
        {
            scheduler.Open();
        }

        Assert.Equal(1, Volatile.Read(ref drains));
        Assert.Null(cancelled.InnerException);
        Assert.Equal(Assert.Single(stage.Tokens), cancelled.CancellationToken);
        Assert.True(await stage.Ended.WaitAsync(WaitBudget), "the drained call never ended");
        Assert.Equal((1, 0), (stage.Entries, stage.Returned));
    }

    public enum Ending
    {
        Returns,
        Cancelled,
    }

    public static TheoryData<Ending, Ending> Exits()
    {
        var data = new TheoryData<Ending, Ending>();
        foreach (var first in Enum.GetValues<Ending>())
            foreach (var last in Enum.GetValues<Ending>())
                data.Add(first, last);
        return data;
    }

    [Theory]
    [MemberData(nameof(Exits))]
    public async Task ADisposedBatch_KeepsWhatItsLastCallUses_AfterAnEarlierCallEnds(Ending firstExit, Ending lastExit)
    {
        var baseline = Baseline(Boundary);
        using var stage = new HeldBatchStage(forwardDispose: false, shut: false);
        using (var runner = new MutationRunner(stage))
            runner.Run(baseline, Options());
        var batch = stage.Real!;
        var multiRow = stage.BatchIds.Where(id => stage.SelectedCount(id) >= 2).ToList();
        Assert.True(multiRow.Count >= 2, $"{multiRow.Count} variants select two rows or more");
        var (firstId, lastId) = (multiRow[0], multiRow[1]);

        using var firstGate = new ManualResetEventSlim(false);
        using var lastGate = new ManualResetEventSlim(false);
        using var firstCancellation = new CancellationTokenSource();
        using var lastCancellation = new CancellationTokenSource();
        var first = Task.Run(() => stage.Invoke(firstId, firstCancellation.Token, firstGate).Call);
        var last = Task.Run(() => stage.Invoke(lastId, lastCancellation.Token, lastGate).Call);
        Call firstCall, lastCall;
        try
        {
            Assert.Equal(2, stage.CountHeld(2));
            batch.Dispose();
            Assert.Equal(0, stage.Unloads);

            if (firstExit == Ending.Cancelled) firstCancellation.Cancel();
            firstGate.Set();
            firstCall = await first.WaitAsync(WaitBudget);
            Assert.Equal(0, stage.Unloads);

            if (lastExit == Ending.Cancelled) lastCancellation.Cancel();
            lastGate.Set();
            lastCall = await last.WaitAsync(WaitBudget);
        }
        finally
        {
            firstGate.Set();
            lastGate.Set();
            await Task.WhenAll(first, last).WaitAsync(WaitBudget);
        }

        Assert.Equal(Expected(firstId, firstExit, firstCall, firstCancellation.Token), firstCall);
        Assert.Equal(Expected(lastId, lastExit, lastCall, lastCancellation.Token), lastCall);
        Assert.Equal(1, stage.Unloads);
        Assert.Equal(stage.RowsFinished, stage.RowsFinishedAtUnload);

        Call Expected(int id, Ending exit, Call actual, CancellationToken token)
        {
            if (exit == Ending.Returns) return new Call(id, null, stage.SelectedCount(id), id, 0, true);
            var stopped = Assert.IsAssignableFrom<OperationCanceledException>(actual.Failure);
            Assert.Equal(token, stopped.CancellationToken);
            return new Call(id, actual.Failure, -1, id, 0, true);
        }
    }

    /// <summary>The production stage on one route, which holds each successful
    /// fragment at a gate before it hands it back.</summary>
    private sealed class LateSuccessStage(Route route) : IVariantExecutionStage, IVariantBatchStage
    {
        private readonly ExecutionStageAdapter _inner = new();
        private int _succeeded;

        public ManualResetEventSlim Release { get; } = new(true);

        public SemaphoreSlim Ended { get; } = new(0);

        public int Succeeded => Volatile.Read(ref _succeeded);

        private ExecutionStage.RunFragment Late(Func<ExecutionStage.RunFragment> run)
        {
            try
            {
                var fragment = run();
                Interlocked.Increment(ref _succeeded);
                Release.Wait(HangGuard.GateBound);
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
                ? Late(() => _inner.Run(modules, modulePaths, config, references, entryFilter, cancellationToken))
                : throw new InvalidOperationException("Every variant belongs to the batch.");

        public IVariantBatch Prepare(
            MutationScope scope,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            IReadOnlyList<VariantBatchRequest> requests,
            ParallelOptions parallelOptions,
            CancellationToken cancellationToken) =>
            new Batch(this, route == Route.Batch
                ? _inner.Prepare(scope, config, references, requests, parallelOptions, cancellationToken)
                : null);

        private sealed class Batch(LateSuccessStage owner, IVariantBatch? inner) : IVariantBatch
        {
            public bool Contains(int id) => inner?.Contains(id) == true;

            public ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken) =>
                owner.Late(() => inner!.Run(id, cancellationToken));

            public void Dispose() => inner?.Dispose();
        }
    }

    private static int Stored(string cacheRoot)
    {
        var directory = Path.Combine(cacheRoot, ".trulic", "mutation-cache");
        return Directory.Exists(directory) ? Directory.GetFiles(directory, "*.json").Length : 0;
    }

    [Theory]
    [InlineData(Route.Batch)]
    [InlineData(Route.PerVariant)]
    public void ASuccessThatComesAfterTheWallClock_IsNotStored(Route route)
    {
        var baseline = Baseline(Single);
        var onTimeRoot = Path.Combine(_tempDir, "on-time");
        var onTime = new LateSuccessStage(route);
        MutationRunReport onTimeReport;
        using (var runner = new MutationRunner(onTime))
            onTimeReport = runner.Run(baseline, Options() with { CacheRoot = onTimeRoot });
        // The same success inside the clock is stored, so the store is observable.
        Assert.Equal((1, 1), (onTime.Succeeded, Stored(onTimeRoot)));
        Assert.NotEqual(MutationVariantOutcome.Unassessed, Assert.Single(onTimeReport.Variants).Outcome);

        var lateRoot = Path.Combine(_tempDir, "late");
        var late = new LateSuccessStage(route);
        late.Release.Reset();
        MutationRunReport report;
        try
        {
            using var runner = new MutationRunner(late);
            report = runner.Run(baseline, Options() with
            {
                CacheRoot = lateRoot,
                VariantWallClock = TimeSpan.FromMilliseconds(100),
            });
        }
        finally
        {
            late.Release.Set();
        }

        Assert.True(late.Ended.Wait(WaitBudget), "the late call never ended");
        Assert.Equal((1, 0), (late.Succeeded, Stored(lateRoot)));
        var variant = Assert.Single(report.Variants);
        Assert.Equal((MutationVariantOutcome.Unassessed, 0), (variant.Outcome, variant.ExecutedRowCount));
    }
}
