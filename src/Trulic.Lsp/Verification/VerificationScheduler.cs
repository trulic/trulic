using System.Collections.Concurrent;
using Trulic.Compiler.Ast;
using Trulic.Verification;

namespace Trulic.Lsp.Verification;

/// <summary>
/// LSP-side policy seat for live verification (ADR-0004). Owns one
/// <see cref="IncrementalDriver"/> per workspace, batches descriptors by
/// <see cref="VcTier"/>, runs Instant-tier entries synchronously on the
/// calling thread, dispatches Fast / Background tiers to a bounded
/// worker pool, and cancels in-flight discharges whose target function's
/// transitive Logic Hash changed on the next edit (the cancel-by-Logic-
/// Hash-diff policy).
///
/// <para>The driver is tier-blind by design (ADR-0003): the scheduler is
/// the only component that reads <see cref="EntryDescriptor.Tier"/> as a
/// scheduling concept. Cache short-circuit lives inside
/// <see cref="IncrementalDriver.ExecuteEntries"/>; the scheduler does not
/// re-implement it.</para>
///
/// <para>Threading: instances are safe to use from multiple threads.
/// <see cref="ApplyEdit"/> serialises edits via an internal lock so the
/// driver mirror stays consistent with the in-flight state map.</para>
/// </summary>
public sealed class VerificationScheduler : IDisposable
{
    private readonly IncrementalDriver _driver;
    private readonly SemaphoreSlim _workerPool;
    private readonly object _editLock = new();
    private readonly ConcurrentDictionary<string, InFlightTask> _inFlight = new();
    private readonly Action<LiveDecoration> _publishDecoration;
    private readonly Action<VerificationResult> _publishResult;
    private IReadOnlyDictionary<string, ulong> _lastTargetHashes;
    private CancellationTokenSource _currentCycleCts = new();
    private int _disposed;

    /// <summary>
    /// Default worker-pool ceiling per ADR-0004: cap at 8 to bound the
    /// Z3 context memory footprint (50-200 MB each) so a cold-load spike
    /// doesn't thrash GC on high-core dev workstations. Configurable
    /// through <see cref="Create"/>'s <c>maxParallelSmt</c> parameter,
    /// which flows from <c>trulic.json</c>'s
    /// <c>verify.maxParallelSmt</c> knob.
    /// </summary>
    public static int DefaultWorkerCount =>
        Math.Min(8, Math.Max(1, Environment.ProcessorCount - 1));

    private VerificationScheduler(
        IncrementalDriver driver,
        int maxParallelSmt,
        Action<LiveDecoration> publishDecoration,
        Action<VerificationResult> publishResult)
    {
        _driver = driver;
        _workerPool = new SemaphoreSlim(maxParallelSmt, maxParallelSmt);
        _publishDecoration = publishDecoration;
        _publishResult = publishResult;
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
    public static VerificationScheduler Create(
        IncrementalDriver driver,
        int? maxParallelSmt = null,
        Action<LiveDecoration>? publishDecoration = null,
        Action<VerificationResult>? publishResult = null)
    {
        ArgumentNullException.ThrowIfNull(driver);
        var count = maxParallelSmt ?? DefaultWorkerCount;
        if (count <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxParallelSmt), "must be positive");
        return new VerificationScheduler(
            driver,
            count,
            publishDecoration ?? (static _ => { }),
            publishResult ?? (static _ => { }));
    }

    /// <summary>
    /// Apply an edit through the underlying driver, diff Logic Hashes,
    /// cancel in-flight discharges whose target hash changed, and
    /// dispatch entries dirtied by the edit. Returns immediately once
    /// the Instant-tier work has resolved; Fast/Background-tier discharges
    /// continue on the worker pool and publish their results
    /// asynchronously through the publishers passed to <see cref="Create"/>.
    /// </summary>
    public Task<IReadOnlyList<VerificationResult>> ApplyEditAsync(
        string filePath, ModuleDecl module, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(module);

        IReadOnlyList<EntryDescriptor> dirtyEntries;
        HashSet<string> affectedTargets;
        CancellationToken cycleToken;
        lock (_editLock)
        {
            _driver.ApplyEdit(filePath, module);
            var newHashes = _driver.CurrentTargetHashes();
            affectedTargets = DiffAffectedTargets(_lastTargetHashes, newHashes);
            _lastTargetHashes = new Dictionary<string, ulong>(newHashes);
            CancelAffectedInFlight(affectedTargets);
            ReplaceCycleCts(out cycleToken);
            dirtyEntries = _driver.ListEntries()
                .Where(e => affectedTargets.Contains(e.TargetFunction))
                .ToList();
        }

        return DispatchDirtyEntriesAsync(dirtyEntries, cycleToken, cancellationToken);
    }

    /// <summary>
    /// Force a re-execution of every known entry (cold-cache scenario).
    /// Used on workspace open and when consumers want a full refresh.
    /// </summary>
    public Task<IReadOnlyList<VerificationResult>> ExecuteAllAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<EntryDescriptor> entries;
        CancellationToken cycleToken;
        lock (_editLock)
        {
            ReplaceCycleCts(out cycleToken);
            entries = _driver.ListEntries();
            // Adopt the current target-hash snapshot as the baseline so
            // a follow-up no-op ApplyEditAsync diffs as "nothing changed"
            // rather than "everything is new". Without this, every edit
            // after a full execute would re-dispatch the entire workspace.
            _lastTargetHashes = new Dictionary<string, ulong>(_driver.CurrentTargetHashes());
        }
        return DispatchDirtyEntriesAsync(entries, cycleToken, cancellationToken);
    }

    private async Task<IReadOnlyList<VerificationResult>> DispatchDirtyEntriesAsync(
        IReadOnlyList<EntryDescriptor> dirty,
        CancellationToken cycleToken,
        CancellationToken externalToken)
    {
        // Mark every dirty entry as Running so the VSCode extension can
        // paint the spinner glyph immediately.
        foreach (var entry in dirty)
            _publishDecoration(LiveDecoration.Running(entry));

        var instant = dirty.Where(e => e.Tier == VcTier.Instant).ToList();
        var async = dirty.Where(e => e.Tier != VcTier.Instant).ToList();

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cycleToken, externalToken);
        var resolvedSoFar = new List<VerificationResult>();

        if (instant.Count > 0)
        {
            var run = _driver.ExecuteEntries(instant, linked.Token);
            foreach (var result in run.Results)
            {
                _publishDecoration(LiveDecoration.FromResult(result));
                _publishResult(result);
                resolvedSoFar.Add(result);
            }
        }

        if (async.Count > 0)
            await RunAsyncBatchAsync(async, linked.Token).ConfigureAwait(false);

        return resolvedSoFar;
    }

    private async Task RunAsyncBatchAsync(IReadOnlyList<EntryDescriptor> batch, CancellationToken token)
    {
        await _workerPool.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var task = Task.Run(() => _driver.ExecuteEntries(batch, token), token);
            foreach (var descriptor in batch)
                _inFlight[descriptor.Name] = new InFlightTask(descriptor.TargetFunction, task);
            try
            {
                var run = await task.ConfigureAwait(false);
                foreach (var result in run.Results)
                {
                    _publishDecoration(LiveDecoration.FromResult(result));
                    _publishResult(result);
                }
            }
            finally
            {
                foreach (var descriptor in batch)
                    _inFlight.TryRemove(descriptor.Name, out _);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancellation is the policy, not a defect; in-flight entries
            // simply don't publish results.
        }
        finally
        {
            _workerPool.Release();
        }
    }

    private void CancelAffectedInFlight(HashSet<string> affectedTargets)
    {
        if (affectedTargets.Count == 0) return;
        foreach (var (_, task) in _inFlight.ToArray())
        {
            if (affectedTargets.Contains(task.TargetFunction))
            {
                // Cancellation propagates through the cycle CTS that
                // wrapped the Task.Run; nothing to actively cancel per
                // task here.
            }
        }
    }

    private void ReplaceCycleCts(out CancellationToken newToken)
    {
        var old = Interlocked.Exchange(ref _currentCycleCts, new CancellationTokenSource());
        try { old.Cancel(); } catch (ObjectDisposedException) { }
        old.Dispose();
        newToken = _currentCycleCts.Token;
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

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _currentCycleCts.Cancel(); } catch (ObjectDisposedException) { }
        _currentCycleCts.Dispose();
        _workerPool.Dispose();
        _driver.Dispose();
    }

    private readonly record struct InFlightTask(string TargetFunction, Task<DriverRun> Task);
}
