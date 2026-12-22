using System.IO;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Coverage;
using Trulic.Verification.Mutation;
using Trulic.Compiler.Lowering;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using Trulic.Compiler.Syntax;

namespace Trulic.Lsp.Verification;

public sealed class LiveVerificationCoordinator : IDisposable
{
    private readonly ILiveDecorationPublisher _publisher;
    private readonly Action<string>? _onResultsChanged;
    private readonly int? _maxParallelSmt;
    private readonly string? _cacheRoot;
    private readonly bool _collectProofEvidence;
    private readonly Func<Trulic.Compiler.Config.TrulicProjectConfig?>? _configuredSeverities;
    private readonly DriverProjectRules? _projectRules;
    private readonly VerificationStateStore _store = new();
    private readonly object _gate = new();
    private DriverPool? _pool;
    private readonly HashSet<string> _failedExampleFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SourceModule> _modules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _filesByModuleName = new(StringComparer.Ordinal);
    private long _topologyVersion;
    private readonly Dictionary<string, Dictionary<string, LiveDecoration>> _decorationsByFile =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<CompilerDiagnostic>> _runDiagnosticsByFile =
        new(StringComparer.Ordinal);
    private readonly CallerContext _callerContext = new();
    private long _historyGeneration;
    private readonly Dictionary<string, long> _captureRequested = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SourceModule> _callerWorkspaceByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, DeadOutcomeReport>> _deadOutcomesByFile =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _deadOutcomeFilesByModule =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<OutcomeKey>> _claimOutcomes =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _claimKeysByModule =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, (ulong Hash, Dictionary<OutcomeKey, RowSuggestion.Suggested?> Rows)> _suggestions =
        new(StringComparer.Ordinal);
    private int _suggestionSolves;
    private sealed class ClosedRun(ulong hash)
    {
        internal ulong Hash { get; } = hash;
        internal CancellationTokenSource Cancellation { get; } = new();
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly Dictionary<string, ClosedRun> _closedRuns = new(StringComparer.Ordinal);
    private readonly HashSet<ClosedRun> _pendingClosedRuns = [];
    private List<SourceModule> _closedClosure = [];
    private IReadOnlyDictionary<string, ulong> _closedHashes = new Dictionary<string, ulong>();
    internal Func<IReadOnlyList<(string FilePath, SourceModule Module)>, IIncrementalDriver>? ClosedDriverFactory { get; set; }
    internal Action? BeforeCallerContextCommit { get; set; }
    internal Action<IReadOnlyList<SourceModule>>? BeforeOutcomeCoverage { get; set; }
    private int _disposed;

    internal Task WorkIdle
    {
        get
        {
            DriverPool? pool;
            Task closed;
            lock (_gate)
            {
                pool = _pool;
                closed = Task.WhenAll(_pendingClosedRuns.Select(run => run.Completion.Task));
            }
            return Task.WhenAll(closed, pool?.WorkIdle ?? Task.CompletedTask);
        }
    }

    internal Task ClosedRunsIdle
    {
        get { lock (_gate) return Task.WhenAll(_pendingClosedRuns.Select(r => r.Completion.Task)); }
    }

    internal int SuggestionSolves => Volatile.Read(ref _suggestionSolves);

    public LiveVerificationCoordinator(
        ILiveDecorationPublisher publisher,
        Func<Trulic.Compiler.Config.TrulicProjectConfig?>? configuredSeverities,
        int? maxParallelSmt = null,
        Action<string>? onResultsChanged = null,
        string? cacheRoot = null,
        bool collectProofEvidence = false,
        DriverProjectRules? projectRules = null)
    {
        _projectRules = projectRules;
        _publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
        _maxParallelSmt = maxParallelSmt;
        _onResultsChanged = onResultsChanged;
        _cacheRoot = cacheRoot;
        _collectProofEvidence = collectProofEvidence;
        _configuredSeverities = configuredSeverities;
    }

    public VerificationStateStore States => _store;

    public IReadOnlyList<CompilerDiagnostic> ExtraDiagnosticsForFile(
        string filePath, Func<IReadOnlyList<SourceModule>>? resolutionClosure = null)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        SourceModule? target;
        long generation;
        lock (_gate)
        {
            if (!_modules.TryGetValue(filePath, out target))
                return Array.Empty<CompilerDiagnostic>();
            generation = _historyGeneration;
        }
        var results = _store.SnapshotForFile(filePath);
        if (results.Count == 0) return Array.Empty<CompilerDiagnostic>();

        IReadOnlyList<SourceModule> supplied;
        if (resolutionClosure is not null)
        {
            supplied = resolutionClosure();
        }
        else
        {
            lock (_gate)
                supplied = _modules.Values.ToList();
        }

        var fullClosure = new List<SourceModule>(supplied.Count + 1) { target };
        foreach (var module in supplied)
        {
            if (!ReferenceEquals(module, target)
                && !string.Equals(module.Name, target.Name, StringComparison.Ordinal))
            {
                fullClosure.Add(module);
            }
        }
        HashSet<string>? workspaceModuleNames = resolutionClosure is not null
            ? fullClosure.Select(m => m.Name).ToHashSet(StringComparer.Ordinal)
            : null;
        var closure = ImportGraphPartitioner.ComponentOf(fullClosure, target);

        var diagnostics = OutcomeObligation(
            closure, filePath, resolutionClosure is not null, generation, workspaceModuleNames);

        var paths = closure.Select((_, i) => i == 0 ? filePath : string.Empty).ToList();
        diagnostics.AddRange(VerifyRunner.LandingRunFailures(
                results, results, Ast(closure), paths)
            .Select(found => found.Diagnostic));
        return diagnostics;
    }

    public void Initialize(IReadOnlyList<(string FilePath, SourceModule Module)> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        lock (_gate)
        {
            CancelClosedRunsLocked();
            _historyGeneration++;
            foreach (var (filePath, module) in modules)
            {
                if (_modules.TryGetValue(filePath, out var existing))
                    UntrackModuleLocked(filePath, existing);
                _modules[filePath] = module;
                TrackModuleLocked(filePath, module);
            }
            _topologyVersion++;
            EnsurePoolLocked();
        }
    }

    public Task OnDocumentChangedAsync(
        string filePath, SourceModule module, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(module);

        DriverPool pool;
        IReadOnlyList<(string, SourceModule)>? snapshot = null;
        long topologyVersion;
        lock (_gate)
        {
            var hadPrevious = _modules.TryGetValue(filePath, out var previousModule);
            if (hadPrevious && _deadOutcomeFilesByModule.Count != 0)
            {
                var component = OpenComponentForFileLocked(filePath);
                if (ComponentHasReportsLocked(component))
                    CaptureComponentCoverageLocked(component);
            }
            CancelClosedRunsLocked();
            _historyGeneration++;
            if (hadPrevious)
                UntrackModuleLocked(filePath, previousModule!);
            _modules[filePath] = module;
            TrackModuleLocked(filePath, module);
            if (!hadPrevious || !SameTopology(previousModule!, module))
                _topologyVersion++;
            topologyVersion = _topologyVersion;
            pool = EnsurePoolLocked();
            if (pool.ReconciledTopologyVersion != topologyVersion)
                snapshot = _modules.Select(kv => (kv.Key, kv.Value)).ToList();
        }

        return RunAndPublishAsync(pool, snapshot, topologyVersion, filePath, module, cancellationToken);
    }

    public async Task InvalidateFileAsync(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        DriverPool? pool;
        IReadOnlyList<(string, SourceModule)> remaining;
        long topologyVersion;
        lock (_gate)
        {
            _historyGeneration++;
            _store.RemoveFile(filePath);
            _decorationsByFile.Remove(filePath);
            _runDiagnosticsByFile.Remove(filePath);
            if (_deadOutcomesByFile.Remove(filePath, out var removedReports))
                RemoveDeadOutcomeIndexLocked(filePath, removedReports.Keys);
            CancelClosedRunsLocked();
            if (_modules.Remove(filePath, out var removed))
            {
                UntrackModuleLocked(filePath, removed);
                PruneSuggestionsLocked(removed.Name);
                _topologyVersion++;
            }
            topologyVersion = _topologyVersion;
            pool = _pool;
            remaining = _modules.Select(kv => (kv.Key, kv.Value)).ToList();
        }
        if (pool is not null)
            await pool.RemoveModuleAsync(remaining, filePath, topologyVersion).ConfigureAwait(false);
        PublishFile(filePath);
    }

    public async Task OnDocumentClosedAsync(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        DriverPool? pool;
        IReadOnlyList<(string, SourceModule)> remaining;
        bool hadDecorations;
        long topologyVersion;
        lock (_gate)
        {
            if (!_modules.Remove(filePath, out var removed)) return;
            UntrackModuleLocked(filePath, removed);
            _topologyVersion++;
            topologyVersion = _topologyVersion;
            _historyGeneration++;
            PruneSuggestionsLocked(removed.Name);
            hadDecorations = _decorationsByFile.Remove(filePath);
            _runDiagnosticsByFile.Remove(filePath);
            pool = _pool;
            remaining = _modules.Select(kv => (kv.Key, kv.Value)).ToList();
        }
        if (pool is not null)
            await pool.RemoveModuleAsync(remaining, filePath, topologyVersion).ConfigureAwait(false);
        if (hadDecorations)
            PublishFile(filePath);
    }

    public async Task ReverifyAllAsync(CancellationToken cancellationToken = default)
    {
        DriverPool? pool;
        lock (_gate)
        {
            _historyGeneration++;
            pool = _pool;
        }
        if (pool is null) return;
        await pool.ExecuteAllAsync(cancellationToken).ConfigureAwait(false);
        List<string> running;
        lock (_gate)
        {
            running = [.. _decorationsByFile
                .Where(kv => _modules.ContainsKey(kv.Key) && kv.Value.Values.Any(d => d.State == LiveDecorationState.Running))
                .Select(kv => kv.Key)];
        }
        foreach (var filePath in running)
            PublishFile(filePath);
    }

    internal async Task ReverifyHostFilesAsync(
        IReadOnlyCollection<string> affectedExternUris, CancellationToken cancellationToken)
    {
        DriverPool? pool;
        List<(string, SourceModule)> snapshot;
        long topologyVersion;
        lock (_gate)
        {
            pool = _pool;
            topologyVersion = _topologyVersion;
            snapshot = _modules.Select(kv => (kv.Key, kv.Value)).ToList();
        }
        if (pool is null) return;
        await pool.ReverifyHostFilesAsync(snapshot, affectedExternUris, cancellationToken, topologyVersion).ConfigureAwait(false);
        List<string> running;
        lock (_gate)
        {
            running = [.. _decorationsByFile
                .Where(kv => _modules.ContainsKey(kv.Key) && kv.Value.Values.Any(d => d.State == LiveDecorationState.Running))
                .Select(kv => kv.Key)];
        }
        foreach (var filePath in running)
            PublishFile(filePath);
    }

    private async Task RunAndPublishAsync(
        DriverPool pool,
        IReadOnlyList<(string, SourceModule)>? snapshot,
        long topologyVersion,
        string filePath,
        SourceModule module,
        CancellationToken cancellationToken)
    {
        await pool.ApplyEditAsync(filePath, module, topologyVersion, snapshot, cancellationToken).ConfigureAwait(false);

        var currentEntries = pool.CurrentEntriesForFile(filePath);
        var liveNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in currentEntries)
            if (string.Equals(entry.SourceFile, filePath, StringComparison.Ordinal))
                liveNames.Add(entry.Name);

        bool resultsPruned;

        bool decorationsPruned;
        bool repositioned;
        bool runningPending;
        bool deadOutcomesPruned;
        lock (_gate)
        {
            _historyGeneration++;
            liveNames.UnionWith(CurrentDeadOutcomesLocked(filePath, currentEntries)
                .SelectMany(report => report.OperationalLosses).Select(result => result.EntryName));
            resultsPruned = _store.RetainForFile(filePath, liveNames);
            decorationsPruned = PruneDecorationsLocked(filePath, liveNames);
            repositioned = RepositionDecorationsLocked(filePath, currentEntries);
            runningPending = _decorationsByFile.TryGetValue(filePath, out var map)
                && map.Values.Any(d => d.State == LiveDecorationState.Running);
            deadOutcomesPruned = PruneDeadOutcomesLocked(filePath, currentEntries);
        }

        if (resultsPruned || decorationsPruned || repositioned || runningPending || deadOutcomesPruned)
            PublishFile(filePath);
    }

    private bool PruneDeadOutcomesLocked(string filePath, IReadOnlyList<EntryDescriptor> currentEntries)
    {
        if (!_deadOutcomesByFile.TryGetValue(filePath, out var byTarget)) return false;
        var current = currentEntries
            .Where(e => e.Kind == EntryKind.DeadOutcomes && string.Equals(e.SourceFile, filePath, StringComparison.Ordinal))
            .Select(e => (e.Name, e.TargetFunction, e.LogicHash))
            .ToHashSet();
        var stale = byTarget
            .Where(kv => !current.Contains((kv.Value.EntryName, kv.Value.TargetFunction, kv.Value.LogicHash)))
            .Select(kv => kv.Key)
            .ToList();
        foreach (var target in stale)
            byTarget.Remove(target);
        if (byTarget.Count == 0)
            _deadOutcomesByFile.Remove(filePath);
        if (stale.Count > 0)
            RemoveDeadOutcomeIndexLocked(filePath, stale);
        return stale.Count > 0;
    }

    private bool RepositionDecorationsLocked(
        string filePath, IReadOnlyList<EntryDescriptor> currentEntries)
    {
        if (!_decorationsByFile.TryGetValue(filePath, out var map)) return false;
        var positions = currentEntries
            .Where(e => string.Equals(e.SourceFile, filePath, StringComparison.Ordinal))
            .GroupBy(e => e.Name, StringComparer.Ordinal).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => (group.Single().Line, group.Single().Column), StringComparer.Ordinal);

        var changed = false;
        foreach (var name in map.Keys.ToList())
        {
            if (!positions.TryGetValue(name, out var pos)) continue;
            var deco = map[name];
            if (deco.Line != pos.Line || deco.Column != pos.Column)
            {
                map[name] = deco with { Line = pos.Line, Column = pos.Column };
                changed = true;

                var result = _store.TryGet(filePath, name);
                if (result is not null && (result.Line != pos.Line || result.Column != pos.Column))
                    _store.Update(result with { Line = pos.Line, Column = pos.Column });
            }
        }
        return changed;
    }

    private void RecordDecoration(LiveDecoration decoration)
    {
        lock (_gate)
        {
            RecordDecorationLocked(decoration);
        }
    }

    private void RecordDecorations(IReadOnlyList<LiveDecoration> decorations)
    {
        lock (_gate)
        {
            foreach (var decoration in decorations)
                RecordDecorationLocked(decoration);
        }
    }

    private void RecordDecorationLocked(LiveDecoration decoration)
    {
        if (!_modules.ContainsKey(decoration.SourceFile)) return;
        if (!_decorationsByFile.TryGetValue(decoration.SourceFile, out var map))
            _decorationsByFile[decoration.SourceFile] = map = new(StringComparer.Ordinal);
        map[decoration.EntryName] = decoration;
    }

    private void OnResult(VerificationResult result)
    {
        bool tracked;
        lock (_gate)
        {
            _historyGeneration++;
            _store.Update(result);
            tracked = _modules.ContainsKey(result.SourceFile);
        }
        if (tracked)
            PublishFile(result.SourceFile);
    }

    private void OnResults(IReadOnlyList<VerificationResult> results)
    {
        var trackedFiles = new HashSet<string>(StringComparer.Ordinal);
        lock (_gate)
        {
            _historyGeneration++;
            foreach (var result in results)
            {
                _store.Update(result);
                if (_modules.ContainsKey(result.SourceFile))
                    trackedFiles.Add(result.SourceFile);
            }
        }
        foreach (var file in trackedFiles)
            PublishFile(file);
    }

    private void WithdrawStoppedProof(VerificationResult stopped)
    {
        var file = stopped.SourceFile;
        bool tracked;
        lock (_gate)
        {
            var current = _store.TryGet(file, stopped.EntryName);
            if (current is null || current with { Line = stopped.Line, Column = stopped.Column } != stopped)
                return;
            _store.Remove(file, stopped.EntryName);
            _historyGeneration++;
            if (_decorationsByFile.TryGetValue(file, out var map)
                && map.TryGetValue(stopped.EntryName, out var decoration)
                && decoration.State == LiveDecorationState.Unverified)
                map.Remove(stopped.EntryName);
            tracked = _modules.ContainsKey(file);
        }
        if (tracked)
            PublishFile(file);
    }

    private void PublishFile(string filePath)
    {
        IReadOnlyList<LiveDecoration> rows;
        string[] refresh = [];
        lock (_gate)
        {
            rows = _decorationsByFile.TryGetValue(filePath, out var map)
                ? map.Values.ToList()
                : Array.Empty<LiveDecoration>();
            var hadFailures = _failedExampleFiles.Count != 0;
            if (rows.Any(r => r.State == LiveDecorationState.Failed
                && _store.TryGet(filePath, r.EntryName) is { } result && RowOutcomes.Ran(result)))
                _failedExampleFiles.Add(filePath);
            else
                _failedExampleFiles.Remove(filePath);
            if (hadFailures != (_failedExampleFiles.Count != 0))
                refresh = [.. _deadOutcomesByFile.Keys.Where(file => file != filePath && _modules.ContainsKey(file))];
        }
        _publisher.Publish(new LiveDecorationsParams(filePath, rows));
        _onResultsChanged?.Invoke(filePath);
        foreach (var file in refresh)
            _onResultsChanged?.Invoke(file);
    }

    private bool PruneDecorationsLocked(string filePath, HashSet<string> liveNames)
    {
        if (!_decorationsByFile.TryGetValue(filePath, out var map)) return false;
        var stale = map.Keys
            .Where(name => !liveNames.Contains(name))
            .ToList();
        foreach (var name in stale)
            map.Remove(name);
        return stale.Count > 0;
    }

    private DriverPool EnsurePoolLocked()
    {
        _pool ??= new DriverPool(
            _maxParallelSmt,
            _cacheRoot,
            publishDecoration: RecordDecoration,
            publishResult: OnResult,
            publishRunDiagnostics: OnRunDiagnostics,
            collectProofEvidence: _collectProofEvidence,
            publishDeadOutcomes: OnDeadOutcomes,
            publishCoverage: OnCoverage,
            configuredSeverities: _configuredSeverities,
            withdrawStoppedProof: WithdrawStoppedProof,
            publishDecorations: RecordDecorations,
            publishResults: OnResults,
            projectRules: _projectRules);
        return _pool;
    }

    private void OnCoverage(DriverRun run)
    {
        var refreshed = run.StoppedBy is null && run.BranchTables.Count > 0
            ? RowOutcomes.Of(run.Results, run.BranchTables)
            : [];
        DriverPool? pool = null;
        if (refreshed.Count > 0)
            lock (_gate) pool = _pool;
        Dictionary<(string EntryName, string TargetFunction), ulong>? currentDeadHashes = null;
        if (refreshed.Count > 0 && pool is not null)
        {
            var refreshedFiles = refreshed
                .Select(row => row.Row.SourceFile)
                .Distinct(StringComparer.Ordinal);
            currentDeadHashes = new Dictionary<(string, string), ulong>();
            foreach (var entry in pool.CurrentEntriesForFiles(refreshedFiles))
                if (entry.Kind == EntryKind.DeadOutcomes)
                    currentDeadHashes[(entry.Name, entry.TargetFunction)] = entry.LogicHash;
        }
        var affectedFiles = new HashSet<string>(StringComparer.Ordinal);
        List<OpenComponent> affectedComponents = [];
        long generation = 0;
        lock (_gate)
        {
            _historyGeneration++;
            foreach (var result in run.Results.Where(VerificationStatePolicy.IsForall))
                RemoveClaimOutcomeLocked(VerifyRun.ClaimKey(result.TargetFunction, result.EntryName), result.TargetFunction);
            foreach (var (key, reached) in run.ClaimOutcomes)
                SetClaimOutcomeLocked(key, reached);

            if (refreshed.Count > 0 && currentDeadHashes is not null && _deadOutcomesByFile.Count > 0)
            {
                var byTarget = refreshed
                    .GroupBy(row => row.Row.TargetFunction, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
                var credited = new HashSet<string>(StringComparer.Ordinal);
                var candidateFiles = new HashSet<string>(StringComparer.Ordinal);
                foreach (var target in byTarget.Keys)
                {
                    if (DeclaringModuleOf(target) is { } mod
                        && _deadOutcomeFilesByModule.TryGetValue(mod, out var modFiles))
                        candidateFiles.UnionWith(modFiles);
                }

                foreach (var file in candidateFiles)
                {
                    if (!_deadOutcomesByFile.TryGetValue(file, out var reports)) continue;
                    foreach (var (target, existing) in reports.ToList())
                    {
                        if (!byTarget.TryGetValue(target, out var updatedRows)) continue;
                        if (!currentDeadHashes.TryGetValue((existing.EntryName, existing.TargetFunction), out var currentHash)
                            || currentHash != existing.LogicHash)
                            continue;
                        credited.UnionWith(Ran(existing));
                        var replacement = existing with
                        {
                            Rows = MergeRowOutcomes(existing.Rows, updatedRows),
                            Sites = run.BranchTables,
                        };
                        credited.UnionWith(Ran(replacement));
                        reports[target] = replacement;
                        if (_modules.ContainsKey(file))
                            affectedFiles.Add(file);
                    }
                }

                AddCreditedOpenFilesLocked(credited, affectedFiles);
            }

            if (affectedFiles.Count > 0)
            {
                generation = _historyGeneration;
                affectedComponents = RequestCapturesLocked(affectedFiles);
            }
        }
        if (affectedFiles.Count > 0)
        {
            CaptureCurrentComponentCoverage(affectedComponents, generation);
            foreach (var file in affectedFiles)
                _onResultsChanged?.Invoke(file);
        }
    }

    private static List<RowOutcomes> MergeRowOutcomes(
        IReadOnlyList<RowOutcomes> existing, List<RowOutcomes> updated)
    {
        var byKey = new Dictionary<(string SourceFile, string EntryName), RowOutcomes>();
        foreach (var row in updated)
            byKey[(row.Row.SourceFile, row.Row.EntryName)] = row;

        var merged = new List<RowOutcomes>(Math.Max(existing.Count, updated.Count));
        var emitted = new HashSet<(string SourceFile, string EntryName)>();
        foreach (var row in existing)
        {
            var key = (row.Row.SourceFile, row.Row.EntryName);
            if (byKey.TryGetValue(key, out var fresh))
            {
                merged.Add(fresh);
                emitted.Add(key);
            }
            else
            {
                merged.Add(row);
            }
        }
        foreach (var row in updated)
        {
            var key = (row.Row.SourceFile, row.Row.EntryName);
            if (emitted.Add(key))
                merged.Add(row);
        }
        return merged;
    }

    private const int CallersCachePerHead = 4;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ParsedModule, List<CallersCacheEntry>> CallersCache = new();
    private sealed record CallersCacheEntry(ParsedModule[] Modules, Dictionary<string, HashSet<string>> Callers);

    private static bool SameModules(ParsedModule[] a, List<ParsedModule> b)
    {
        if (a.Length != b.Count) return false;
        for (var i = 0; i < a.Length; i++)
            if (!ReferenceEquals(a[i], b[i]))
                return false;
        return true;
    }

    private static bool AnyTransitionsIn(List<ParsedModule> closure)
    {
        for (var i = 0; i < closure.Count; i++)
        {
            if (VariantDomains.TryModuleSyntax(closure[i]) is not { } syntax) continue;
            var decls = syntax.Declarations;
            for (var j = 0; j < decls.Count; j++)
                if (TransitionOwnership.BlockOf(decls[j]) is not null)
                    return true;
        }
        return false;
    }

    private static Dictionary<string, HashSet<string>> CallersOf(List<ParsedModule> closure)
    {
        if (closure.Count == 0) return new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var head = closure[0];
        if (CallersCache.TryGetValue(head, out var existing))
        {
            lock (existing)
            {
                for (var i = 0; i < existing.Count; i++)
                    if (SameModules(existing[i].Modules, closure))
                        return existing[i].Callers;
            }
        }

        var bodied = closure
            .SelectMany(m => CheckOwners.Of(m)
                .Where(owner => owner.Evaluates)
                .Select(owner => owner.Target))
            .ToHashSet(StringComparer.Ordinal);
        var edges = CallGraph.Build(closure).Edges;
        // Transition rows also reach functions referenced by guards and updates.
        var starts = bodied.ToDictionary(caller => caller, caller => (IEnumerable<string>)[caller], StringComparer.Ordinal);
        if (AnyTransitionsIn(closure))
        {
            var boundModules = HirBinder.Bind(closure);
            foreach (var module in boundModules)
            {
                var analysis = module.Analysis;
                foreach (var (name, block, _) in IncrementalDriver.TransitionRowOwners(module))
                {
                    var references = LogicHasher.BoundReferences(block, analysis);
                    var key = $"{module.Name}.{name}";
                    IEnumerable<string> names = [.. references.Where(bodied.Contains)];
                    starts[key] = starts.TryGetValue(key, out var function) ? [.. function, .. names] : names;
                }
            }
        }
        var callers = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (caller, from) in starts)
        {
            // Everything the caller reaches, by a walk of the call edges.
            var reached = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            foreach (var start in from)
            {
                if (start != caller) reached.Add(start);
                pending.Push(start);
            }
            while (pending.Count > 0)
                foreach (var callee in edges.GetValueOrDefault(pending.Pop()) ?? [])
                    if (reached.Add(callee)) pending.Push(callee);
            foreach (var reachedNode in reached)
            {
                var callee = reachedNode;
                if (callee == caller) continue;
                if (!callers.TryGetValue(callee, out var of))
                    callers[callee] = of = new HashSet<string>(StringComparer.Ordinal);
                of.Add(caller);
            }
        }

        var snapshot = closure.ToArray();
        var list = CallersCache.GetValue(head, static _ => []);
        lock (list)
        {
            for (var i = 0; i < list.Count; i++)
                if (SameModules(list[i].Modules, closure))
                    return list[i].Callers;
            list.Insert(0, new CallersCacheEntry(snapshot, callers));
            if (list.Count > CallersCachePerHead)
                list.RemoveRange(CallersCachePerHead, list.Count - CallersCachePerHead);
        }
        return callers;
    }

    private (IReadOnlyList<FunctionCoverage> Coverage, Dictionary<string, ulong> Hashes)? CurrentOutcomeCoverage(
        List<SourceModule> closure,
        List<string> closurePaths,
        bool allModules,
        bool completePopulation = false,
        long? requestGeneration = null,
        HashSet<string>? workspaceModuleNames = null)
    {
        if (closure.Count == 0) return null;
        var componentModuleNames = new HashSet<string>(closure.Count, StringComparer.Ordinal);
        foreach (var m in closure)
            componentModuleNames.Add(m.Name);

        DriverPool? pool;
        List<DeadOutcomeReport> reports;
        Dictionary<string, IReadOnlyList<OutcomeKey>> claimOutcomes;
        List<string> openFilesForEntries;
        long generation;
        lock (_gate)
        {
            if (_disposed != 0 || requestGeneration is { } requested && requested != _historyGeneration)
                return null;
            if (!ClosureMatchesOpenComponentLocked(closure, closurePaths, componentModuleNames))
                return null;
            if (completePopulation)
            {
                var changed = false;
                foreach (var m in closure)
                {
                    if (!_callerWorkspaceByName.TryGetValue(m.Name, out var prev) || !ReferenceEquals(prev, m))
                    {
                        _callerWorkspaceByName[m.Name] = m;
                        changed = true;
                    }
                }
                if (workspaceModuleNames is not null)
                {
                    foreach (var known in _callerWorkspaceByName.Keys.Where(name => !workspaceModuleNames.Contains(name)).ToList())
                    {
                        _callerWorkspaceByName.Remove(known);
                        changed = true;
                    }
                }
                if (changed)
                    _historyGeneration++;
            }
            generation = _historyGeneration;
            pool = _pool;
            if (pool is null) return null;
            reports = CollectReportsForModulesLocked(componentModuleNames);
            if (reports.Count == 0) return null;
            claimOutcomes = CollectClaimOutcomesForModulesLocked(componentModuleNames);
            openFilesForEntries = CollectOpenFilesForModulesLocked(componentModuleNames);
        }

        var entries = pool.CurrentEntriesForFiles(openFilesForEntries);
        BeforeOutcomeCoverage?.Invoke(closure);
        var modules = Ast(closure);
        var deadHashes = IncrementalDriver.DeadOutcomeHashes(modules);
        var current = new Dictionary<string, DeadOutcomeReport>(StringComparer.Ordinal);
        foreach (var report in reports)
            if (deadHashes.TryGetValue(report.TargetFunction, out var hash) && hash == report.LogicHash)
                current[report.TargetFunction] = report;
        if (completePopulation)
            lock (_gate)
                if (_historyGeneration == generation)
                    RunClosedAgain(closure, [.. reports.Where(r => !current.ContainsKey(r.TargetFunction))], deadHashes);

        var judged = new HashSet<string>(StringComparer.Ordinal);
        var claims = new List<ClaimCredit>();
        var boundModules = HirBinder.Bind(modules);
        var targetCount = allModules ? boundModules.Count : 1;
        for (var idx = 0; idx < targetCount; idx++)
        {
            var module = boundModules[idx];
            foreach (var fn in BoundCheckOwner.Of(module))
            {
                var target = fn.Target;
                if (!fn.Evaluates || !current.TryGetValue(target, out var own)
                    || own.FunctionFingerprint != DeadOutcomeRule.Fingerprint(fn.AsBoundFunction()))
                    continue;
                var answered = true;
                var credits = new List<ClaimCredit>();
                foreach (var entry in entries)
                {
                    if (entry.Kind != EntryKind.Forall || !string.Equals(entry.TargetFunction, target, StringComparison.Ordinal))
                        continue;
                    var result = _store.TryGet(entry.SourceFile, entry.Name);
                    if (result is null) { answered = false; break; }
                    if (result.State != VerificationState.Verified) continue;
                    var reached = claimOutcomes.GetValueOrDefault(VerifyRun.ClaimKey(target, entry.Name));
                    credits.Add(new ClaimCredit(target, reached?.ToHashSet(),
                        Sampled: !VerificationStatePolicy.IsProven(result)) { Name = result.EntryName, ClaimTarget = result.TargetFunction });
                }
                if (!answered) continue;
                judged.Add(target);
                claims.AddRange(credits);
            }
            foreach (var (name, _, _) in IncrementalDriver.TransitionRowOwners(module))
            {
                var host = module.Name + "." + name;
                if (!current.ContainsKey(host)) continue;
                var answered = true;
                var results = new List<VerificationResult>();
                foreach (var entry in entries.Where(entry => entry.Kind == EntryKind.Forall && entry.TargetFunction == host))
                {
                    var result = _store.TryGet(entry.SourceFile, entry.Name);
                    if (result is null) { answered = false; break; }
                    results.Add(result);
                }
                if (!answered) continue;
                judged.Add(host);
                claims.AddRange(TrulicCoverage.ClaimCredits(new VerifyRun([], results)
                {
                    Modules = modules, ClaimOutcomes = claimOutcomes, BranchTables = current[host].Sites,
                }));
            }
        }
        if (judged.Count == 0) return null;

        var callers = CallersOf(modules);
        foreach (var target in judged.ToList())
            if (callers.GetValueOrDefault(target) is { } of && of.Any(caller => !current.ContainsKey(caller)))
                judged.Remove(target);
        if (judged.Count == 0) return null;

        var allTransitionTargets = TransitionOwners.TargetsByModule(modules).ToList();
        var hosts = allTransitionTargets.GroupBy(owner => owner.Target, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Host, StringComparer.Ordinal);
        var rows = new List<RowOutcomes>();
        foreach (var report in current.Values)
        {
            foreach (var row in report.Rows)
            {
                foreach (var target in row.Taken.Keys)
                {
                    var host = hosts.GetValueOrDefault(target, target);
                    if (judged.Contains(host)
                        && !SameDecisions(report.Sites.GetValueOrDefault(target), current[host].Sites.GetValueOrDefault(target)))
                        judged.Remove(host);
                }
                rows.Add(row);
            }
        }
        if (judged.Count == 0) return null;

        var transitionOwnersByHost = allTransitionTargets
            .Where(owner => owner.ModuleIndex < targetCount)
            .ToLookup(owner => owner.Host, owner => owner.Target, StringComparer.Ordinal);
        var sites = new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);
        var dead = new Dictionary<string, IReadOnlySet<OutcomeKey>>(StringComparer.Ordinal);
        var hashes = judged.ToDictionary(target => target, target => current[target].LogicHash, StringComparer.Ordinal);
        foreach (var target in judged)
        {
            sites[target] = current[target].Sites.GetValueOrDefault(target) ?? [];
            dead[target] = current[target].Dead;
            foreach (var ownerTarget in transitionOwnersByHost[target])
            {
                sites[ownerTarget] = current[target].Sites.GetValueOrDefault(ownerTarget) ?? [];
                dead[ownerTarget] = current[target].OwnerDead.GetValueOrDefault(ownerTarget) ?? new HashSet<OutcomeKey>();
                hashes[ownerTarget] = current[target].LogicHash;
            }
        }
        var coverage = TrulicCoverage.ComputeForPrefix(modules, closurePaths, rows, sites, targetCount, claims, dead)
            .Where(f => hashes.ContainsKey(f.Target))
            .ToList();
        BeforeCallerContextCommit?.Invoke();
        lock (_gate)
        {
            if (_disposed != 0 || generation != _historyGeneration
                || !entries.SequenceEqual(pool.CurrentEntriesForFiles(openFilesForEntries)))
                return null;
            _callerContext.Update(modules, coverage, completePopulation, deadHashes, hosts, workspaceModuleNames);
        }
        return (coverage, hashes);
    }

    private List<CompilerDiagnostic> OutcomeObligation(List<SourceModule> closure, string filePath,
        bool completePopulation, long requestGeneration, HashSet<string>? workspaceModuleNames)
    {
        var paths = closure.Select((_, i) => i == 0 ? filePath : string.Empty).ToList();
        if (CurrentOutcomeCoverage(closure, paths, allModules: false, completePopulation, requestGeneration, workspaceModuleNames) is not { } current)
            return [];
        var modules = Ast(closure);
        bool suggest;
        lock (_gate) suggest = _failedExampleFiles.Count == 0;
        return [.. OutcomeObligationRule.Check(modules, current.Coverage, suggest: suggest,
                rows: asked => SuggestedRows(modules, asked, current.Hashes), config: _configuredSeverities?.Invoke(), callerContext: _callerContext)
            .Select(f => f.Diagnostic.SuggestedRow is { } row && current.Hashes.TryGetValue(f.Target, out var hash)
                ? f.Diagnostic with { SuggestedRow = row with { Hash = hash } }
                : f.Diagnostic)];
    }

    internal IReadOnlyDictionary<string, FunctionObligations> MeasuredObligationsForFile(
        string filePath, SourceModule expected, Func<IReadOnlyList<SourceModule>> resolutionClosure)
    {
        long generation;
        lock (_gate)
        {
            if (!_modules.TryGetValue(filePath, out var target) || !ReferenceEquals(target, expected)) return new Dictionary<string, FunctionObligations>();
            generation = _historyGeneration;
        }
        if (_store.SnapshotForFile(filePath).Count == 0) return new Dictionary<string, FunctionObligations>();
        var fullClosure = new List<SourceModule> { expected };
        fullClosure.AddRange(resolutionClosure().Where(m => m.Name != expected.Name));
        var workspaceModuleNames = fullClosure.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var closure = ImportGraphPartitioner.ComponentOf(fullClosure, expected);
        var paths = closure.Select((_, i) => i == 0 ? filePath : string.Empty).ToList();
        return CurrentOutcomeCoverage(closure, paths, allModules: false, completePopulation: true, generation, workspaceModuleNames) is { } current
            ? OutcomeObligationRule.PrivateRejectionObligations(Ast(closure), current.Coverage, _configuredSeverities?.Invoke())
            : new Dictionary<string, FunctionObligations>();
    }

    private void RunClosedAgain(
        List<SourceModule> closure, List<DeadOutcomeReport> stale, IReadOnlyDictionary<string, ulong> hashes)
    {
        lock (_gate)
        {
            if (_disposed != 0) return;
            _closedClosure = closure;
            _closedHashes = hashes;
            foreach (var (target, active) in _closedRuns.ToArray())
                if (!hashes.TryGetValue(target, out var hash) || hash != active.Hash)
                {
                    active.Cancellation.Cancel();
                    _closedRuns.Remove(target);
                }
            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var report in stale)
            {
                var sourceTarget = CheckOwners.DeclarationTarget(report.TargetFunction);
                var dot = sourceTarget.LastIndexOf('.');
                if (dot > 0) paths.TryAdd(sourceTarget[..dot], report.SourceFile);
            }
            foreach (var (file, module) in _modules) paths[module.Name] = file;
            var modules = closure.Select((m, i) => (paths.GetValueOrDefault(m.Name) ?? $"closure-{i}.trulic", m)).ToList();
            foreach (var report in stale)
            {
                if (_modules.ContainsKey(report.SourceFile)
                    || !hashes.TryGetValue(report.TargetFunction, out var hash)
                    || _closedRuns.ContainsKey(report.TargetFunction)) continue;
                var active = new ClosedRun(hash);
                _closedRuns[report.TargetFunction] = active;
                _pendingClosedRuns.Add(active);
                _ = Task.Run(() => ExecuteClosed(modules, report, active));
            }
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The using declaration disposes the injected or default driver after execution.")]
    private void ExecuteClosed(List<(string, SourceModule)> modules, DeadOutcomeReport requested, ClosedRun active)
    {
        try
        {
            var token = active.Cancellation.Token;
            token.ThrowIfCancellationRequested();
            using var driver = ClosedDriverFactory?.Invoke(modules) ?? IncrementalDriver.Create(
                modules, cacheRoot: _cacheRoot, configuredSeverities: _configuredSeverities, projectRules: _projectRules);
            token.ThrowIfCancellationRequested();
            var entries = driver.ListEntries().Where(e => e.Kind == EntryKind.DeadOutcomes
                && e.TargetFunction == requested.TargetFunction && e.LogicHash == active.Hash
                && e.SourceFile == requested.SourceFile).ToList();
            if (entries.Count == 0) return;
            var run = driver.ExecuteEntries(entries, token);
            RecordDeadOutcomes(run.DeadOutcomes.Where(r => r.TargetFunction == requested.TargetFunction).ToList(),
                open: false, owner: active);
        }
        catch (OperationCanceledException) { }
#pragma warning disable CA1031 // Failed background refreshes remain eligible on the next diagnostics request.
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning(
                $"Trulic LSP closed-file dead-outcome refresh failed for {requested.TargetFunction}: {ex}");
        }
#pragma warning restore CA1031
        finally
        {
            lock (_gate)
            {
                if (_closedRuns.GetValueOrDefault(requested.TargetFunction) == active)
                    _closedRuns.Remove(requested.TargetFunction);
                active.Cancellation.Dispose();
                _pendingClosedRuns.Remove(active);
                active.Completion.TrySetResult();
            }
        }
    }

    private void CancelClosedRunsLocked()
    {
        foreach (var active in _closedRuns.Values) active.Cancellation.Cancel();
        _closedRuns.Clear();
        _closedClosure = [];
        _closedHashes = new Dictionary<string, ulong>();
    }

    private void PruneSuggestionsLocked(string moduleName)
    {
        var prefix = moduleName + ".";
        var checkPrefix = "check:" + moduleName + ".";
        foreach (var target in _suggestions.Keys.Where(k =>
                     k.StartsWith(prefix, StringComparison.Ordinal)
                     || k.StartsWith(checkPrefix, StringComparison.Ordinal)).ToList())
            _suggestions.Remove(target);
    }

    private RowSuggestion.RowBatch SuggestedRows(
        IReadOnlyList<ParsedModule> closure,
        IReadOnlyDictionary<string, IReadOnlyList<OutcomeKey>> asked,
        Dictionary<string, ulong> hashes)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return new RowSuggestion.RowBatch(new Dictionary<(string, OutcomeKey), RowSuggestion.Suggested>());
        var found = new Dictionary<(string Target, OutcomeKey Key), RowSuggestion.Suggested>();
        var missing = new Dictionary<string, IReadOnlyList<OutcomeKey>>(StringComparer.Ordinal);
        lock (_gate)
        {
            foreach (var (target, keys) in asked)
            {
                var known = _suggestions.TryGetValue(target, out var memo) && memo.Hash == hashes[target] ? memo.Rows : null;
                var unknown = new List<OutcomeKey>();
                foreach (var key in keys)
                {
                    if (known is null || !known.TryGetValue(key, out var row)) unknown.Add(key);
                    else if (row is not null) found[(target, key)] = row;
                }
                if (unknown.Count > 0) missing[target] = unknown;
            }
        }
        if (missing.Count == 0) return new RowSuggestion.RowBatch(found);
        Interlocked.Increment(ref _suggestionSolves);
        var solved = RowSuggestion.Rows(closure, missing);
        lock (_gate)
        {
            foreach (var (target, keys) in missing)
            {
                if (solved.OperationalLosses.ContainsKey(target)) continue;
                if (!_suggestions.TryGetValue(target, out var memo) || memo.Hash != hashes[target])
                    _suggestions[target] = memo = (hashes[target], new Dictionary<OutcomeKey, RowSuggestion.Suggested?>());
                foreach (var key in keys)
                {
                    var row = solved.GetValueOrDefault((target, key));
                    memo.Rows[key] = row;
                    if (row is not null) found[(target, key)] = row;
                }
            }
        }
        return new RowSuggestion.RowBatch(found, solved.OperationalLosses);
    }

    private static bool SameDecisions(IReadOnlyList<EmittedBranchSite>? a, IReadOnlyList<EmittedBranchSite>? b)
    {
        a ??= [];
        b ??= [];
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (a[i].Location != b[i].Location || a[i].Kind != b[i].Kind)
                return false;
        return true;
    }

    private void OnDeadOutcomes(IReadOnlyList<DeadOutcomeReport> reports) => RecordDeadOutcomes(reports, open: true);

    private void RecordDeadOutcomes(IReadOnlyList<DeadOutcomeReport> reports, bool open, ClosedRun? owner = null)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        List<OpenComponent> affectedComponents = [];
        long generation = 0;
        lock (_gate)
        {
            if (_disposed != 0) return;
            var credited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var report in reports)
            {
                if (_modules.ContainsKey(report.SourceFile) != open) continue;
                if (!open)
                {
                    if (owner is null || owner.Cancellation.IsCancellationRequested
                        || _closedRuns.GetValueOrDefault(report.TargetFunction) != owner) continue;
                    var currentModules = _closedClosure.ToDictionary(m => m.Name, StringComparer.Ordinal);
                    foreach (var name in currentModules.Keys.ToList())
                        if (_filesByModuleName.TryGetValue(name, out var openFiles))
                            foreach (var openFile in openFiles)
                                if (_modules.TryGetValue(openFile, out var openModule))
                                    currentModules[name] = openModule;
                    var currentHashes = IncrementalDriver.DeadOutcomeHashes(Ast(currentModules.Values));
                    if (!_closedHashes.TryGetValue(report.TargetFunction, out var expected)
                        || expected != report.LogicHash
                        || !currentHashes.TryGetValue(report.TargetFunction, out var hash)
                        || hash != report.LogicHash) continue;
                }
                if (!_deadOutcomesByFile.TryGetValue(report.SourceFile, out var byTarget))
                    _deadOutcomesByFile[report.SourceFile] = byTarget = new(StringComparer.Ordinal);
                if (byTarget.TryGetValue(report.TargetFunction, out var previous))
                    credited.UnionWith(Ran(previous));
                credited.UnionWith(Ran(report));
                _historyGeneration++;
                byTarget[report.TargetFunction] = report;
                AddDeadOutcomeIndexLocked(report.SourceFile, report.TargetFunction);
                if (open) files.Add(report.SourceFile);
            }
            AddCreditedOpenFilesLocked(credited, files);
            if (files.Count > 0)
            {
                generation = _historyGeneration;
                affectedComponents = RequestCapturesLocked(files);
            }
        }
        CaptureCurrentComponentCoverage(affectedComponents, generation);
        foreach (var file in files)
            _onResultsChanged?.Invoke(file);
    }

    private static IEnumerable<string> Ran(DeadOutcomeReport report) =>
        report.Rows.SelectMany(row => row.Taken.Keys.Concat((row.Row.Calls ?? []).Select(call => call.Function)));

    private List<DeadOutcomeReport> CurrentDeadOutcomes(string filePath)
    {
        DriverPool? pool;
        List<DeadOutcomeReport> reports;
        lock (_gate)
        {
            if (!_deadOutcomesByFile.TryGetValue(filePath, out var byTarget)) return [];
            reports = [.. byTarget.Values];
            pool = _pool;
        }
        if (pool is null) return [];
        return FilterDeadOutcomes(filePath, reports, pool.CurrentEntriesForFile(filePath));
    }

    private List<DeadOutcomeReport> CurrentDeadOutcomesLocked(
        string filePath, IReadOnlyList<EntryDescriptor> entries)
    {
        if (!_deadOutcomesByFile.TryGetValue(filePath, out var byTarget)) return [];
        return FilterDeadOutcomes(filePath, byTarget.Values, entries);
    }

    private static List<DeadOutcomeReport> FilterDeadOutcomes(
        string filePath,
        IEnumerable<DeadOutcomeReport> reports,
        IReadOnlyList<EntryDescriptor> entries)
    {
        var current = new Dictionary<(string, string), ulong>();
        foreach (var entry in entries)
            if (entry.Kind == EntryKind.DeadOutcomes && string.Equals(entry.SourceFile, filePath, StringComparison.Ordinal))
                current[(entry.Name, entry.TargetFunction)] = entry.LogicHash;
        return [.. reports.Where(r => current.TryGetValue((r.EntryName, r.TargetFunction), out var hash) && hash == r.LogicHash)];
    }

    private void TrackModuleLocked(string filePath, SourceModule module)
    {
        if (!_filesByModuleName.TryGetValue(module.Name, out var files))
            _filesByModuleName[module.Name] = files = new HashSet<string>(StringComparer.Ordinal);
        files.Add(filePath);
    }

    private void UntrackModuleLocked(string filePath, SourceModule module)
    {
        _captureRequested.Remove(filePath);
        if (_filesByModuleName.TryGetValue(module.Name, out var files))
        {
            files.Remove(filePath);
            if (files.Count == 0)
                _filesByModuleName.Remove(module.Name);
        }
    }

    private static bool SameTopology(SourceModule a, SourceModule b)
    {
        if (!string.Equals(a.Name, b.Name, StringComparison.Ordinal))
            return false;
        if (a.Imports.Count != b.Imports.Count)
            return false;
        for (var i = 0; i < a.Imports.Count; i++)
        {
            if (!string.Equals(a.Imports[i], b.Imports[i], StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static List<ParsedModule> Ast(IEnumerable<SourceModule> modules) => [.. modules.Select(m => m.Module)];

    private static string? DeclaringModuleOf(string targetFunction)
    {
        var decl = CheckOwners.DeclarationTarget(targetFunction);
        var dot = decl.LastIndexOf('.');
        return dot > 0 ? decl[..dot] : null;
    }

    private void AddDeadOutcomeIndexLocked(string filePath, string targetFunction)
    {
        if (DeclaringModuleOf(targetFunction) is not { } moduleName) return;
        if (!_deadOutcomeFilesByModule.TryGetValue(moduleName, out var files))
            _deadOutcomeFilesByModule[moduleName] = files = new HashSet<string>(StringComparer.Ordinal);
        files.Add(filePath);
    }

    private void RemoveDeadOutcomeIndexLocked(string filePath, IEnumerable<string> removedTargets)
    {
        var affectedModules = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in removedTargets)
            if (DeclaringModuleOf(target) is { } mod)
                affectedModules.Add(mod);
        if (affectedModules.Count == 0) return;

        var remainingModules = new HashSet<string>(StringComparer.Ordinal);
        if (_deadOutcomesByFile.TryGetValue(filePath, out var remaining))
            foreach (var target in remaining.Keys)
                if (DeclaringModuleOf(target) is { } mod)
                    remainingModules.Add(mod);

        foreach (var mod in affectedModules)
        {
            if (remainingModules.Contains(mod)) continue;
            if (_deadOutcomeFilesByModule.TryGetValue(mod, out var files))
            {
                files.Remove(filePath);
                if (files.Count == 0)
                    _deadOutcomeFilesByModule.Remove(mod);
            }
        }
    }

    private void SetClaimOutcomeLocked(string claimKey, IReadOnlyList<OutcomeKey> reached)
    {
        _claimOutcomes[claimKey] = reached;
        var sep = claimKey.IndexOf("::", StringComparison.Ordinal);
        var target = sep > 0 ? claimKey[..sep] : claimKey;
        if (DeclaringModuleOf(target) is not { } mod) return;
        if (!_claimKeysByModule.TryGetValue(mod, out var keys))
            _claimKeysByModule[mod] = keys = new HashSet<string>(StringComparer.Ordinal);
        keys.Add(claimKey);
    }

    private void RemoveClaimOutcomeLocked(string claimKey, string targetFunction)
    {
        if (!_claimOutcomes.Remove(claimKey)) return;
        if (DeclaringModuleOf(targetFunction) is { } mod
            && _claimKeysByModule.TryGetValue(mod, out var keys))
        {
            keys.Remove(claimKey);
            if (keys.Count == 0)
                _claimKeysByModule.Remove(mod);
        }
    }

    private void AddCreditedOpenFilesLocked(HashSet<string> credited, HashSet<string> destination)
    {
        foreach (var target in credited)
        {
            if (DeclaringModuleOf(target) is not { } mod
                || !_filesByModuleName.TryGetValue(mod, out var openFiles))
                continue;
            foreach (var file in openFiles)
            {
                if (_modules.TryGetValue(file, out var module)
                    && CheckOwners.Of(module.Module).Any(owner => string.Equals(owner.Target, target, StringComparison.Ordinal)))
                    destination.Add(file);
            }
        }
    }

    private List<(string FilePath, SourceModule Module)> OpenComponentForFileLocked(string filePath)
    {
        if (_pool is not null && _pool.ReconciledTopologyVersion == _topologyVersion
            && _pool.TryGetShardFiles(filePath, out var shardFiles))
        {
            var members = new List<(string FilePath, SourceModule Module)>(shardFiles.Length);
            foreach (var file in shardFiles)
                if (_modules.TryGetValue(file, out var module))
                    members.Add((file, module));
            return members;
        }
        return ImportGraphPartitioner.ComponentOf(_modules, [filePath]);
    }

    private List<(string FilePath, SourceModule Module)> OpenComponentForLocked(HashSet<string> seedFiles)
    {
        if (seedFiles.Count == 0) return [];
        if (_pool is not null && _pool.ReconciledTopologyVersion == _topologyVersion)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var members = new List<(string FilePath, SourceModule Module)>();
            var allFound = true;
            foreach (var seedFile in seedFiles)
            {
                if (!_pool.TryGetShardFiles(seedFile, out var shardFiles))
                {
                    allFound = false;
                    break;
                }
                foreach (var file in shardFiles)
                {
                    if (seen.Add(file) && _modules.TryGetValue(file, out var module))
                        members.Add((file, module));
                }
            }
            if (allFound)
                return members;
        }
        return ImportGraphPartitioner.ComponentOf(_modules, seedFiles);
    }

    private bool ComponentHasReportsLocked(List<(string FilePath, SourceModule Module)> component)
    {
        foreach (var (_, module) in component)
            if (_deadOutcomeFilesByModule.ContainsKey(module.Name))
                return true;
        return false;
    }

    private void CaptureComponentCoverageLocked(List<(string FilePath, SourceModule Module)> component)
    {
        if (component.Count == 0) return;
        CaptureComponentCoverage(component, requestGeneration: null);
    }

    private bool CaptureComponentCoverage(List<(string FilePath, SourceModule Module)> component, long? requestGeneration)
    {
        if (component.Count == 0) return false;
        var closure = new List<SourceModule>(component.Count);
        var paths = new List<string>(component.Count);
        for (var i = 0; i < component.Count; i++)
        {
            closure.Add(component[i].Module);
            paths.Add(component[i].FilePath);
        }
        return CurrentOutcomeCoverage(closure, paths, allModules: true, completePopulation: false, requestGeneration) is not null;
    }

    private const int CaptureAttempts = 8;

    /// <summary>An open component, and the affected files in it.</summary>
    private sealed record OpenComponent(HashSet<string> Files, List<(string FilePath, SourceModule Module)> Members);

    /// <summary>The open components of <paramref name="files"/>, one for each component, so that a capture covers one
    /// component and not the union of several.</summary>
    private List<OpenComponent> OpenComponentsForLocked(HashSet<string> files)
    {
        var components = new List<OpenComponent>();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (placed.Contains(file) || !_modules.ContainsKey(file)) continue;
            var members = OpenComponentForLocked([file]);
            var memberFiles = new HashSet<string>(members.Select(member => member.FilePath), StringComparer.Ordinal);
            var seeds = new HashSet<string>(files.Where(memberFiles.Contains), StringComparer.Ordinal) { file };
            placed.UnionWith(seeds);
            components.Add(new OpenComponent(seeds, members));
        }
        return components;
    }

    /// <summary>The open components of <paramref name="files"/>, recorded as requested at the current generation, so that
    /// an older capture that this request overtakes does not run again.</summary>
    private List<OpenComponent> RequestCapturesLocked(HashSet<string> files)
    {
        var components = OpenComponentsForLocked(files);
        foreach (var component in components)
            foreach (var (file, _) in component.Members)
                _captureRequested[file] = _historyGeneration;
        return components;
    }

    /// <summary>Captures the coverage of each of <paramref name="components"/> at <paramref name="generation"/>. A
    /// capture that a newer generation overtook runs again on the newer state, unless a newer request captures that
    /// component: the change that overtook it may belong to another component and capture nothing for this one.</summary>
    private void CaptureCurrentComponentCoverage(List<OpenComponent> components, long generation)
    {
        var pending = new Queue<(OpenComponent Component, long Generation, int Attempt)>(
            components.Select(component => (component, generation, 0)));
        while (pending.TryDequeue(out var item))
        {
            if (item.Component.Members.Count == 0
                || CaptureComponentCoverage(item.Component.Members, item.Generation)
                || item.Attempt + 1 >= CaptureAttempts)
                continue;
            lock (_gate)
            {
                if (_disposed != 0) return;
                if (_historyGeneration == item.Generation) continue;
                var uncovered = item.Component.Files.Where(file =>
                    !(_captureRequested.TryGetValue(file, out var requested) && requested > item.Generation));
                foreach (var again in RequestCapturesLocked(new HashSet<string>(uncovered, StringComparer.Ordinal)))
                    pending.Enqueue((again, _historyGeneration, item.Attempt + 1));
            }
        }
    }

    private bool ClosureMatchesOpenComponentLocked(
        List<SourceModule> closure,
        List<string> closurePaths,
        HashSet<string> componentModuleNames)
    {
        foreach (var moduleName in componentModuleNames)
        {
            if (!_filesByModuleName.TryGetValue(moduleName, out var openFiles)) continue;
            foreach (var openFile in openFiles)
            {
                if (!_modules.TryGetValue(openFile, out var openModule)) continue;
                if (!closure.Any(m => ReferenceEquals(m, openModule)))
                    return false;
            }
        }
        if (_pool is not null && _pool.ReconciledTopologyVersion == _topologyVersion
            && closurePaths.Count > 0 && !string.IsNullOrEmpty(closurePaths[0])
            && _pool.TryGetShardFiles(closurePaths[0], out var shardFiles))
        {
            foreach (var file in shardFiles)
            {
                if (_modules.TryGetValue(file, out var openModule)
                    && !closure.Any(m => ReferenceEquals(m, openModule)))
                    return false;
            }
        }
        return true;
    }

    private List<DeadOutcomeReport> CollectReportsForModulesLocked(HashSet<string> moduleNames)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mod in moduleNames)
            if (_deadOutcomeFilesByModule.TryGetValue(mod, out var modFiles))
                files.UnionWith(modFiles);
        if (files.Count == 0) return [];
        var reports = new List<DeadOutcomeReport>();
        foreach (var file in files)
            if (_deadOutcomesByFile.TryGetValue(file, out var byTarget))
                foreach (var report in byTarget.Values)
                    if (DeclaringModuleOf(report.TargetFunction) is { } mod && moduleNames.Contains(mod))
                        reports.Add(report);
        return reports;
    }

    private Dictionary<string, IReadOnlyList<OutcomeKey>> CollectClaimOutcomesForModulesLocked(HashSet<string> moduleNames)
    {
        var result = new Dictionary<string, IReadOnlyList<OutcomeKey>>(StringComparer.Ordinal);
        foreach (var mod in moduleNames)
        {
            if (!_claimKeysByModule.TryGetValue(mod, out var keys)) continue;
            foreach (var key in keys)
                if (_claimOutcomes.TryGetValue(key, out var outcomes))
                    result[key] = outcomes;
        }
        return result;
    }

    private List<string> CollectOpenFilesForModulesLocked(HashSet<string> moduleNames)
    {
        var files = new List<string>();
        foreach (var mod in moduleNames)
            if (_filesByModuleName.TryGetValue(mod, out var modFiles))
                files.AddRange(modFiles);
        return files;
    }

    public IReadOnlyList<CompilerDiagnostic> DeadOutcomeDiagnosticsForFile(string filePath) =>
        [.. DeadOutcomeFindingsForFile(filePath).Select(f => f.Diagnostic)];

    public IReadOnlyList<DeadOutcomeRule.Finding> DeadOutcomeFindingsForFile(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        return [.. CurrentDeadOutcomes(filePath).SelectMany(r => r.Findings)];
    }

    public (DeadOutcomeReport Report, DeadOutcomeRule.Finding Finding)? DeadOutcomeFindingAt(
        string filePath, int line, int column, string message)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        foreach (var report in CurrentDeadOutcomes(filePath))
            foreach (var finding in report.Findings)
                if (finding.Diagnostic.Location.Line == line && finding.Diagnostic.Location.Column == column
                    && string.Equals(finding.Diagnostic.Message, message, StringComparison.Ordinal))
                    return (report, finding);
        return null;
    }

    private void OnRunDiagnostics(IReadOnlyCollection<string> shardFiles, IReadOnlyList<CompilerDiagnostic> diagnostics)
    {
        var runDiagnostics = diagnostics.Where(d => IsRunDiagnostic(d.Code)).ToList();
        var changed = new List<string>();
        var pathComparer = Trulic.Lsp.Refactoring.PathComparison.Comparer;

        lock (_gate)
        {
            var shardList = shardFiles.Distinct(StringComparer.Ordinal).ToList();
            if (shardList.Count == 0) return;

            var byFile = shardList.ToDictionary(
                f => f, _ => new List<CompilerDiagnostic>(), StringComparer.Ordinal);

            if (runDiagnostics.Count > 0)
            {
                var implOwners = new Dictionary<string, List<(string File, SourceModule Module)>>(pathComparer);
                var modulesByFile = new Dictionary<string, SourceModule>(StringComparer.Ordinal);
                foreach (var file in shardList)
                {
                    if (!_modules.TryGetValue(file, out var module)) continue;
                    modulesByFile[file] = module;
                    if (module.ImplPaths.Count == 0) continue;
                    foreach (var implPath in LiveMutationPlanner.BoundImplFilesOf([module.Module], [file]))
                    {
                        if (!implOwners.TryGetValue(implPath, out var owners))
                            implOwners[implPath] = owners = [];
                        owners.Add((file, module));
                    }
                }
                var modulesByPrefix = modulesByFile
                    .OrderByDescending(kv => kv.Value.Name.Length)
                    .ToList();

                foreach (var diagnostic in runDiagnostics)
                {
                    if (diagnostic.SourceFile is { Length: > 0 } sourceFile)
                    {
                        if (byFile.TryGetValue(sourceFile, out var exactTarget))
                        {
                            exactTarget.Add(diagnostic);
                            continue;
                        }

                        var normalized = TryNormalizePath(sourceFile);
                        if (normalized is not null && implOwners.TryGetValue(normalized, out var owners))
                        {
                            foreach (var (ownerFile, ownerModule) in owners)
                                byFile[ownerFile].Add(diagnostic with { Location = ownerModule.Location });
                            continue;
                        }

                        if (sourceFile.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                        {
                            var fileName = Path.GetFileName(sourceFile);
                            var matched = modulesByPrefix.FirstOrDefault(
                                kv => fileName.StartsWith(kv.Value.Name + ".", StringComparison.Ordinal));
                            if (matched.Key is not null)
                            {
                                byFile[matched.Key].Add(diagnostic with { Location = matched.Value.Location });
                                continue;
                            }

                            foreach (var file in shardList)
                            {
                                var location = modulesByFile.TryGetValue(file, out var module)
                                    ? module.Location
                                    : new SourceLocation(1, 1);
                                byFile[file].Add(diagnostic with { Location = location });
                            }
                            continue;
                        }
                    }

                    foreach (var file in shardList)
                    {
                        var routed = shardList.Count == 1
                            ? diagnostic
                            : diagnostic with
                            {
                                Location = modulesByFile.TryGetValue(file, out var module)
                                    ? module.Location
                                    : new SourceLocation(1, 1),
                            };
                        byFile[file].Add(routed);
                    }
                }
            }

            foreach (var (file, next) in byFile)
            {
                if (!_modules.ContainsKey(file)) continue;
                var hadPrevious = _runDiagnosticsByFile.TryGetValue(file, out var previous);
                if (next.Count == 0)
                {
                    if (hadPrevious)
                    {
                        _runDiagnosticsByFile.Remove(file);
                        changed.Add(file);
                    }
                }
                else if (!hadPrevious || !previous!.SequenceEqual(next))
                {
                    _runDiagnosticsByFile[file] = next;
                    changed.Add(file);
                }
            }
        }

        foreach (var file in changed)
            _onResultsChanged?.Invoke(file);
    }

    private static string? TryNormalizePath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsRunDiagnostic(string code) =>
        code is DiagnosticCodes.ImpureExternImplementation
            or DiagnosticCodes.ExternImplFileNotFound
            or DiagnosticCodes.ExternImplUnrelatedDeclaration
            or DiagnosticCodes.LibraryUndeclaredHostSource ||
        code.StartsWith("TRULIC0", StringComparison.Ordinal) ||
        code.StartsWith("TRULIC8", StringComparison.Ordinal);

    public IReadOnlyList<CompilerDiagnostic> RunDiagnosticsForFile(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        lock (_gate)
        {
            return _runDiagnosticsByFile.TryGetValue(filePath, out var diags)
                ? diags
                : Array.Empty<CompilerDiagnostic>();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        DriverPool? pool;
        Task[] pending;
        lock (_gate)
        {
            CancelClosedRunsLocked();
            pending = _pendingClosedRuns.Select(r => r.Completion.Task).ToArray();
            pool = _pool;
            _pool = null;
        }
        pool?.Dispose();
        if (pending.Length > 0)
        {
#pragma warning disable VSTHRD002 // Bounded synchronous drain outside the coordinator lock.
            try { Task.WaitAll(pending, TimeSpan.FromSeconds(5)); }
            catch (AggregateException) { }
#pragma warning restore VSTHRD002
        }
    }
}
