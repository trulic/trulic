using System.Diagnostics.CodeAnalysis;
using Trulic.Compiler.Ast;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Owns one <see cref="IncrementalDriver"/> + <see cref="VerificationScheduler"/>
/// per connected component of the workspace's import graph (ADR-0004
/// §multi-driver). Each component has its own driver lock, so an edit in one
/// import-closure never waits behind a long SMT/proof discharge running in a
/// disjoint one — the cross-file stall of the single-driver model.
///
/// <para>Soundness: the single driver compiled every module together because
/// cross-module imports make one module's verification depend on the others.
/// <see cref="ImportGraphPartitioner"/> only splits modules that are mutually
/// unreachable through imports, so each per-component driver still compiles a
/// self-contained module set — same results, just parallelised across
/// components.</para>
///
/// <para>Warm state is preserved across edits that don't change topology: a
/// component whose exact membership is unchanged keeps its existing driver
/// (and its loaded assembly / proof cache). Only components whose membership
/// changed — because an edit added/removed an import that merged or split
/// closures — are rebuilt. Rebuilt schedulers are disposed (which cancels and
/// bounded-drains their in-flight work) so a superseded discharge can't
/// publish stale rows.</para>
///
/// <para>Thread-safe: the coordinator may call in from concurrent per-file
/// debounce callbacks. A single lock guards the synchronous topology work
/// (<see cref="Reconcile"/> and shard routing / map reads); the actual — and
/// possibly long — scheduler discharge runs outside that lock so disjoint
/// shards still verify in parallel. The per-component schedulers are
/// themselves thread-safe.</para>
/// </summary>
internal sealed class DriverPool : IDisposable
{
    private readonly string? _cacheRoot;
    private readonly bool _collectProofEvidence;
    private readonly Action<LiveDecoration> _publishDecoration;
    private readonly Action<VerificationResult> _publishResult;
    private readonly Action<string, IReadOnlyList<CompilerDiagnostic>> _publishRunDiagnostics;
    private readonly Action<IReadOnlyList<DeadOutcomeReport>> _publishDeadOutcomes;
    private readonly Action<DriverRun> _publishCoverage;
    private readonly Func<IReadOnlyList<(string FilePath, ModuleDecl Module)>, IIncrementalDriver> _driverFactory;

    // Serialises topology mutation (Reconcile) and shard-map reads/routing.
    // Held only for the synchronous map work — never across a scheduler
    // discharge, an await, or a scheduler disposal.
    private readonly object _poolLock = new();

    // One SMT worker pool shared by every shard so maxParallelSmt caps
    // concurrent discharges across the whole workspace, not per import-closure.
    // Owned here; schedulers borrow it (sharedWorkerPool) and must not dispose it.
    private readonly SemaphoreSlim _smtPool;

    // One shard per import-closure component, keyed by the component's stable
    // identity (the ordinal-min file path of its members).
    private readonly Dictionary<string, Shard> _shards = new(StringComparer.Ordinal);
    // File path -> owning shard key, for O(1) routing of edits/removals.
    private readonly Dictionary<string, string> _fileToShard = new(StringComparer.Ordinal);
    // Background disposals of superseded shards. A rebuilt/dropped shard is
    // disposed off the pool lock (its Dispose drains in-flight work under a
    // 5s cap; doing it under _poolLock would freeze every other file's edit
    // routing). Tracked so Dispose can drain them before tearing down the
    // shared semaphore their cancelled cycles may still be releasing.
    private readonly List<Task> _pendingDisposals = new();
    private readonly HashSet<VerificationScheduler> _retiring = [];
    private int _disposed;

    internal Task WorkIdle
    {
        get
        {
            lock (_poolLock)
                return Task.WhenAll(_pendingDisposals
                    .Concat(_shards.Values.Select(shard => shard.Scheduler.WorkIdle))
                    .Concat(_retiring.Select(scheduler => scheduler.DisposalCompleted)));
        }
    }

    public DriverPool(
        int? maxParallelSmt,
        string? cacheRoot,
        Action<LiveDecoration> publishDecoration,
        Action<VerificationResult> publishResult,
        Action<string, IReadOnlyList<CompilerDiagnostic>> publishRunDiagnostics,
        Func<Trulic.Compiler.Config.TrulicProjectConfig?>? configuredSeverities,
        Func<IReadOnlyList<(string FilePath, ModuleDecl Module)>, IIncrementalDriver>? driverFactory = null,
        bool collectProofEvidence = false,
        Action<IReadOnlyList<DeadOutcomeReport>>? publishDeadOutcomes = null,
        Action<DriverRun>? publishCoverage = null)
    {
        _publishDeadOutcomes = publishDeadOutcomes ?? (static _ => { });
        _publishCoverage = publishCoverage ?? (static _ => { });
        var count = maxParallelSmt ?? VerificationScheduler.DefaultWorkerCount;
        if (count <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxParallelSmt), "must be positive");
        _smtPool = new SemaphoreSlim(count, count);
        _cacheRoot = cacheRoot;
        _collectProofEvidence = collectProofEvidence;
        _publishDecoration = publishDecoration;
        _publishResult = publishResult;
        _publishRunDiagnostics = publishRunDiagnostics;
        // Default: real warm-state drivers sharing the CLI proof cache. Tests
        // inject a fake to drive the concurrency / disposal paths deterministically.
        // Each driver reads the project's severity overrides at every run, so
        // a lowered error does not stop live verification (#1276).
        _driverFactory = driverFactory ?? (modules => IncrementalDriver.Create(
            modules, cacheRoot: _cacheRoot, collectProofEvidence: _collectProofEvidence,
            configuredSeverities: configuredSeverities));
    }

    /// <summary>
    /// Entry descriptors across every shard, as of each shard's most recent
    /// edit. The scheduler snapshot per shard is lock-free (volatile), so this
    /// only holds <see cref="_poolLock"/> to read the shard map consistently —
    /// it never blocks on a running discharge.
    /// </summary>
    public IReadOnlyList<EntryDescriptor> CurrentEntries
    {
        get
        {
            lock (_poolLock)
                return _shards.Values.SelectMany(s => s.Scheduler.CurrentEntries).ToList();
        }
    }

    /// <summary>
    /// (Re)build the pool from the full module set, reusing shards whose
    /// membership is unchanged and rebuilding only those whose import closure
    /// changed. Routes the edited file to its (possibly new) shard and applies
    /// the edit there.
    /// </summary>
    public Task<IReadOnlyList<VerificationResult>> ApplyEditAsync(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> allModules,
        string editedFile,
        ModuleDecl editedModule,
        CancellationToken cancellationToken)
    {
        VerificationScheduler scheduler;
        List<VerificationScheduler> superseded;
        lock (_poolLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            superseded = Reconcile(allModules);
            scheduler = _shards[_fileToShard[editedFile]].Scheduler;
        }
        // Dispose superseded shards off the lock (and off the edit's critical
        // path) so a slow-cancelling discharge can't freeze edit routing.
        DisposeOffLock(superseded);
        return scheduler.ApplyEditAsync(editedFile, editedModule, cancellationToken);
    }

    /// <summary>
    /// Run every entry of every live shard again, each through its own
    /// scheduler (<see cref="VerificationScheduler.ExecuteAllAsync"/>), over
    /// the modules its driver holds now. A <c>trulic.json</c> reload changes
    /// which errors stop a run (#1276) without changing any Logic Hash, so no
    /// entry would re-dispatch on its own. Nothing is retired and no module
    /// is replayed (pass-8 review B13): replaying a snapshot taken before the
    /// run applied an older module over an edit made meanwhile, re-added a
    /// file closed meanwhile, and retiring disposed shards an edit was using.
    /// A shard an edit supersedes meanwhile is skipped: its successor ran
    /// every entry when it was built.
    /// </summary>
    public Task ExecuteAllAsync(CancellationToken cancellationToken)
    {
        List<VerificationScheduler> live;
        lock (_poolLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            live = _shards.Values.Select(s => s.Scheduler).ToList();
        }
        return Task.WhenAll(live.Select(scheduler => ExecuteAllOfAsync(scheduler, cancellationToken)));
    }

    private static async Task ExecuteAllOfAsync(VerificationScheduler scheduler, CancellationToken cancellationToken)
    {
        try
        {
            await scheduler.ExecuteAllAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // Superseded meanwhile; its successor ran every entry.
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Superseded meanwhile: its disposal cancelled the run.
        }
    }

    /// <summary>
    /// Drop a file from the pool. Reconciles against the remaining module set
    /// (which may split the file's old component) after removing it from the
    /// owning shard so its obligations stop participating in discharges.
    /// </summary>
    public async Task RemoveModuleAsync(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> remainingModules,
        string removedFile)
    {
        VerificationScheduler? owning = null;
        lock (_poolLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (_fileToShard.TryGetValue(removedFile, out var shardKey)
                && _shards.TryGetValue(shardKey, out var shard))
                owning = shard.Scheduler;
        }

        // The scheduler retains admitted driver users through cancellation and disposal.
        if (owning is not null)
            await owning.RemoveModuleAsync(removedFile).ConfigureAwait(false);

        List<VerificationScheduler> superseded;
        lock (_poolLock)
        {
            if (_disposed != 0) return;
            _fileToShard.Remove(removedFile);
            // The removal can split or empty a component; reconcile so the shard
            // map matches the new topology (drops the emptied shard, etc.).
            superseded = Reconcile(remainingModules);
        }
        DisposeOffLock(superseded);
    }

    /// <summary>
    /// Bring <see cref="_shards"/> in line with the import-closure partition of
    /// <paramref name="allModules"/>. A component is reused iff a shard exists
    /// whose member-file set is exactly equal; otherwise the overlapping old
    /// shards are superseded and a fresh shard is built for the component.
    /// Returns the superseded schedulers for the caller to dispose off-lock —
    /// this method runs under <see cref="_poolLock"/> and must not block on a
    /// scheduler's bounded drain. Caller must hold <see cref="_poolLock"/>.
    /// </summary>
    private List<VerificationScheduler> Reconcile(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> allModules)
    {
        var superseded = new List<VerificationScheduler>();
        var components = ImportGraphPartitioner.Partition(allModules);
        var desired = new Dictionary<string, ImportGraphPartitioner.Component>(StringComparer.Ordinal);
        foreach (var component in components)
            desired[ComponentKey(component)] = component;

        // Retire shards that no longer correspond to any desired component
        // (their closure merged into / split out of another component).
        foreach (var key in _shards.Keys.Where(k => !desired.ContainsKey(k)).ToList())
        {
            superseded.Add(_shards[key].Scheduler);
            _retiring.Add(_shards[key].Scheduler);
            _shards.Remove(key);
        }

        _fileToShard.Clear();
        foreach (var (key, component) in desired)
        {
            if (!_shards.TryGetValue(key, out var shard)
                || !shard.MemberFiles.SetEquals(component.Members.Select(m => m.FilePath)))
            {
                // New or membership-changed component: rebuild the shard so the
                // driver compiles exactly this component's modules.
                if (shard is not null)
                {
                    superseded.Add(shard.Scheduler);
                    _retiring.Add(shard.Scheduler);
                }
                shard = BuildShard(component);
                _shards[key] = shard;
            }
            foreach (var file in shard.MemberFiles)
                _fileToShard[file] = key;
        }
        _retiring.RemoveWhere(scheduler => scheduler.DisposalCompleted.IsCompleted);
        return superseded;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of the scheduler transfers to the returned Shard, which the pool stores in _shards and disposes when the shard is superseded.")]
    private Shard BuildShard(ImportGraphPartitioner.Component component)
    {
        var driver = _driverFactory(
            component.Members.Select(m => (m.FilePath, m.Module)).ToList());
        var scheduler = VerificationScheduler.Create(
            driver,
            publishDecoration: _publishDecoration,
            publishResult: _publishResult,
            publishRunDiagnostics: (file, diags) => _publishRunDiagnostics(file, diags),
            sharedWorkerPool: _smtPool,
            publishDeadOutcomes: reports => _publishDeadOutcomes(reports),
            publishCoverage: run => _publishCoverage(run));
        var memberFiles = new HashSet<string>(
            component.Members.Select(m => m.FilePath), StringComparer.Ordinal);
        var moduleNames = new HashSet<string>(
            component.Members.Select(m => m.Module.Name), StringComparer.Ordinal);
        return new Shard(scheduler, memberFiles, moduleNames);
    }

    /// <summary>
    /// Reuse a warm shard's <see cref="IncrementalDriver"/> to capture a
    /// mutation baseline when a single shard holds every module in
    /// <paramref name="runModuleNames"/>. Returns null if no single shard
    /// covers the scope (for example, a cross-shard host C# call).
    /// </summary>
    internal async Task<WarmMutationBaseline?> TryCaptureMutationBaselineAsync(
        IReadOnlySet<string> runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken = default)
    {
        VerificationScheduler? match = null;
        lock (_poolLock)
        {
            if (_disposed != 0) return null;
            foreach (var shard in _shards.Values)
            {
                if (shard.ModuleNames.IsSupersetOf(runModuleNames))
                {
                    match = shard.Scheduler;
                    break;
                }
            }
        }
        if (match is null) return null;
        try
        {
            return await match.CaptureMutationBaselineAsync(
                runModuleNames, configDirectory, cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Dispose superseded (already-unrouted) shards on a background task so the
    /// caller — an LSP edit/close handler — never waits on a scheduler's 5s
    /// drain cap. The schedulers are gone from the maps, so nothing routes to
    /// them; their Dispose cancels in-flight work, and the publish guard keyed
    /// on cancellation stops any stale rows. Faults during teardown are
    /// swallowed (the shard is already unrouted) so the fire-and-forget task
    /// never surfaces an unobserved exception.
    /// </summary>
    private void DisposeOffLock(List<VerificationScheduler> superseded)
    {
        if (superseded.Count == 0) return;
        foreach (var scheduler in superseded)
        {
            var task = Task.Run(async () =>
            {
                try { scheduler.Dispose(); }
                catch { /* teardown race on an already-unrouted shard; non-fatal */ }
                try { await scheduler.DisposalCompleted.ConfigureAwait(false); } catch { /* teardown faults remain non-fatal */ }
            });
            lock (_poolLock)
            {
                _pendingDisposals.RemoveAll(t => t.IsCompleted);
                _pendingDisposals.Add(task);
            }
        }
    }

    private static string ComponentKey(ImportGraphPartitioner.Component component) =>
        component.Members[0].FilePath;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        List<VerificationScheduler> schedulers;
        Task[] pending;
        lock (_poolLock)
        {
            schedulers = _shards.Values.Select(s => s.Scheduler).Concat(_retiring).Distinct().ToList();
            _retiring.Clear();
            _shards.Clear();
            _fileToShard.Clear();
            pending = _pendingDisposals.ToArray();
            _pendingDisposals.Clear();
        }

        foreach (var scheduler in schedulers)
        {
            try { scheduler.Dispose(); }
            catch { /* shutdown teardown race; non-fatal */ }
        }

        // Drain background disposals before disposing the shared semaphore their
        // cancelled cycles may still be releasing as they unwind.
        if (pending.Length > 0)
        {
#pragma warning disable VSTHRD002 // synchronous drain in Dispose; no async Dispose
            try { Task.WaitAll(pending, TimeSpan.FromSeconds(5)); }
            catch { /* faults/cancellation during shutdown are expected */ }
#pragma warning restore VSTHRD002
        }

        var drained = Task.WhenAll(pending.Concat(schedulers.Select(s => s.DisposalCompleted)));
        if (drained.IsCompleted) _smtPool.Dispose();
        else _ = drained.ContinueWith(_ => _smtPool.Dispose(), CancellationToken.None,
            TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private sealed record Shard(
        VerificationScheduler Scheduler,
        HashSet<string> MemberFiles,
        HashSet<string> ModuleNames);
}
