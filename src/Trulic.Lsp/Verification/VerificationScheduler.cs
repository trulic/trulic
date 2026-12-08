using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Mutation;

namespace Trulic.Lsp.Verification;

public sealed class VerificationScheduler : IDisposable
{
    private readonly IIncrementalDriver _driver;
    private readonly SemaphoreSlim _workerPool;
    private readonly bool _ownsWorkerPool;
    private readonly SemaphoreSlim _driverLock = new(1, 1);
    private readonly object _cyclesLock = new();
    private readonly List<InFlightCycle> _cycles = new();
    private readonly HashSet<ResourceUse> _unfinished = [];
    private readonly TaskCompletionSource _disposalCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task DisposalCompleted => _disposalCompleted.Task;
    internal Task WorkIdle
    {
        get { lock (_cyclesLock) return Task.WhenAll(_unfinished.Select(use => use.Completion.Task)); }
    }

    private ResourceUse BeginUse()
    {
        lock (_cyclesLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            var use = new ResourceUse(this);
            _unfinished.Add(use);
            return use;
        }
    }
    private sealed class ResourceUse(VerificationScheduler owner) : IDisposable
    {
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Dispose()
        {
            lock (owner._cyclesLock)
            {
                owner._unfinished.Remove(this);
                Completion.TrySetResult();
            }
        }
    }
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Action<LiveDecoration> _publishDecoration;
    private readonly Action<VerificationResult> _publishResult;
    private readonly Action<string, IReadOnlyList<Diagnostic>> _publishRunDiagnostics;
    private readonly Action<IReadOnlyList<DeadOutcomeReport>> _publishDeadOutcomes;
    private readonly Action<DriverRun> _publishCoverage;
    private IReadOnlyDictionary<string, ulong> _lastTargetHashes;
    private volatile IReadOnlyList<EntryDescriptor> _lastEntries = Array.Empty<EntryDescriptor>();
    private int _disposed;

    public static int DefaultWorkerCount =>
        Math.Min(8, Math.Max(1, Environment.ProcessorCount - 1));

    private VerificationScheduler(
        IIncrementalDriver driver,
        SemaphoreSlim workerPool,
        bool ownsWorkerPool,
        Action<LiveDecoration> publishDecoration,
        Action<VerificationResult> publishResult,
        Action<string, IReadOnlyList<Diagnostic>> publishRunDiagnostics,
        Action<IReadOnlyList<DeadOutcomeReport>> publishDeadOutcomes,
        Action<DriverRun> publishCoverage)
    {
        _driver = driver;
        _publishDeadOutcomes = publishDeadOutcomes;
        _publishCoverage = publishCoverage;
        _workerPool = workerPool;
        _ownsWorkerPool = ownsWorkerPool;
        _publishDecoration = publishDecoration;
        _publishResult = publishResult;
        _publishRunDiagnostics = publishRunDiagnostics;
        _lastTargetHashes = new Dictionary<string, ulong>(StringComparer.Ordinal);
    }

    public static VerificationScheduler Create(
        IIncrementalDriver driver,
        int? maxParallelSmt = null,
        Action<LiveDecoration>? publishDecoration = null,
        Action<VerificationResult>? publishResult = null,
        Action<string, IReadOnlyList<Diagnostic>>? publishRunDiagnostics = null,
        SemaphoreSlim? sharedWorkerPool = null,
        Action<IReadOnlyList<DeadOutcomeReport>>? publishDeadOutcomes = null,
        Action<DriverRun>? publishCoverage = null)
    {
        ArgumentNullException.ThrowIfNull(driver);
        SemaphoreSlim workerPool;
        bool ownsWorkerPool;
        if (sharedWorkerPool is not null)
        {
            workerPool = sharedWorkerPool;
            ownsWorkerPool = false;
        }
        else
        {
            var count = maxParallelSmt ?? DefaultWorkerCount;
            if (count <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxParallelSmt), "must be positive");
            workerPool = new SemaphoreSlim(count, count);
            ownsWorkerPool = true;
        }
        return new VerificationScheduler(
            driver,
            workerPool,
            ownsWorkerPool,
            publishDecoration ?? (static _ => { }),
            publishResult ?? (static _ => { }),
            publishRunDiagnostics ?? (static (_, _) => { }),
            publishDeadOutcomes ?? (static _ => { }),
            publishCoverage ?? (static _ => { }));
    }

    public async Task<IReadOnlyList<VerificationResult>> ApplyEditAsync(
        string filePath, ModuleDecl module, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(module);

        using var use = BeginUse();
        var preempted = CancelCyclesTouchingFile(filePath);

        await _driverLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _driver.ApplyEdit(filePath, module);
            var newHashes = _driver.CurrentTargetHashes();
            var affected = DiffAffectedTargets(_lastTargetHashes, newHashes);
            _lastTargetHashes = new Dictionary<string, ulong>(newHashes);

            var previousEntries = _lastEntries;
            var entries = _driver.ListEntries();
            _lastEntries = entries;

            var previousEntryHashes = new Dictionary<string, ulong>(previousEntries.Count, StringComparer.Ordinal);
            foreach (var previous in previousEntries)
                previousEntryHashes[EntryKeyOf(previous)] = previous.LogicHash;
            var dirty = entries
                .Where(e => affected.Contains(e.TargetFunction)
                    || !previousEntryHashes.TryGetValue(EntryKeyOf(e), out var priorHash)
                    || priorHash != e.LogicHash)
                .ToList();

            var salvaged = CancelIntersectingCycles(affected);

            var dirtyKeys = dirty.Select(EntryKeyOf).ToHashSet(StringComparer.Ordinal);
            var currentByKey = new Dictionary<string, EntryDescriptor>(entries.Count, StringComparer.Ordinal);
            foreach (var entry in entries)
                currentByKey[EntryKeyOf(entry)] = entry;
            var preemptedSalvage = new List<EntryDescriptor>();
            foreach (var descriptor in preempted)
            {
                var key = EntryKeyOf(descriptor);
                if (affected.Contains(descriptor.TargetFunction) || dirtyKeys.Contains(key))
                    continue;
                if (currentByKey.TryGetValue(key, out var current))
                    preemptedSalvage.Add(current);
            }

            var instant = dirty.Where(e => e.Tier == VcTier.Instant).ToList();
            var async = dirty.Where(e => e.Tier != VcTier.Instant)
                .Concat(salvaged)
                .Concat(preemptedSalvage)
                .ToList();

            var instantResults = ExecuteInstantLocked(instant, filePath, cancellationToken);
            DispatchAsyncCycle(async, filePath);
            return instantResults;
        }
        finally
        {
            _driverLock.Release();
        }
    }

    public async Task<IReadOnlyList<VerificationResult>> ExecuteAllAsync(CancellationToken cancellationToken = default)
    {
        using var use = BeginUse();
        CancelAllCycles();
        await _driverLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = _driver.ListEntries();
            _lastEntries = entries;
            _lastTargetHashes = new Dictionary<string, ulong>(_driver.CurrentTargetHashes());

            var instant = entries.Where(e => e.Tier == VcTier.Instant).ToList();
            var async = entries.Where(e => e.Tier != VcTier.Instant).ToList();

            var instantResults = ExecuteInstantLocked(instant, originatingFile: null, cancellationToken);
            DispatchAsyncCycle(async, originatingFile: null);
            return instantResults;
        }
        finally
        {
            _driverLock.Release();
        }
    }

    public IReadOnlyList<EntryDescriptor> CurrentEntries => _lastEntries;

    public async Task RemoveModuleAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        using var use = BeginUse();
        CancelCyclesTouchingFile(filePath);
        await _driverLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _driver.RemoveModule(filePath);
            _lastEntries = _driver.ListEntries();
            _lastTargetHashes = new Dictionary<string, ulong>(_driver.CurrentTargetHashes());
        }
        finally
        {
            _driverLock.Release();
        }
    }

    private IReadOnlyList<VerificationResult> ExecuteInstantLocked(
        List<EntryDescriptor> instant, string? originatingFile, CancellationToken token)
    {
        foreach (var entry in instant)
            _publishDecoration(LiveDecoration.Running(entry));

        if (instant.Count == 0)
            return Array.Empty<VerificationResult>();

        var resolved = new List<VerificationResult>();
        var run = _driver.ExecuteEntries(instant, token);
        foreach (var result in run.Results)
        {
            _publishDecoration(LiveDecoration.FromResult(result));
            _publishResult(result);
            resolved.Add(result);
        }
        ResolveStuckEntries(instant, run);
        _publishCoverage(run);
        if (originatingFile is not null)
            _publishRunDiagnostics(originatingFile, run.Diagnostics);
        return resolved;
    }

    private void PublishDeadOutcomes(IReadOnlyList<EntryDescriptor> batch, DriverRun run)
    {
        var asked = batch.Where(d => d.Kind == EntryKind.DeadOutcomes).ToList();
        if (asked.Count == 0) return;
        var answered = new Dictionary<(string, string), DeadOutcomeReport>();
        foreach (var report in run.DeadOutcomes)
            answered[(report.EntryName, report.TargetFunction)] = report;
        _publishDeadOutcomes([.. asked.Select(d => answered.TryGetValue((d.Name, d.TargetFunction), out var report)
            ? report
            : new DeadOutcomeReport(d.Name, d.TargetFunction, d.SourceFile, d.LogicHash, 0UL, []))]);
    }

    private void ResolveStuckEntries(IReadOnlyList<EntryDescriptor> batch, DriverRun run)
    {
        if (run.StoppedBy is not { } stoppedBy) return;

        var produced = new HashSet<(string, string)>(
            run.Results.Select(r => (r.EntryName, r.TargetFunction)));
        var reason = stoppedBy.Message;

        foreach (var entry in batch)
        {
            if (entry.Kind == EntryKind.DeadOutcomes) continue;
            if (produced.Contains((entry.Name, entry.TargetFunction))) continue;
            var stuck = new VerificationResult(
                EntryName: entry.Name,
                SourceFile: entry.SourceFile,
                Line: entry.Line,
                Column: entry.Column,
                State: VerificationState.Unverified,
                Message: $"verification could not run: {reason}",
                TargetFunction: entry.TargetFunction);
            _publishDecoration(LiveDecoration.FromResult(stuck));
            _publishResult(stuck);
        }
    }

    private void DispatchAsyncCycle(List<EntryDescriptor> async, string? originatingFile)
    {
        if (async.Count == 0) return;

        // A dead-outcome entry is no obligation, so it draws no placeholder.
        foreach (var entry in async)
            if (entry.Kind != EntryKind.DeadOutcomes)
                _publishDecoration(LiveDecoration.Running(entry));

        lock (_cyclesLock)
        {
            if (_disposed != 0) return;
            var use = BeginUse();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            var cycle = new InFlightCycle(
                cts,
                new HashSet<string>(async.Select(d => d.TargetFunction), StringComparer.Ordinal),
                async,
                originatingFile, use);

            _cycles.Add(cycle);

            _ = Task.Run(() => RunAsyncCycleAsync(cycle), CancellationToken.None);
        }
    }

    private async Task RunAsyncCycleAsync(InFlightCycle cycle)
    {
        var token = cycle.Cts.Token;
        try
        {
            await _workerPool.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await _driverLock.WaitAsync(token).ConfigureAwait(false);
                DriverRun run;
                try
                {
                    token.ThrowIfCancellationRequested();
                    run = _driver.ExecuteEntries(cycle.Descriptors, token);
                }
                finally
                {
                    _driverLock.Release();
                }

                if (!token.IsCancellationRequested)
                {
                    foreach (var result in run.Results)
                    {
                        _publishDecoration(LiveDecoration.FromResult(result));
                        _publishResult(result);
                    }
                    ResolveStuckEntries(cycle.Descriptors, run);
                    _publishCoverage(run);
                    if (cycle.OriginatingFile is not null)
                        _publishRunDiagnostics(cycle.OriginatingFile, run.Diagnostics);
                    PublishDeadOutcomes(cycle.Descriptors, run);
                }
            }
            finally
            {
                _workerPool.Release();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            lock (_cyclesLock)
                _cycles.Remove(cycle);
            cycle.Cts.Dispose();
            cycle.Use.Dispose();
        }
    }

    private IReadOnlyList<EntryDescriptor> CancelIntersectingCycles(HashSet<string> affected)
    {
        if (affected.Count == 0)
            return Array.Empty<EntryDescriptor>();

        var salvaged = new List<EntryDescriptor>();
        lock (_cyclesLock)
        {
            foreach (var cycle in _cycles.ToArray())
            {
                if (!cycle.Targets.Overlaps(affected)) continue;
                salvaged.AddRange(cycle.Descriptors.Where(d => !affected.Contains(d.TargetFunction)));
                try { cycle.Cts.Cancel(); } catch (ObjectDisposedException) { }
                _cycles.Remove(cycle);
            }
        }
        return salvaged;
    }

    private List<EntryDescriptor> CancelCyclesTouchingFile(string filePath)
    {
        var preempted = new List<EntryDescriptor>();
        lock (_cyclesLock)
        {
            foreach (var cycle in _cycles.ToArray())
            {
                if (!cycle.Descriptors.Any(d =>
                        string.Equals(d.SourceFile, filePath, StringComparison.Ordinal)))
                    continue;
                preempted.AddRange(cycle.Descriptors);
                try { cycle.Cts.Cancel(); } catch (ObjectDisposedException) { }
                _cycles.Remove(cycle);
            }
        }
        return preempted;
    }

    private void CancelAllCycles()
    {
        lock (_cyclesLock)
        {
            foreach (var cycle in _cycles.ToArray())
            {
                try { cycle.Cts.Cancel(); } catch (ObjectDisposedException) { }
            }
            _cycles.Clear();
        }
    }

    private static HashSet<string> DiffAffectedTargets(
        IReadOnlyDictionary<string, ulong> before,
        IReadOnlyDictionary<string, ulong> after)
    {
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, hash) in after)
        {
            if (!before.TryGetValue(key, out var prev) || prev != hash)
                changed.Add(key);
        }
        foreach (var key in before.Keys)
        {
            if (!after.ContainsKey(key))
                changed.Add(key);
        }
        return changed;
    }

    private static string EntryKeyOf(EntryDescriptor entry) =>
        entry.SourceFile + "|" + entry.Name;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _disposeCts.Cancel(); } catch (ObjectDisposedException) { }

        Task drained;
        lock (_cyclesLock)
        {
            drained = Task.WhenAll(_unfinished.Select(use => use.Completion.Task));
            foreach (var cycle in _cycles)
            {
                try { cycle.Cts.Cancel(); } catch (ObjectDisposedException) { }
            }
            _cycles.Clear();
        }
#pragma warning disable VSTHRD002 // Keep the bounded synchronous shutdown; release resources only after all users finish.
        try { drained.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException) { }
#pragma warning restore VSTHRD002
        if (drained.IsCompleted) ReleaseResources();
        else _ = drained.ContinueWith(_ => ReleaseResources(), CancellationToken.None,
            TaskContinuationOptions.None, TaskScheduler.Default);
    }

    internal async Task<WarmMutationBaseline?> CaptureMutationBaselineAsync(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken = default)
    {
        if (_driver is not IMutationBaselineSource source) return null;
        using var use = BeginUse();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
        IMutationBaselineLease? lease;
        await _driverLock.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            lease = source.TryAcquireWarmMutationBaselineLease(runModuleNames, configDirectory, linked.Token);
        }
        finally
        {
            _driverLock.Release();
        }
        if (lease is null) return null;
        using (lease)
        {
            linked.Token.ThrowIfCancellationRequested();
            return lease.Execute(linked.Token);
        }
    }

    private void ReleaseResources()
    {
        try
        {
            _disposeCts.Dispose();
            _driverLock.Dispose();
            if (_ownsWorkerPool) _workerPool.Dispose();
            _driver.Dispose();
            _disposalCompleted.TrySetResult();
        }
        catch (Exception ex) { _disposalCompleted.TrySetException(ex); throw; }
    }

    private sealed class InFlightCycle
    {
        public InFlightCycle(
            CancellationTokenSource cts,
            HashSet<string> targets,
            IReadOnlyList<EntryDescriptor> descriptors,
            string? originatingFile, ResourceUse use)
        {
            Cts = cts;
            Targets = targets;
            Descriptors = descriptors;
            OriginatingFile = originatingFile;
            Use = use;
        }

        public CancellationTokenSource Cts { get; }
        public HashSet<string> Targets { get; }
        public IReadOnlyList<EntryDescriptor> Descriptors { get; }
        public string? OriginatingFile { get; }
        public ResourceUse Use { get; }
    }
}
