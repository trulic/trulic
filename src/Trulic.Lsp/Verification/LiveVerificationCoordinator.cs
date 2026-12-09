using System.IO;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Coverage;
using Trulic.Verification.Mutation;
using Trulic.Compiler.Lowering;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Lsp.Verification;

public sealed class LiveVerificationCoordinator : IDisposable
{
    private readonly ILiveDecorationPublisher _publisher;
    private readonly Action<string>? _onResultsChanged;
    private readonly int? _maxParallelSmt;
    private readonly string? _cacheRoot;
    private readonly bool _collectProofEvidence;
    private readonly Func<Trulic.Compiler.Config.TrulicProjectConfig?>? _configuredSeverities;
    private readonly VerificationStateStore _store = new();
    private readonly object _gate = new();
    private DriverPool? _pool;
    private readonly Dictionary<string, ModuleDecl> _modules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, LiveDecoration>> _decorationsByFile =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<CompilerDiagnostic>> _runDiagnosticsByFile =
        new(StringComparer.Ordinal);
    private readonly CallerContext _callerContext = new();
    private long _historyGeneration;
    private IReadOnlyList<ModuleDecl>? _callerWorkspace;
    private readonly Dictionary<string, Dictionary<string, DeadOutcomeReport>> _deadOutcomesByFile =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<OutcomeKey>> _claimOutcomes =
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
    private List<ModuleDecl> _closedClosure = [];
    private IReadOnlyDictionary<string, ulong> _closedHashes = new Dictionary<string, ulong>();
    internal Func<IReadOnlyList<(string FilePath, ModuleDecl Module)>, IIncrementalDriver>? ClosedDriverFactory { get; set; }
    internal Action? BeforeCallerContextCommit { get; set; }
    internal Action<IReadOnlyList<ModuleDecl>>? BeforeOutcomeCoverage { get; set; }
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
        bool collectProofEvidence = false)
    {
        _publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
        _maxParallelSmt = maxParallelSmt;
        _onResultsChanged = onResultsChanged;
        _cacheRoot = cacheRoot;
        _collectProofEvidence = collectProofEvidence;
        _configuredSeverities = configuredSeverities;
    }

    public VerificationStateStore States => _store;

    public IReadOnlyList<CompilerDiagnostic> ExtraDiagnosticsForFile(
        string filePath, Func<IReadOnlyList<ModuleDecl>>? resolutionClosure = null)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ModuleDecl? target;
        long generation;
        lock (_gate)
        {
            if (!_modules.TryGetValue(filePath, out target))
                return Array.Empty<CompilerDiagnostic>();
            generation = _historyGeneration;
        }
        var results = _store.SnapshotForFile(filePath);
        if (results.Count == 0) return Array.Empty<CompilerDiagnostic>();

        IReadOnlyList<ModuleDecl> supplied;
        if (resolutionClosure is not null)
        {
            supplied = resolutionClosure();
        }
        else
        {
            lock (_gate)
                supplied = _modules.Values.ToList();
        }

        var closure = new List<ModuleDecl>(supplied.Count + 1) { target };
        foreach (var module in supplied)
        {
            if (!ReferenceEquals(module, target)
                && !string.Equals(module.Name, target.Name, StringComparison.Ordinal))
            {
                closure.Add(module);
            }
        }

        var diagnostics = OutcomeObligation(closure, filePath, resolutionClosure is not null, generation);

        var paths = closure.Select((_, i) => i == 0 ? filePath : string.Empty).ToList();
        diagnostics.AddRange(VerifyRunner.LandingRunFailures(
                results, results, closure, paths)
            .Select(found => found.Diagnostic));
        return diagnostics;
    }

    public void Initialize(IReadOnlyList<(string FilePath, ModuleDecl Module)> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        lock (_gate)
        {
            CancelClosedRunsLocked();
            _historyGeneration++;
            foreach (var (filePath, module) in modules)
                _modules[filePath] = module;
            EnsurePoolLocked();
        }
    }

    public Task OnDocumentChangedAsync(
        string filePath, ModuleDecl module, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(module);

        DriverPool pool;
        IReadOnlyList<(string, ModuleDecl)> snapshot;
        lock (_gate)
        {
            if (_deadOutcomesByFile.Count != 0)
            {
                foreach (var (path, previousModule) in _modules.ToArray())
                    CurrentOutcomeCoverage([previousModule, .. _modules.Values.Where(m => m.Name != previousModule.Name)], path);
            }
            CancelClosedRunsLocked();
            _historyGeneration++;
            _modules[filePath] = module;
            pool = EnsurePoolLocked();
            snapshot = _modules.Select(kv => (kv.Key, kv.Value)).ToList();
        }

        return RunAndPublishAsync(pool, snapshot, filePath, module, cancellationToken);
    }

    public async Task InvalidateFileAsync(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        DriverPool? pool;
        IReadOnlyList<(string, ModuleDecl)> remaining;
        lock (_gate)
        {
            _historyGeneration++;
            _store.RemoveFile(filePath);
            _decorationsByFile.Remove(filePath);
            _runDiagnosticsByFile.Remove(filePath);
            _deadOutcomesByFile.Remove(filePath);
            CancelClosedRunsLocked();
            if (_modules.Remove(filePath, out var removed))
                PruneSuggestionsLocked(removed.Name);
            pool = _pool;
            remaining = _modules.Select(kv => (kv.Key, kv.Value)).ToList();
        }
        if (pool is not null)
            await pool.RemoveModuleAsync(remaining, filePath).ConfigureAwait(false);
        PublishFile(filePath);
    }

    public async Task OnDocumentClosedAsync(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        DriverPool? pool;
        IReadOnlyList<(string, ModuleDecl)> remaining;
        bool hadDecorations;
        lock (_gate)
        {
            if (!_modules.Remove(filePath, out var removed)) return;
            _historyGeneration++;
            PruneSuggestionsLocked(removed.Name);
            hadDecorations = _decorationsByFile.Remove(filePath);
            _runDiagnosticsByFile.Remove(filePath);
            pool = _pool;
            remaining = _modules.Select(kv => (kv.Key, kv.Value)).ToList();
        }
        if (pool is not null)
            await pool.RemoveModuleAsync(remaining, filePath).ConfigureAwait(false);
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
        List<(string, ModuleDecl)> snapshot;
        lock (_gate)
        {
            pool = _pool;
            snapshot = _modules.Select(kv => (kv.Key, kv.Value)).ToList();
        }
        if (pool is null) return;
        await pool.ReverifyHostFilesAsync(snapshot, affectedExternUris, cancellationToken).ConfigureAwait(false);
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
        IReadOnlyList<(string, ModuleDecl)> snapshot,
        string filePath,
        ModuleDecl module,
        CancellationToken cancellationToken)
    {
        await pool.ApplyEditAsync(snapshot, filePath, module, cancellationToken).ConfigureAwait(false);

        var currentEntries = pool.CurrentEntries;
        var liveNames = currentEntries
            .Where(e => string.Equals(e.SourceFile, filePath, StringComparison.Ordinal))
            .Select(e => e.Name)
            .ToHashSet(StringComparer.Ordinal);

        bool resultsPruned;

        bool decorationsPruned;
        bool repositioned;
        bool runningPending;
        bool deadOutcomesPruned;
        lock (_gate)
        {
            _historyGeneration++;
            liveNames.UnionWith(CurrentDeadOutcomes(filePath)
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
        lock (_gate)
        {
            rows = _decorationsByFile.TryGetValue(filePath, out var map)
                ? map.Values.ToList()
                : Array.Empty<LiveDecoration>();
        }
        _publisher.Publish(new LiveDecorationsParams(filePath, rows));
        _onResultsChanged?.Invoke(filePath);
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
            publishResults: OnResults);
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
            currentDeadHashes = new Dictionary<(string, string), ulong>();
            foreach (var entry in pool.CurrentEntries)
                if (entry.Kind == EntryKind.DeadOutcomes)
                    currentDeadHashes[(entry.Name, entry.TargetFunction)] = entry.LogicHash;
        }
        var affectedFiles = new HashSet<string>(StringComparer.Ordinal);
        lock (_gate)
        {
            _historyGeneration++;
            foreach (var result in run.Results.Where(VerificationStatePolicy.IsForall))
                _claimOutcomes.Remove(VerifyRun.ClaimKey(result.TargetFunction, result.EntryName));
            foreach (var (key, reached) in run.ClaimOutcomes)
                _claimOutcomes[key] = reached;

            if (refreshed.Count > 0 && currentDeadHashes is not null && _deadOutcomesByFile.Count > 0)
            {
                var byTarget = refreshed
                    .GroupBy(row => row.Row.TargetFunction, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
                var credited = new HashSet<string>(StringComparer.Ordinal);

                foreach (var (file, reports) in _deadOutcomesByFile)
                {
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

                foreach (var (file, module) in _modules)
                    if (CheckOwners.Functions(module).Any(f => credited.Contains(CheckOwners.Target(module, f))))
                        affectedFiles.Add(file);
            }
        }
        if (affectedFiles.Count > 0)
        {
            lock (_gate)
                foreach (var (path, module) in _modules.ToArray())
                    CurrentOutcomeCoverage([module, .. _modules.Values.Where(m => m.Name != module.Name)], path);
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

    private static Dictionary<string, HashSet<string>> CallersOf(IReadOnlyList<ModuleDecl> closure)
    {
        var bodied = closure
            .SelectMany(m => CheckOwners.Functions(m)
                .Where(f => f.Body is not null)
                .Select(f => CheckOwners.Target(m, f)))
            .ToHashSet(StringComparer.Ordinal);
        var edges = CallGraph.Build(closure).Edges;
        // Transition rows also reach functions referenced by guards and updates.
        var starts = bodied.ToDictionary(caller => caller, caller => (IEnumerable<string>)[caller], StringComparer.Ordinal);
        var analyses = LogicHasher.ReferenceAnalyses(closure);
        foreach (var module in analyses.Modules)
        {
            var analysis = analyses.For(module);
            foreach (var (name, block, _) in IncrementalDriver.TransitionRowOwners(module))
            {
                var references = LogicHasher.BoundReferences(block, analysis);
                var key = $"{module.Name}.{name}";
                IEnumerable<string> names = [.. references.Where(bodied.Contains)];
                starts[key] = starts.TryGetValue(key, out var function) ? [.. function, .. names] : names;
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
        return callers;
    }

    private (IReadOnlyList<FunctionCoverage> Coverage, Dictionary<string, ulong> Hashes)? CurrentOutcomeCoverage(
        List<ModuleDecl> closure, string filePath, bool completePopulation = false, long? requestGeneration = null)
    {
        DriverPool? pool;
        List<DeadOutcomeReport> reports;
        Dictionary<string, IReadOnlyList<OutcomeKey>> claimOutcomes;
        long generation;
        lock (_gate)
        {
            if (_disposed != 0 || requestGeneration is { } requested && requested != _historyGeneration
                || !_modules.Values.All(open => closure.Any(m => ReferenceEquals(m, open)))) return null;
            if (completePopulation && (_callerWorkspace is null || !SameModules(_callerWorkspace, closure)))
            {
                // Closed workspace text can change without an open-document edit.
                _callerWorkspace = closure.ToArray();
                _historyGeneration++;
            }
            generation = _historyGeneration;
            pool = _pool;
            reports = [.. _deadOutcomesByFile.Values.SelectMany(byTarget => byTarget.Values)];
            claimOutcomes = new Dictionary<string, IReadOnlyList<OutcomeKey>>(_claimOutcomes, StringComparer.Ordinal);
        }
        if (pool is null || closure.Count == 0) return null;

        var entries = pool.CurrentEntries;
        BeforeOutcomeCoverage?.Invoke(closure);
        var deadHashes = IncrementalDriver.DeadOutcomeHashes(closure);
        var current = new Dictionary<string, DeadOutcomeReport>(StringComparer.Ordinal);
        foreach (var report in reports)
            if (deadHashes.TryGetValue(report.TargetFunction, out var hash) && hash == report.LogicHash)
                current[report.TargetFunction] = report;
        if (completePopulation)
            lock (_gate)
                if (_historyGeneration == generation)
                    RunClosedAgain(closure, [.. reports.Where(r => !current.ContainsKey(r.TargetFunction))], deadHashes);

        var semanticClosure = TransitionDecoration.Expand(closure).ToList();
        var module = semanticClosure[0];
        var judged = new HashSet<string>(StringComparer.Ordinal);
        var claims = new List<ClaimCredit>();
        foreach (var fn in CheckOwners.Functions(module))
        {
            var target = CheckOwners.Target(module, fn);
            if (fn.Body is null || !current.TryGetValue(target, out var own)
                || own.FunctionFingerprint != DeadOutcomeRule.Fingerprint(fn))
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
                Modules = semanticClosure, ClaimOutcomes = claimOutcomes, BranchTables = current[host].Sites,
            }));
        }
        if (judged.Count == 0) return null;

        var callers = CallersOf(closure);
        foreach (var target in judged.ToList())
            if (callers.GetValueOrDefault(target) is { } of && of.Any(caller => !current.ContainsKey(caller)))
                judged.Remove(target);
        if (judged.Count == 0) return null;

        var hosts = semanticClosure.SelectMany(TransitionOwners.Of).GroupBy(owner => owner.Target, StringComparer.Ordinal)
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

        var sites = new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);
        var dead = new Dictionary<string, IReadOnlySet<OutcomeKey>>(StringComparer.Ordinal);
        var hashes = judged.ToDictionary(target => target, target => current[target].LogicHash, StringComparer.Ordinal);
        foreach (var target in judged)
        {
            sites[target] = current[target].Sites.GetValueOrDefault(target) ?? [];
            dead[target] = current[target].Dead;
            foreach (var owner in TransitionOwners.Of(module).Where(owner => owner.Host == target))
            {
                sites[owner.Target] = current[target].Sites.GetValueOrDefault(owner.Target) ?? [];
                dead[owner.Target] = current[target].OwnerDead.GetValueOrDefault(owner.Target) ?? new HashSet<OutcomeKey>();
                hashes[owner.Target] = current[target].LogicHash;
            }
        }
        var paths = closure.Select((_, i) => i == 0 ? filePath : string.Empty).ToList();
        var coverage = TrulicCoverage.Compute(semanticClosure, paths, rows, sites, claims, dead)
            .Where(f => hashes.ContainsKey(f.Target))
            .ToList();
        BeforeCallerContextCommit?.Invoke();
        lock (_gate)
        {
            if (_disposed != 0 || generation != _historyGeneration || !entries.SequenceEqual(pool.CurrentEntries)) return null;
            _callerContext.Update(closure, coverage, completePopulation);
        }
        return (coverage, hashes);
    }

    private static bool SameModules(IReadOnlyList<ModuleDecl> first, List<ModuleDecl> second) =>
        first.Count == second.Count && first.All(module => second.Any(candidate => ReferenceEquals(candidate, module)));

    private List<CompilerDiagnostic> OutcomeObligation(List<ModuleDecl> closure, string filePath,
        bool completePopulation, long requestGeneration)
    {
        if (CurrentOutcomeCoverage(closure, filePath, completePopulation, requestGeneration) is not { } current) return [];
        return [.. OutcomeObligationRule.Check(closure, current.Coverage, suggest: true,
                rows: asked => SuggestedRows(closure, asked, current.Hashes), config: _configuredSeverities?.Invoke(), callerContext: _callerContext)
            .Select(f => f.Diagnostic.SuggestedRow is { } row && current.Hashes.TryGetValue(f.Target, out var hash)
                ? f.Diagnostic with { SuggestedRow = row with { Hash = hash } }
                : f.Diagnostic)];
    }

    internal IReadOnlyDictionary<string, FunctionObligations> MeasuredObligationsForFile(
        string filePath, ModuleDecl expected, Func<IReadOnlyList<ModuleDecl>> resolutionClosure)
    {
        long generation;
        lock (_gate)
        {
            if (!_modules.TryGetValue(filePath, out var target) || !ReferenceEquals(target, expected)) return new Dictionary<string, FunctionObligations>();
            generation = _historyGeneration;
        }
        if (_store.SnapshotForFile(filePath).Count == 0) return new Dictionary<string, FunctionObligations>();
        var closure = new List<ModuleDecl> { expected };
        closure.AddRange(resolutionClosure().Where(m => m.Name != expected.Name));
        return CurrentOutcomeCoverage(closure, filePath, completePopulation: true, generation) is { } current
            ? OutcomeObligationRule.PrivateRejectionObligations(closure, current.Coverage, _configuredSeverities?.Invoke())
            : new Dictionary<string, FunctionObligations>();
    }

    private void RunClosedAgain(
        List<ModuleDecl> closure, List<DeadOutcomeReport> stale, IReadOnlyDictionary<string, ulong> hashes)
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
    private void ExecuteClosed(List<(string, ModuleDecl)> modules, DeadOutcomeReport requested, ClosedRun active)
    {
        try
        {
            var token = active.Cancellation.Token;
            token.ThrowIfCancellationRequested();
            using var driver = ClosedDriverFactory?.Invoke(modules) ?? IncrementalDriver.Create(
                modules, cacheRoot: _cacheRoot, configuredSeverities: _configuredSeverities);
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
        IReadOnlyList<ModuleDecl> closure,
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
                    foreach (var module in _modules.Values) currentModules[module.Name] = module;
                    var currentHashes = IncrementalDriver.DeadOutcomeHashes(currentModules.Values.ToList());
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
                if (open) files.Add(report.SourceFile);
            }
            foreach (var (file, module) in _modules)
                if (CheckOwners.Functions(module).Any(f => credited.Contains(CheckOwners.Target(module, f))))
                    files.Add(file);
        }
        lock (_gate)
            foreach (var (path, module) in _modules.ToArray())
                CurrentOutcomeCoverage([module, .. _modules.Values.Where(m => m.Name != module.Name)], path);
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
        var current = new Dictionary<(string, string), ulong>();
        foreach (var entry in pool.CurrentEntries)
            if (entry.Kind == EntryKind.DeadOutcomes && string.Equals(entry.SourceFile, filePath, StringComparison.Ordinal))
                current[(entry.Name, entry.TargetFunction)] = entry.LogicHash;
        return [.. reports.Where(r => current.TryGetValue((r.EntryName, r.TargetFunction), out var hash) && hash == r.LogicHash)];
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
                var implOwners = new Dictionary<string, List<(string File, ModuleDecl Module)>>(pathComparer);
                var modulesByFile = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
                foreach (var file in shardList)
                {
                    if (!_modules.TryGetValue(file, out var module)) continue;
                    modulesByFile[file] = module;
                    if (module.ImplPaths.Count == 0) continue;
                    foreach (var implPath in LiveMutationPlanner.BoundImplFilesOf([module], [file]))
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
        code is DiagnosticCodes.ImpureExternImplementation or DiagnosticCodes.ExternImplFileNotFound ||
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

    internal Task<Trulic.Verification.Mutation.WarmMutationBaseline?> TryCaptureMutationBaselineAsync(
        IReadOnlySet<string> runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken = default)
    {
        DriverPool? pool;
        lock (_gate)
        {
            if (_disposed != 0)
                return Task.FromResult<Trulic.Verification.Mutation.WarmMutationBaseline?>(null);
            pool = _pool;
        }
        return pool is null
            ? Task.FromResult<Trulic.Verification.Mutation.WarmMutationBaseline?>(null)
            : pool.TryCaptureMutationBaselineAsync(runModuleNames, configDirectory, cancellationToken);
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
