using Trulic.Lsp.SchedulerPolicy;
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
    internal TimeSpan DisposeDrainTimeout { get; set; } = TimeSpan.FromSeconds(5);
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
    private readonly Action<IReadOnlyList<LiveDecoration>> _publishDecorations;
    private readonly Action<IReadOnlyList<VerificationResult>> _publishResults;
    private readonly Action<VerificationResult> _withdrawStoppedProof;
    private readonly Action<IReadOnlyCollection<string>, IReadOnlyList<Diagnostic>> _publishRunDiagnostics;
    private readonly Action<IReadOnlyList<DeadOutcomeReport>> _publishDeadOutcomes;
    private readonly Action<DriverRun> _publishCoverage;
    private readonly HashSet<string> _shardFiles;
    private readonly Dictionary<string, IReadOnlyList<string>> _implPathsByFile = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, ulong> _lastTargetHashes;
    private volatile IReadOnlyList<EntryDescriptor> _lastEntries = Array.Empty<EntryDescriptor>();
    private readonly Dictionary<string, VerificationResult> _stoppedProofs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failedTargets = new(StringComparer.Ordinal);
    private readonly HashSet<string> _stoppedDeadOutcomes = new(StringComparer.Ordinal);
    /// <summary>The rows a stopped run could not run. An edit elsewhere can remove the error that stopped it without a
    /// change to their hashes, so each edit runs them again until a run reaches them.</summary>
    private readonly HashSet<string> _stoppedRows = new(StringComparer.Ordinal);
    private int _disposed;

    public static int DefaultWorkerCount =>
        Math.Min(8, Math.Max(1, Environment.ProcessorCount - 1));

    private VerificationScheduler(
        IIncrementalDriver driver,
        SemaphoreSlim workerPool,
        bool ownsWorkerPool,
        Action<IReadOnlyList<LiveDecoration>> publishDecorations,
        Action<IReadOnlyList<VerificationResult>> publishResults,
        Action<VerificationResult> withdrawStoppedProof,
        Action<IReadOnlyCollection<string>, IReadOnlyList<Diagnostic>> publishRunDiagnostics,
        Action<IReadOnlyList<DeadOutcomeReport>> publishDeadOutcomes,
        Action<DriverRun> publishCoverage,
        IReadOnlyCollection<string>? shardFiles,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? initialImplPaths)
    {
        _driver = driver;
        _publishDeadOutcomes = publishDeadOutcomes;
        _publishCoverage = publishCoverage;
        _workerPool = workerPool;
        _ownsWorkerPool = ownsWorkerPool;
        _publishDecorations = publishDecorations;
        _publishResults = publishResults;
        _withdrawStoppedProof = withdrawStoppedProof;
        _publishRunDiagnostics = publishRunDiagnostics;
        _shardFiles = shardFiles is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(shardFiles, StringComparer.Ordinal);
        if (initialImplPaths is not null)
            foreach (var (file, paths) in initialImplPaths)
                _implPathsByFile[file] = paths;
        _lastTargetHashes = new Dictionary<string, ulong>(StringComparer.Ordinal);
    }

    public static VerificationScheduler Create(
        IIncrementalDriver driver,
        int? maxParallelSmt = null,
        Action<LiveDecoration>? publishDecoration = null,
        Action<VerificationResult>? publishResult = null,
        Action<IReadOnlyCollection<string>, IReadOnlyList<Diagnostic>>? publishRunDiagnostics = null,
        SemaphoreSlim? sharedWorkerPool = null,
        Action<IReadOnlyList<DeadOutcomeReport>>? publishDeadOutcomes = null,
        Action<DriverRun>? publishCoverage = null,
        Action<VerificationResult>? withdrawStoppedProof = null,
        IReadOnlyCollection<string>? shardFiles = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? initialImplPaths = null,
        Action<IReadOnlyList<LiveDecoration>>? publishDecorations = null,
        Action<IReadOnlyList<VerificationResult>>? publishResults = null)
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

        var decorationsSink = publishDecorations
            ?? (publishDecoration is not null
                ? decorations => { foreach (var d in decorations) publishDecoration(d); }
                : static _ => { });
        var resultsSink = publishResults
            ?? (publishResult is not null
                ? results => { foreach (var r in results) publishResult(r); }
                : static _ => { });

        return new VerificationScheduler(
            driver,
            workerPool,
            ownsWorkerPool,
            decorationsSink,
            resultsSink,
            withdrawStoppedProof ?? (static _ => { }),
            publishRunDiagnostics ?? (static (_, _) => { }),
            publishDeadOutcomes ?? (static _ => { }),
            publishCoverage ?? (static _ => { }),
            shardFiles,
            initialImplPaths);
    }

    public async Task<IReadOnlyList<VerificationResult>> ApplyEditAsync(
        string filePath, SourceModule module, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(module);

        using var use = BeginUse();
        var preempted = CancelCyclesTouchingFile(filePath);

        PublishBatch batch;
        InFlightCycle? asyncCycle;
        IReadOnlyList<VerificationResult> instantResults;

        await _driverLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _shardFiles.Add(filePath);
            var implPathsChanged = _implPathsByFile.TryGetValue(filePath, out var previousImplPaths)
                && !previousImplPaths.SequenceEqual(module.ImplPaths, StringComparer.Ordinal);
            _implPathsByFile[filePath] = module.ImplPaths;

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
            // The dead-outcome entries include decision locations. A helper can move without a change to its Logic Hash.
            var refreshFailures = _failedTargets.Count != 0 && (affected.Count != 0 || !previousEntries.SequenceEqual(entries));
            var dirty = new List<EntryDescriptor>();
            List<EntryDescriptor>? refresh = null;
            var currentByKey = new Dictionary<string, EntryDescriptor>(entries.Count, StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                var key = EntryKeyOf(entry);
                currentByKey[key] = entry;
                if (SchedulerPolicyFunctions.NeedsCheck(
                    affected.Contains(entry.TargetFunction),
                    previousEntryHashes.TryGetValue(key, out var hash) && hash == entry.LogicHash,
                    refreshFailures, entry.Kind == EntryKind.Verify, _failedTargets.Contains(entry.TargetFunction),
                    _stoppedRows.Contains(key)))
                    dirty.Add(entry);
                else if (SchedulerPolicyFunctions.RefreshRow(
                    implPathsChanged, entry.Kind == EntryKind.Verify, entry.Tier == VcTier.Instant))
                    (refresh ??= []).Add(entry);
            }

            var cancelled = CancelIntersectingCycles(affected);
            var dirtyKeys = dirty.Select(EntryKeyOf).ToHashSet(StringComparer.Ordinal);
            foreach (var key in _stoppedProofs.Keys.Where(key => !currentByKey.ContainsKey(key)).ToList())
                _stoppedProofs.Remove(key);
            _stoppedDeadOutcomes.RemoveWhere(key => !currentByKey.ContainsKey(key));
            _stoppedRows.RemoveWhere(key => !currentByKey.ContainsKey(key));
            var salvaged = new List<EntryDescriptor>();
            foreach (var descriptor in cancelled.Concat(preempted))
            {
                var key = EntryKeyOf(descriptor);
                if (SchedulerPolicyFunctions.Salvage(affected.Contains(descriptor.TargetFunction), dirtyKeys.Contains(key))
                    && currentByKey.TryGetValue(key, out var current))
                    salvaged.Add(current);
            }

            var instant = dirty.Where(e => e.Tier == VcTier.Instant).ToList();
            if (refresh is not null)
            {
                var instantKeys = instant.Select(EntryKeyOf).ToHashSet(StringComparer.Ordinal);
                foreach (var entry in refresh)
                    if (instantKeys.Add(EntryKeyOf(entry)))
                        instant.Add(entry);
            }
            var async = dirty.Where(e => e.Tier != VcTier.Instant)
                .Concat(salvaged)
                .ToList();
            foreach (var entry in async)
            {
                var key = EntryKeyOf(entry);
                _stoppedProofs.Remove(key);
                _stoppedDeadOutcomes.Remove(key);
            }

            batch = new PublishBatch();
            DriverRun? instantRun = null;
            if (SchedulerPolicyFunctions.RunInstant(instant.Count > 0, implPathsChanged, async.Count > 0))
                instantRun = ExecuteInstantLocked(instant, batch, cancellationToken);
            if (instantRun is { StoppedBy: null })
                CollectStoppedForRescheduleLocked(entries, async, batch);
            asyncCycle = RegisterAsyncCycle(async, batch);
            instantResults = instantRun?.Results ?? Array.Empty<VerificationResult>();
        }
        finally
        {
            _driverLock.Release();
        }

        Publish(batch);
        StartRegisteredCycle(asyncCycle);
        return instantResults;
    }

    public async Task<IReadOnlyList<VerificationResult>> ExecuteAllAsync(CancellationToken cancellationToken = default)
    {
        using var use = BeginUse();
        CancelAllCycles();

        PublishBatch batch;
        InFlightCycle? asyncCycle;
        IReadOnlyList<VerificationResult> instantResults;

        await _driverLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _stoppedProofs.Clear();
            _stoppedDeadOutcomes.Clear();
            _stoppedRows.Clear();
            var entries = _driver.ListEntries();
            _lastEntries = entries;
            _lastTargetHashes = new Dictionary<string, ulong>(_driver.CurrentTargetHashes());

            var instant = entries.Where(e => e.Tier == VcTier.Instant).ToList();
            var async = entries.Where(e => e.Tier != VcTier.Instant).ToList();

            batch = new PublishBatch();
            instantResults = SchedulerPolicyFunctions.RunInstant(instant.Count > 0, _shardFiles.Count > 0, async.Count > 0)
                ? ExecuteInstantLocked(instant, batch, cancellationToken).Results
                : Array.Empty<VerificationResult>();
            asyncCycle = RegisterAsyncCycle(async, batch);
        }
        finally
        {
            _driverLock.Release();
        }

        Publish(batch);
        StartRegisteredCycle(asyncCycle);
        return instantResults;
    }

    internal async Task ExecuteVerifyRowsAsync(CancellationToken cancellationToken)
    {
        using var use = BeginUse();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);

        PublishBatch batch;
        InFlightCycle? recoveredCycle = null;

        await _driverLock.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            var allEntries = _driver.ListEntries();
            _lastEntries = allEntries;
            var rows = allEntries.Where(e => e.Kind == EntryKind.Verify && e.Tier == VcTier.Instant).ToList();
            batch = new PublishBatch();
            var run = ExecuteInstantLocked(rows, batch, linked.Token);
            if (run.StoppedBy is null)
                recoveredCycle = RecoverStoppedEntriesLocked(allEntries, batch);
        }
        finally
        {
            _driverLock.Release();
        }

        Publish(batch);
        StartRegisteredCycle(recoveredCycle);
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
            _shardFiles.Remove(filePath);
            _implPathsByFile.Remove(filePath);
            var prefix = filePath + "|";
            foreach (var key in _stoppedProofs.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
                _stoppedProofs.Remove(key);
            _stoppedDeadOutcomes.RemoveWhere(k => k.StartsWith(prefix, StringComparison.Ordinal));
            _stoppedRows.RemoveWhere(k => k.StartsWith(prefix, StringComparison.Ordinal));
            _driver.RemoveModule(filePath);
            _lastEntries = _driver.ListEntries();
            _lastTargetHashes = new Dictionary<string, ulong>(_driver.CurrentTargetHashes());
        }
        finally
        {
            _driverLock.Release();
        }
    }

    private DriverRun ExecuteInstantLocked(List<EntryDescriptor> instant, PublishBatch batch, CancellationToken token)
    {
        foreach (var entry in instant)
            batch.Decorations.Add(LiveDecoration.Running(entry));

        var run = _driver.ExecuteEntries(instant, token);
        if (run.StoppedBy is null) _failedTargets.Clear();
        foreach (var raw in run.Results)
        {
            _stoppedRows.Remove(EntryKeyOf(raw.SourceFile, raw.EntryName));
            var result = run.Withheld.GetValueOrDefault(raw, raw);
            if (run.Failures.TryGetValue(raw, out var failure))
            {
                _failedTargets.Add(raw.TargetFunction);
                result = failure.Display with
                {
                    Message = failure.Display.Message is { } detail ? $"{failure.Title}. {detail}" : failure.Title,
                };
            }
            batch.Decorations.Add(LiveDecoration.FromResult(result));
            batch.Results.Add(result);
        }
        CollectStuckEntriesLocked(instant, run, batch);
        batch.CoverageRun = run;
        batch.ShardFiles = ShardFilesLocked();
        batch.RunDiagnostics = run.Diagnostics;
        return run;
    }

    private List<string> ShardFilesLocked() =>
        _shardFiles.Count > 0
            ? [.. _shardFiles]
            : _lastEntries.Select(e => e.SourceFile).Distinct(StringComparer.Ordinal).ToList();

    private void CollectStoppedForRescheduleLocked(
        IReadOnlyList<EntryDescriptor> allEntries, List<EntryDescriptor> target, PublishBatch batch)
    {
        if (_stoppedProofs.Count == 0 && _stoppedDeadOutcomes.Count == 0)
            return;

        var currentByKey = new Dictionary<string, EntryDescriptor>(allEntries.Count, StringComparer.Ordinal);
        foreach (var entry in allEntries)
            currentByKey[EntryKeyOf(entry)] = entry;
        var existingKeys = target.Select(EntryKeyOf).ToHashSet(StringComparer.Ordinal);

        foreach (var (key, stopped) in _stoppedProofs)
        {
            batch.WithdrawnProofs.Add(stopped);
            if (currentByKey.TryGetValue(key, out var current) && existingKeys.Add(key))
                target.Add(current);
        }
        _stoppedProofs.Clear();

        foreach (var key in _stoppedDeadOutcomes)
        {
            if (currentByKey.TryGetValue(key, out var current) && existingKeys.Add(key))
                target.Add(current);
        }
        _stoppedDeadOutcomes.Clear();
    }

    private InFlightCycle? RecoverStoppedEntriesLocked(IReadOnlyList<EntryDescriptor> allEntries, PublishBatch batch)
    {
        if (_stoppedProofs.Count == 0 && _stoppedDeadOutcomes.Count == 0)
            return null;
        var reschedule = new List<EntryDescriptor>();
        CollectStoppedForRescheduleLocked(allEntries, reschedule, batch);
        return RegisterAsyncCycle(reschedule, batch);
    }

    private static List<DeadOutcomeReport>? CollectDeadOutcomes(IReadOnlyList<EntryDescriptor> batch, DriverRun run)
    {
        if (run.StoppedBy is not null) return null;
        var asked = batch.Where(d => d.Kind == EntryKind.DeadOutcomes).ToList();
        if (asked.Count == 0) return null;
        var answered = new Dictionary<(string, string), DeadOutcomeReport>();
        foreach (var report in run.DeadOutcomes)
            answered[(report.EntryName, report.TargetFunction)] = report;
        return [.. asked.Select(d => answered.TryGetValue((d.Name, d.TargetFunction), out var report)
            ? report
            : new DeadOutcomeReport(d.Name, d.TargetFunction, d.SourceFile, d.LogicHash, 0UL, []))];
    }

    private void CollectStuckEntriesLocked(IReadOnlyList<EntryDescriptor> descriptors, DriverRun run, PublishBatch batch)
    {
        if (run.StoppedBy is not { } stoppedBy) return;

        var produced = new HashSet<(string, string)>(
            run.Results.Select(r => (r.EntryName, r.TargetFunction)));
        var reason = stoppedBy.Message;

        foreach (var entry in descriptors)
        {
            var work = entry.Kind switch
            {
                EntryKind.Verify => Work.Verify,
                EntryKind.Forall => Work.Forall,
                EntryKind.ModuleVc => Work.ModuleVc,
                EntryKind.DeadOutcomes => Work.DeadOutcomes,
                _ => throw new ArgumentOutOfRangeException(nameof(descriptors)),
            };
            var recovery = SchedulerPolicyFunctions.OnStop(work, produced.Contains((entry.Name, entry.TargetFunction)));
            if (recovery == Recovery.Complete) continue;
            if (recovery == Recovery.RetryDeadOutcomes)
            {
                _stoppedDeadOutcomes.Add(EntryKeyOf(entry));
                continue;
            }
            var stuck = new VerificationResult(
                EntryName: entry.Name,
                SourceFile: entry.SourceFile,
                Line: entry.Line,
                Column: entry.Column,
                State: VerificationState.Unverified,
                Message: $"verification could not run: {reason}",
                TargetFunction: entry.TargetFunction);
            if (recovery == Recovery.RetryProof)
                _stoppedProofs[EntryKeyOf(entry)] = stuck;
            else
                _stoppedRows.Add(EntryKeyOf(entry));
            batch.Decorations.Add(LiveDecoration.FromResult(stuck));
            batch.Results.Add(stuck);
        }
    }

    private InFlightCycle? RegisterAsyncCycle(List<EntryDescriptor> async, PublishBatch batch)
    {
        if (async.Count == 0) return null;

        // A dead-outcome entry is no obligation, so it draws no placeholder.
        foreach (var entry in async)
            if (entry.Kind != EntryKind.DeadOutcomes)
                batch.Decorations.Add(LiveDecoration.Running(entry));

        lock (_cyclesLock)
        {
            if (_disposed != 0) return null;
            var use = BeginUse();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            var cycle = new InFlightCycle(
                cts,
                new HashSet<string>(async.Select(d => d.TargetFunction), StringComparer.Ordinal),
                async,
                use);

            _cycles.Add(cycle);
            return cycle;
        }
    }

    private void StartRegisteredCycle(InFlightCycle? cycle)
    {
        if (cycle is null) return;
        if (cycle.Cts.IsCancellationRequested)
        {
            lock (_cyclesLock)
                _cycles.Remove(cycle);
            cycle.Cts.Dispose();
            cycle.Use.Dispose();
            return;
        }

        _ = Task.Run(() => RunAsyncCycleAsync(cycle), CancellationToken.None);
    }

    private void Publish(PublishBatch batch)
    {
        foreach (var stopped in batch.WithdrawnProofs)
            _withdrawStoppedProof(stopped);
        if (batch.Decorations.Count > 0)
            _publishDecorations(batch.Decorations);
        if (batch.Results.Count > 0)
            _publishResults(batch.Results);
        if (batch.CoverageRun is not null)
            _publishCoverage(batch.CoverageRun);
        if (batch.ShardFiles is not null && batch.RunDiagnostics is not null)
            _publishRunDiagnostics(batch.ShardFiles, batch.RunDiagnostics);
        if (batch.DeadOutcomes is { Count: > 0 })
            _publishDeadOutcomes(batch.DeadOutcomes);
    }

    private async Task RunAsyncCycleAsync(InFlightCycle cycle)
    {
        var token = cycle.Cts.Token;
        try
        {
            PublishBatch? batch = null;
            InFlightCycle? recoveredCycle = null;

            await _workerPool.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await _driverLock.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    var run = _driver.ExecuteEntries(cycle.Descriptors, token);
                    if (token.IsCancellationRequested) return;

                    batch = new PublishBatch();
                    foreach (var raw in run.Results)
                    {
                        var result = run.Withheld.GetValueOrDefault(raw, raw);
                        _stoppedProofs.Remove(EntryKeyOf(result.SourceFile, result.EntryName));
                        _stoppedRows.Remove(EntryKeyOf(result.SourceFile, result.EntryName));
                        batch.Decorations.Add(LiveDecoration.FromResult(result));
                        batch.Results.Add(result);
                    }
                    CollectStuckEntriesLocked(cycle.Descriptors, run, batch);
                    batch.CoverageRun = run;
                    batch.ShardFiles = ShardFilesLocked();
                    batch.RunDiagnostics = run.Diagnostics;
                    batch.DeadOutcomes = CollectDeadOutcomes(cycle.Descriptors, run);
                    if (run.StoppedBy is null)
                    {
                        foreach (var report in run.DeadOutcomes)
                            _stoppedDeadOutcomes.Remove(EntryKeyOf(report.SourceFile, report.EntryName));
                        recoveredCycle = RecoverStoppedEntriesLocked(_driver.ListEntries(), batch);
                    }
                }
                finally
                {
                    _driverLock.Release();
                }
            }
            finally
            {
                _workerPool.Release();
            }

            // Publish outside _driverLock and _workerPool so LSP diagnostics,
            // row suggestion SMT, and mutation status never starve other edits or shards.
            if (batch is not null && !token.IsCancellationRequested)
            {
                Publish(batch);
                StartRegisteredCycle(recoveredCycle);
            }
            else if (recoveredCycle is not null)
            {
                try { recoveredCycle.Cts.Cancel(); } catch (ObjectDisposedException) { }
                StartRegisteredCycle(recoveredCycle);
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

        var cancelled = new List<EntryDescriptor>();
        lock (_cyclesLock)
        {
            foreach (var cycle in _cycles.ToArray())
            {
                if (!cycle.Targets.Overlaps(affected)) continue;
                cancelled.AddRange(cycle.Descriptors);
                try { cycle.Cts.Cancel(); } catch (ObjectDisposedException) { }
                _cycles.Remove(cycle);
            }
        }
        return cancelled;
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
        EntryKeyOf(entry.SourceFile, entry.Name);

    private static string EntryKeyOf(string sourceFile, string name) =>
        sourceFile + "|" + name;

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
        try { drained.Wait(DisposeDrainTimeout); }
        catch (AggregateException) { }
#pragma warning restore VSTHRD002
        if (drained.IsCompleted) ReleaseResources();
        else _ = drained.ContinueWith(_ => ReleaseResources(), CancellationToken.None,
            TaskContinuationOptions.None, TaskScheduler.Default);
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

    private sealed class PublishBatch
    {
        public List<LiveDecoration> Decorations { get; } = [];
        public List<VerificationResult> Results { get; } = [];
        public List<VerificationResult> WithdrawnProofs { get; } = [];
        public DriverRun? CoverageRun { get; set; }
        public List<string>? ShardFiles { get; set; }
        public IReadOnlyList<Diagnostic>? RunDiagnostics { get; set; }
        public List<DeadOutcomeReport>? DeadOutcomes { get; set; }
    }

    private sealed class InFlightCycle
    {
        public InFlightCycle(
            CancellationTokenSource cts,
            HashSet<string> targets,
            IReadOnlyList<EntryDescriptor> descriptors,
            ResourceUse use)
        {
            Cts = cts;
            Targets = targets;
            Descriptors = descriptors;
            Use = use;
        }

        public CancellationTokenSource Cts { get; }
        public HashSet<string> Targets { get; }
        public IReadOnlyList<EntryDescriptor> Descriptors { get; }
        public ResourceUse Use { get; }
    }
}
