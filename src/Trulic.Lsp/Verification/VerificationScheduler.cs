using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Mutation;

namespace Trulic.Lsp.Verification;

/// <summary>
/// LSP-side policy seat for live verification (ADR-0004). Owns one
/// <see cref="IncrementalDriver"/> per workspace, batches descriptors by
/// <see cref="VcTier"/>, runs Instant-tier entries synchronously before
/// returning, dispatches Fast / Background tiers to a bounded worker pool,
/// and cancels in-flight discharges whose target function's transitive
/// Logic Hash changed on the next edit (the cancel-by-Logic-Hash-diff
/// policy).
///
/// <para>The driver is tier-blind by design (ADR-0003): the scheduler is
/// the only component that reads <see cref="EntryDescriptor.Tier"/> as a
/// scheduling concept. Cache short-circuit lives inside
/// <see cref="IncrementalDriver.ExecuteEntries"/>; the scheduler does not
/// re-implement it.</para>
///
/// <para>The SMT worker pool may be shared across schedulers (see
/// <see cref="Create"/>'s <c>sharedWorkerPool</c>): <see cref="DriverPool"/>
/// hands every per-import-closure scheduler the same semaphore so
/// <c>maxParallelSmt</c> bounds concurrent discharges across the whole
/// workspace rather than per shard.</para>
///
/// <para>Threading: instances are safe to use from multiple threads. The
/// underlying driver is <em>not</em> thread-safe, so every call into it
/// (<see cref="IncrementalDriver.ApplyEdit"/>,
/// <see cref="IncrementalDriver.ListEntries"/>,
/// <see cref="IncrementalDriver.ExecuteEntries"/>) is serialised through a
/// single <see cref="SemaphoreSlim"/>. Background discharges re-acquire
/// that lock per execution, so an edit that lands while a background batch
/// is running cannot mutate the driver concurrently with it.</para>
/// </summary>
/// <remarks>Cancellation ends active selection, not resource ownership. Dispose waits at most five seconds;
/// unfinished cycles and admitted driver operations retain resources until they finish.
/// <see cref="DisposalCompleted"/> signals resource release.</remarks>
public sealed class VerificationScheduler : IDisposable
{
    private readonly IIncrementalDriver _driver;
    private readonly SemaphoreSlim _workerPool;
    // True when this scheduler created _workerPool and must dispose it. False
    // when the pool was injected (shared across schedulers by DriverPool so
    // maxParallelSmt caps SMT concurrency workspace-wide, not per-shard); the
    // owner disposes a shared pool, not us.
    private readonly bool _ownsWorkerPool;
    // Serialises every access to the non-thread-safe driver: ApplyEdit,
    // ListEntries, CurrentTargetHashes, and ExecuteEntries (instant +
    // background). Async-aware so background workers can await it without
    // blocking a pool thread.
    private readonly SemaphoreSlim _driverLock = new(1, 1);
    private readonly object _cyclesLock = new();
    private readonly List<InFlightCycle> _cycles = new();
    private readonly HashSet<ResourceUse> _unfinished = [];
    private readonly TaskCompletionSource _disposalCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Completes after all admitted resource users finish and owned resources are released.</summary>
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
    // Fired after each ExecuteEntries with that run's pipeline diagnostics
    // (semantic / generated-C# compile errors, ModuleVcGenerator encoder
    // failures → TRULIC8001) keyed by the file that triggered the run, so the
    // coordinator can surface them in the Problems panel instead of dropping
    // them once stuck-entry resolution has read them.
    private readonly Action<string, IReadOnlyList<Diagnostic>> _publishRunDiagnostics;
    // Fired after each async run with the dead-outcome reports (#1276) of the
    // run's DeadOutcomes entries, one per entry, so the coordinator can show
    // TRULIC3022 where `trulic compile` reports it.
    private readonly Action<IReadOnlyList<DeadOutcomeReport>> _publishDeadOutcomes;
    // Fired after each run with the run itself, so the coordinator can credit
    // its claims' reach to the outcome obligation (TRULIC3005, #302).
    private readonly Action<DriverRun> _publishCoverage;
    private IReadOnlyDictionary<string, ulong> _lastTargetHashes;
    // Snapshot of the driver's entries after the most recent edit, captured
    // under _driverLock and exposed without re-locking so the coordinator can
    // reconcile its per-file state (prune deleted obligations) without
    // blocking on a running background discharge.
    private volatile IReadOnlyList<EntryDescriptor> _lastEntries = Array.Empty<EntryDescriptor>();
    private int _disposed;

    /// <summary>
    /// Default worker-pool ceiling per ADR-0004: cap at 8 to bound the
    /// Z3 context memory footprint (50-200 MB each) so a cold-load spike
    /// doesn't cause GC thrashing on high-core dev workstations. Configurable
    /// through <see cref="Create"/>'s <c>maxParallelSmt</c> parameter,
    /// which flows from <c>trulic.json</c>'s
    /// <c>verify.maxParallelSmt</c> knob.
    /// </summary>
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
        // Start the prior-hash map empty so the first ApplyEditAsync call
        // observes every target as "new vs nothing-seen-yet" and dispatches
        // all entries. After the first cycle, subsequent edits diff against
        // the actual workspace state and only re-run what changed.
        _lastTargetHashes = new Dictionary<string, ulong>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Construct a scheduler wired to an existing driver. The
    /// <paramref name="publishDecoration"/> and
    /// <paramref name="publishResult"/> callbacks fire from worker
    /// threads — the LSP server must marshal them onto its
    /// notification-sending pipeline.
    /// </summary>
    /// <param name="driver">The warm-state driver this scheduler will route through.</param>
    /// <param name="maxParallelSmt">
    /// Worker-pool size; defaults to <see cref="DefaultWorkerCount"/>.
    /// </param>
    /// <param name="publishDecoration">
    /// Called for every live-decoration update (queued, running,
    /// resolved) the scheduler issues. The publisher batches them and
    /// sends the <c>trulic/liveDecorations</c> notification.
    /// </param>
    /// <param name="publishResult">
    /// Called for every resolved <see cref="VerificationResult"/>. The
    /// publisher converts it into the appropriate LSP diagnostic /
    /// CodeLens / hover refresh.
    /// </param>
    /// <param name="publishRunDiagnostics">
    /// Called after each discharge with that run's pipeline diagnostics
    /// (compile / encoder failures) keyed by the file that triggered the run,
    /// so the coordinator can surface them in the Problems panel.
    /// </param>
    /// <param name="sharedWorkerPool">
    /// SMT worker-pool semaphore to borrow instead of creating one. Passed by
    /// <see cref="DriverPool"/> so a single pool caps concurrent discharges
    /// across every per-import-closure scheduler — otherwise <c>maxParallelSmt</c>
    /// would apply per shard and a workspace of N disjoint closures could run
    /// N×<c>maxParallelSmt</c> solvers at once. When supplied, <paramref name="maxParallelSmt"/>
    /// is ignored (the shared pool already encodes the cap) and the scheduler
    /// does not dispose it. When null, the scheduler owns a pool sized from
    /// <paramref name="maxParallelSmt"/>.
    /// </param>
    /// <param name="publishDeadOutcomes">
    /// Called after each async run with one dead-outcome report (#1276) per
    /// <see cref="EntryKind.DeadOutcomes"/> entry the run was asked, empty
    /// when the run found none or stopped before it asked.
    /// </param>
    /// <param name="publishCoverage">
    /// Called after each run with the run, once its results are published:
    /// the coordinator reads the outcomes its claims reach
    /// (<see cref="DriverRun.ClaimOutcomes"/>, #302).
    /// </param>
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

    /// <summary>
    /// Apply an edit through the underlying driver, diff Logic Hashes,
    /// cancel in-flight discharges whose target hash changed, and
    /// dispatch entries dirtied by the edit. Returns once the Instant-tier
    /// work has resolved; Fast/Background-tier discharges continue on the
    /// worker pool and publish their results asynchronously through the
    /// publishers passed to <see cref="Create"/>.
    /// </summary>
    public async Task<IReadOnlyList<VerificationResult>> ApplyEditAsync(
        string filePath, ModuleDecl module, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(module);

        // Cancel in-flight cycles touching this file BEFORE awaiting the driver
        // lock. A background discharge holds _driverLock for the whole duration
        // of its SMT/proof work, so if we awaited the lock first we'd block the
        // edit lane behind it and couldn't signal cancellation until it had
        // already finished — defeating cancel-on-edit (ADR-0004 §latency).
        // Signalling first lets the discharge observe the token between claims,
        // unwind, and release the lock promptly. Their descriptors are salvaged
        // below once we know which targets the edit actually changed.
        using var use = BeginUse();
        var preempted = CancelCyclesTouchingFile(filePath);

        await _driverLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _driver.ApplyEdit(filePath, module);
            var newHashes = _driver.CurrentTargetHashes();
            var affected = DiffAffectedTargets(_lastTargetHashes, newHashes);
            _lastTargetHashes = new Dictionary<string, ulong>(newHashes);

            // Capture the previous entry snapshot before overwriting it: the
            // per-entry diff below is what detects spec-block-only edits.
            var previousEntries = _lastEntries;
            var entries = _driver.ListEntries();
            _lastEntries = entries;

            // An entry is dirty when its target function's logic changed or its
            // own descriptor hash changed. Evidence-enabled proof descriptors
            // fold source positions into that hash so nested locations refresh.
            //
            // Last-wins on duplicate keys: un-analyzed source can carry two
            // same-named verify blocks on one function (e.g. a copy-pasted
            // block mid-edit), which produces duplicate entry names. The
            // decoration map downstream is last-wins for the same reason;
            // a throwing ToDictionary here would crash the edit lane.
            var previousEntryHashes = new Dictionary<string, ulong>(previousEntries.Count, StringComparer.Ordinal);
            foreach (var previous in previousEntries)
                previousEntryHashes[EntryKeyOf(previous)] = previous.LogicHash;
            var dirty = entries
                .Where(e => affected.Contains(e.TargetFunction)
                    || !previousEntryHashes.TryGetValue(EntryKeyOf(e), out var priorHash)
                    || priorHash != e.LogicHash)
                .ToList();

            // Cancel-by-Logic-Hash-diff: cancel the remaining in-flight cycles
            // (those in other files, untouched by the pre-lock pass) whose
            // target set intersects the affected set, salvaging their
            // unaffected descriptors. A no-op / unaffected edit leaves them
            // alone so they finish and populate the cache.
            var salvaged = CancelIntersectingCycles(affected);

            // Re-dispatch the pre-lock-cancelled descriptors whose target the
            // edit did NOT change — they were valid in-flight work cancelled
            // only to free the lock. Entries already in `dirty` (by target
            // diff or per-entry diff) are excluded so a claim edit doesn't
            // dispatch the same entry twice in one cycle. Salvage resolves
            // through the CURRENT entry list (#326): a descriptor whose entry
            // the edit renamed or deleted no longer resolves and is dropped —
            // re-executing it would waste a discharge on an entry the driver
            // can no longer find — and a surviving entry is re-dispatched as
            // its current descriptor so its position and hash are fresh.
            // Last-wins on duplicate keys, same as the per-entry diff above.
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

    /// <summary>
    /// Force a re-execution of every known entry (cold-cache scenario).
    /// Used on workspace open and when consumers want a full refresh.
    /// Returns once the Instant-tier work has resolved.
    /// </summary>
    public async Task<IReadOnlyList<VerificationResult>> ExecuteAllAsync(CancellationToken cancellationToken = default)
    {
        // A full refresh supersedes everything currently in flight. Cancel
        // before awaiting the lock so a background discharge holding it
        // unwinds and releases it promptly instead of blocking the refresh.
        using var use = BeginUse();
        CancelAllCycles();
        await _driverLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = _driver.ListEntries();
            _lastEntries = entries;
            // Adopt the current target-hash snapshot as the baseline so
            // a follow-up no-op ApplyEditAsync diffs as "nothing changed"
            // rather than "everything is new". Without this, every edit
            // after a full execute would re-dispatch the entire workspace.
            _lastTargetHashes = new Dictionary<string, ulong>(_driver.CurrentTargetHashes());

            var instant = entries.Where(e => e.Tier == VcTier.Instant).ToList();
            var async = entries.Where(e => e.Tier != VcTier.Instant).ToList();

            // No single originating file for a full refresh; run diagnostics
            // are surfaced through the per-file edit path instead.
            var instantResults = ExecuteInstantLocked(instant, originatingFile: null, cancellationToken);
            DispatchAsyncCycle(async, originatingFile: null);
            return instantResults;
        }
        finally
        {
            _driverLock.Release();
        }
    }

    /// <summary>
    /// The driver's entry descriptors as of the most recent edit. Read by
    /// the coordinator to reconcile per-file state against the obligations
    /// that still exist (so a deleted verify block (with or without `forall`)
    /// stops republishing). Lock-free by design — never blocks on a running
    /// background discharge.
    /// </summary>
    public IReadOnlyList<EntryDescriptor> CurrentEntries => _lastEntries;

    /// <summary>
    /// Drop a module from the underlying driver, serialised through the
    /// same lock as every other driver access so a concurrent background
    /// discharge can't race the removal. Awaits the lock rather than
    /// blocking: the lock can be held for several seconds by a background
    /// discharge, and this runs on the LSP <c>didClose</c> path, so a
    /// synchronous wait would freeze message handling (completions, hover)
    /// until the batch finished.
    /// </summary>
    public async Task RemoveModuleAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        // Cancel the file's in-flight cycles before awaiting the lock, for the
        // same reason as the edit path: a Fast/Background discharge for this
        // file holds _driverLock, so awaiting first would block the close and —
        // worse — let that cycle finish and republish results/decorations for
        // the file *after* it was removed, so OnDocumentClosedAsync's empty-set
        // publish would race against re-added stale rows. Signalling first makes
        // the discharge unwind without publishing.
        using var use = BeginUse();
        CancelCyclesTouchingFile(filePath);
        await _driverLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _driver.RemoveModule(filePath);
            _lastEntries = _driver.ListEntries();
            // Adopt the post-removal hash baseline so the dropped module's
            // targets are gone from it. A later reopen then diffs them as
            // "new" and re-dispatches, even if the reopened content hashes
            // identically to the pre-close state.
            _lastTargetHashes = new Dictionary<string, ulong>(_driver.CurrentTargetHashes());
        }
        finally
        {
            _driverLock.Release();
        }
    }

    /// <summary>
    /// Run the Instant tier synchronously. The caller must already hold
    /// <see cref="_driverLock"/>; results are published and returned before
    /// the edit cycle hands control back to the caller.
    /// </summary>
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

    /// <summary>
    /// One report per dead-outcome entry of <paramref name="batch"/>: the
    /// run's, or an empty one when the run stopped before it asked (an
    /// analysis error, which `trulic compile` reports instead).
    /// </summary>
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

    /// <summary>
    /// When a run aborts on semantic / generated-C# errors it returns
    /// diagnostics but no results, leaving the dispatched entries painted as
    /// <c>running…</c> forever. Resolve each unproduced entry to
    /// <see cref="VerificationState.Unverified"/> (the run completed; it just
    /// couldn't execute) so the spinner clears. The reason is the error that
    /// stopped the run (<see cref="DriverRun.StoppedBy"/>), never one the
    /// project lowered (#1276 pass 8, N19); a run that executed resolves
    /// nothing here.
    /// </summary>
    private void ResolveStuckEntries(IReadOnlyList<EntryDescriptor> batch, DriverRun run)
    {
        if (run.StoppedBy is not { } stoppedBy) return;

        var produced = new HashSet<(string, string)>(
            run.Results.Select(r => (r.EntryName, r.TargetFunction)));
        var reason = stoppedBy.Message;

        foreach (var entry in batch)
        {
            // A dead-outcome entry has no result to resolve: its findings
            // clear through the report the run publishes for it.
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

    /// <summary>
    /// Queue the Fast/Background tier on the worker pool. Publishes the
    /// Running placeholders immediately, then registers an in-flight cycle
    /// whose execution re-acquires <see cref="_driverLock"/> so it can
    /// never run concurrently with an edit.
    /// </summary>
    private void DispatchAsyncCycle(List<EntryDescriptor> async, string? originatingFile)
    {
        if (async.Count == 0) return;

        // A dead-outcome entry is no obligation, so it draws no placeholder.
        foreach (var entry in async)
            if (entry.Kind != EntryKind.DeadOutcomes)
                _publishDecoration(LiveDecoration.Running(entry));

        // Linked to the dispose token only — NOT to any per-edit token.
        // Linking to the debounced edit token would let the next edit
        // (even an unaffected one) cancel this cycle, defeating the
        // cancel-by-Logic-Hash-diff policy.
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

                // Skip publishing if a concurrent edit cancelled us between
                // the execute returning and here — the affected entries are
                // already being re-dispatched on the new cycle.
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
            // Cancellation is the policy, not a defect; cancelled cycles
            // simply don't publish results.
        }
        finally
        {
            lock (_cyclesLock)
                _cycles.Remove(cycle);
            cycle.Cts.Dispose();
            cycle.Use.Dispose();
        }
    }

    /// <summary>
    /// Cancel every in-flight cycle whose target set overlaps
    /// <paramref name="affected"/>, returning the descriptors from those
    /// cycles whose target was <em>not</em> affected so the caller can
    /// re-dispatch them (they were valid work cancelled only as collateral
    /// of sharing a cycle with an affected target).
    /// </summary>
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

    /// <summary>
    /// Cancel every in-flight cycle that includes a descriptor for
    /// <paramref name="filePath"/>, remove them, and return their descriptors
    /// so the caller can re-dispatch the ones the impending edit doesn't
    /// affect. Used pre-lock by <see cref="ApplyEditAsync"/> to break the
    /// lock-ordering catch-22 where the edit would otherwise wait behind the
    /// very discharge it needs to cancel.
    /// </summary>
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

    /// <summary>
    /// Identity key for the per-entry dirty diff: file-qualified entry name.
    /// Names are unique per file for well-formed source, but un-analyzed
    /// source can produce duplicates (two same-named verify blocks on one
    /// function); consumers of this key must treat collisions as last-wins,
    /// never as an error.
    /// </summary>
    private static string EntryKeyOf(EntryDescriptor entry) =>
        entry.SourceFile + "|" + entry.Name;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _disposeCts.Cancel(); } catch (ObjectDisposedException) { }

        // Cancel every in-flight cycle and drain (bounded) before disposing the
        // lock / pool / driver they touch. Cancelling only *signals* the worker
        // tasks; one may still be inside _driver.ExecuteEntries or about to
        // release _driverLock / _workerPool. Disposing those underneath it
        // throws ObjectDisposedException (or worse, tears down the ALC mid
        // discharge), so wait for the tasks to unwind first.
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

    /// <summary>
    /// Capture a <see cref="MutationBaseline"/> reusing this scheduler's warm
    /// driver assembly and branch tables without entering the SMT worker pool.
    /// Holds <see cref="_driverLock"/> only long enough to retain a lease on
    /// an already-current stage (returning null without reloading when stale);
    /// baseline row execution runs outside <see cref="_driverLock"/> so it
    /// never blocks the instant edit lane. Returns null when the underlying
    /// driver does not expose <see cref="IMutationBaselineSource"/>.
    /// </summary>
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
            // Retain only an already-current warm stage under _driverLock so
            // baseline reloads never block ApplyEditAsync on the edit lane.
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
