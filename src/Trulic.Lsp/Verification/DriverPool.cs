using System.Diagnostics.CodeAnalysis;
using Trulic.Compiler.Ast;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Lsp.Verification;

internal sealed class DriverPool : IDisposable
{
    private readonly string? _cacheRoot;
    private readonly bool _collectProofEvidence;
    private readonly Action<LiveDecoration> _publishDecoration;
    private readonly Action<VerificationResult> _publishResult;
    private readonly Action<IReadOnlyList<LiveDecoration>>? _publishDecorations;
    private readonly Action<IReadOnlyList<VerificationResult>>? _publishResults;
    private readonly Action<VerificationResult>? _withdrawStoppedProof;
    private readonly Action<IReadOnlyCollection<string>, IReadOnlyList<CompilerDiagnostic>> _publishRunDiagnostics;
    private readonly Action<IReadOnlyList<DeadOutcomeReport>> _publishDeadOutcomes;
    private readonly Action<DriverRun> _publishCoverage;
    private readonly Func<IReadOnlyList<(string FilePath, ModuleDecl Module)>, IIncrementalDriver> _driverFactory;

    private readonly object _poolLock = new();

    private readonly SemaphoreSlim _smtPool;

    private readonly Dictionary<string, Shard> _shards = new(StringComparer.Ordinal);
    // File path -> owning shard key, for O(1) routing of edits/removals.
    private readonly Dictionary<string, string> _fileToShard = new(StringComparer.Ordinal);
    private readonly List<Task> _pendingDisposals = new();
    private readonly HashSet<VerificationScheduler> _retiring = [];
    private long _reconciledTopologyVersion = -1;
    private int _disposed;

    public long ReconciledTopologyVersion => Volatile.Read(ref _reconciledTopologyVersion);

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
        Action<IReadOnlyCollection<string>, IReadOnlyList<CompilerDiagnostic>> publishRunDiagnostics,
        Func<Trulic.Compiler.Config.TrulicProjectConfig?>? configuredSeverities,
        Func<IReadOnlyList<(string FilePath, ModuleDecl Module)>, IIncrementalDriver>? driverFactory = null,
        bool collectProofEvidence = false,
        Action<IReadOnlyList<DeadOutcomeReport>>? publishDeadOutcomes = null,
        Action<DriverRun>? publishCoverage = null,
        Action<VerificationResult>? withdrawStoppedProof = null,
        Action<IReadOnlyList<LiveDecoration>>? publishDecorations = null,
        Action<IReadOnlyList<VerificationResult>>? publishResults = null)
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
        _publishDecorations = publishDecorations;
        _publishResults = publishResults;
        _withdrawStoppedProof = withdrawStoppedProof;
        _publishRunDiagnostics = publishRunDiagnostics;
        _driverFactory = driverFactory ?? (modules => IncrementalDriver.Create(
            modules, cacheRoot: _cacheRoot, collectProofEvidence: _collectProofEvidence,
            configuredSeverities: configuredSeverities));
    }

    public IReadOnlyList<EntryDescriptor> CurrentEntries
    {
        get
        {
            lock (_poolLock)
                return _shards.Values.SelectMany(s => s.Scheduler.CurrentEntries).ToList();
        }
    }

    public IReadOnlyList<EntryDescriptor> CurrentEntriesForFile(string filePath)
    {
        lock (_poolLock)
        {
            if (_fileToShard.TryGetValue(filePath, out var shardKey)
                && _shards.TryGetValue(shardKey, out var shard))
                return shard.Scheduler.CurrentEntries;
            return Array.Empty<EntryDescriptor>();
        }
    }

    public IReadOnlyList<EntryDescriptor> CurrentEntriesForFiles(IEnumerable<string> filePaths)
    {
        lock (_poolLock)
        {
            Shard? first = null;
            HashSet<string>? seenKeys = null;
            List<EntryDescriptor>? combined = null;
            foreach (var filePath in filePaths)
            {
                if (!_fileToShard.TryGetValue(filePath, out var shardKey)
                    || !_shards.TryGetValue(shardKey, out var shard))
                    continue;
                if (first is null)
                {
                    first = shard;
                    seenKeys = new HashSet<string>(StringComparer.Ordinal) { shardKey };
                }
                else if (seenKeys!.Add(shardKey))
                {
                    combined ??= [.. first.Scheduler.CurrentEntries];
                    combined.AddRange(shard.Scheduler.CurrentEntries);
                }
            }
            if (combined is not null) return combined;
            return first is not null ? first.Scheduler.CurrentEntries : Array.Empty<EntryDescriptor>();
        }
    }

    public bool TryGetShardFiles(string filePath, out string[] memberFiles)
    {
        lock (_poolLock)
        {
            if (_fileToShard.TryGetValue(filePath, out var shardKey)
                && _shards.TryGetValue(shardKey, out var shard))
            {
                memberFiles = [.. shard.MemberFiles];
                return true;
            }
            memberFiles = [];
            return false;
        }
    }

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
        DisposeOffLock(superseded);
        return scheduler.ApplyEditAsync(editedFile, editedModule, cancellationToken);
    }

    public Task<IReadOnlyList<VerificationResult>> ApplyEditAsync(
        string editedFile,
        ModuleDecl editedModule,
        long topologyVersion,
        IReadOnlyList<(string FilePath, ModuleDecl Module)>? allModules,
        CancellationToken cancellationToken)
    {
        VerificationScheduler scheduler;
        List<VerificationScheduler> superseded;
        lock (_poolLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (allModules is not null && topologyVersion > _reconciledTopologyVersion)
            {
                superseded = Reconcile(allModules);
                Volatile.Write(ref _reconciledTopologyVersion, topologyVersion);
            }
            else if (!_fileToShard.TryGetValue(editedFile, out var existingKey)
                || !_shards.TryGetValue(existingKey, out _))
            {
                if (topologyVersion < _reconciledTopologyVersion)
                    return Task.FromResult<IReadOnlyList<VerificationResult>>(Array.Empty<VerificationResult>());
                if (allModules is null)
                    throw new InvalidOperationException($"No shard found for '{editedFile}' and no workspace snapshot was supplied.");
                superseded = Reconcile(allModules);
            }
            else
            {
                superseded = [];
            }
            scheduler = _shards[_fileToShard[editedFile]].Scheduler;
        }
        DisposeOffLock(superseded);
        return scheduler.ApplyEditAsync(editedFile, editedModule, cancellationToken);
    }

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

    internal Task ReverifyHostFilesAsync(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> allModules,
        IReadOnlyCollection<string> affectedExternUris,
        CancellationToken cancellationToken,
        long? topologyVersion = null)
    {
        List<Shard> affected;
        List<VerificationScheduler> superseded;
        lock (_poolLock)
        {
            if (_disposed != 0) return Task.CompletedTask;
            if (_fileToShard.Count == 0)
            {
                superseded = Reconcile(allModules);
                if (topologyVersion is { } version && version > _reconciledTopologyVersion)
                    Volatile.Write(ref _reconciledTopologyVersion, version);
            }
            else
            {
                superseded = [];
            }
            affected = [.. affectedExternUris
                .Where(_fileToShard.ContainsKey)
                .Select(uri => _fileToShard[uri])
                .Distinct(StringComparer.Ordinal)
                .Select(key => _shards[key])];
        }
        DisposeOffLock(superseded);
        return Task.WhenAll(affected.Select(shard => ReverifyHostShardAsync(shard, cancellationToken)));
    }

    private static async Task ReverifyHostShardAsync(Shard shard, CancellationToken cancellationToken)
    {
        try
        {
            await shard.Scheduler.ExecuteVerifyRowsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // The shard left the workspace or a source edit replaced it.
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The shard's disposal cancelled the run.
        }
    }

    public async Task RemoveModuleAsync(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> remainingModules,
        string removedFile,
        long? topologyVersion = null)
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
            if (topologyVersion is { } version && version <= _reconciledTopologyVersion)
                return;
            _fileToShard.Remove(removedFile);
            superseded = Reconcile(remainingModules);
            if (topologyVersion is { } nextVersion)
                Volatile.Write(ref _reconciledTopologyVersion, nextVersion);
        }
        DisposeOffLock(superseded);
    }

    private List<VerificationScheduler> Reconcile(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> allModules)
    {
        var superseded = new List<VerificationScheduler>();
        var components = ImportGraphPartitioner.Partition(allModules);
        var desired = new Dictionary<string, ImportGraphPartitioner.Component>(StringComparer.Ordinal);
        foreach (var component in components)
            desired[ComponentKey(component)] = component;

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
        var memberFiles = new HashSet<string>(
            component.Members.Select(m => m.FilePath), StringComparer.Ordinal);
        var moduleNames = new HashSet<string>(
            component.Members.Select(m => m.Module.Name), StringComparer.Ordinal);
        var initialImplPaths = component.Members.ToDictionary(
            m => m.FilePath, m => m.Module.ImplPaths, StringComparer.Ordinal);
        var scheduler = VerificationScheduler.Create(
            driver,
            publishDecoration: _publishDecoration,
            publishResult: _publishResult,
            publishRunDiagnostics: _publishRunDiagnostics,
            sharedWorkerPool: _smtPool,
            publishDeadOutcomes: reports => _publishDeadOutcomes(reports),
            publishCoverage: run => _publishCoverage(run),
            withdrawStoppedProof: _withdrawStoppedProof,
            shardFiles: memberFiles,
            initialImplPaths: initialImplPaths,
            publishDecorations: _publishDecorations,
            publishResults: _publishResults);
        return new Shard(scheduler, memberFiles, moduleNames);
    }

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
