using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Verification;
using Trulic.Verification.Coverage;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Workspace-scoped wiring for live verification (ADR-0004). Holds the
/// <see cref="IncrementalDriver"/> + <see cref="VerificationScheduler"/>
/// + <see cref="VerificationStateStore"/> as a single unit, exposes a
/// document-event surface the LSP's text-sync handler drives, and emits
/// batched <c>trulic/liveDecorations</c> notifications as results land.
///
/// <para>Results land in two waves: the Instant tier resolves before
/// <see cref="VerificationScheduler.ApplyEditAsync"/> returns, and the
/// Fast / Background tiers resolve asynchronously afterwards. The
/// coordinator publishes a fresh per-file decoration snapshot whenever a
/// result lands (so async tiers reach the client) and once after the edit
/// settles to surface the <c>Running</c> placeholders for work still in
/// flight. It also pushes verification failures into the Problems panel by
/// asking the server to re-publish merged diagnostics for the file.</para>
///
/// <para>One coordinator instance per workspace; the LSP server owns its
/// lifecycle. Disposing the coordinator disposes the underlying scheduler
/// and driver.</para>
/// </summary>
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
    // Latest decoration per (file → entry name). The scheduler feeds Running
    // placeholders and resolved rows here; PublishFile flushes the file's
    // current set as one notification.
    private readonly Dictionary<string, Dictionary<string, LiveDecoration>> _decorationsByFile =
        new(StringComparer.Ordinal);
    // Tool-internal diagnostics from the last discharge that triggered for a
    // file — generated-C# compile failures (TRULIC0001) and encoder failures
    // (TRULIC8xxx). These aren't produced by the workspace's per-file semantic
    // analysis or projected from verify results, so without surfacing them
    // here they'd never reach the Problems panel.
    private readonly Dictionary<string, IReadOnlyList<CompilerDiagnostic>> _runDiagnosticsByFile =
        new(StringComparer.Ordinal);
    // The dead-outcome reports (TRULIC3022, #1276) by file, then by target:
    // the latest answer of each function's DeadOutcomes entry. Shown only
    // while the entry still has the hash it was asked with, so a finding
    // never points at text an edit has moved or changed. A closed file keeps
    // its reports (review r4438957998): its rows still credit the functions
    // they call while the workspace holds the text they ran.
    private readonly CallerContext _callerContext = new();
    private long _historyGeneration;
    private IReadOnlyList<ModuleDecl>? _callerWorkspace;
    private readonly Dictionary<string, Dictionary<string, DeadOutcomeReport>> _deadOutcomesByFile =
        new(StringComparer.Ordinal);
    // The outcomes each proven claim reached when it last ran, by
    // VerifyRun.ClaimKey: the outcome obligation (#302) credits them.
    private readonly Dictionary<string, IReadOnlyList<OutcomeKey>> _claimOutcomes =
        new(StringComparer.Ordinal);
    // The row Z3 named for each untaken outcome (or none), by target, for the
    // text its dead-outcome report's hash names (review N4): every
    // diagnostics publish judges the obligation again, and over the same
    // text the rows are the same.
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

    /// <summary>How many times the obligation asked Z3 for rows: once per
    /// text whose untaken outcomes it had not asked about.</summary>
    internal int SuggestionSolves => Volatile.Read(ref _suggestionSolves);

    /// <summary>
    /// Construct a coordinator. <paramref name="maxParallelSmt"/> is the
    /// scheduler's worker-pool ceiling; when null the scheduler picks
    /// <see cref="VerificationScheduler.DefaultWorkerCount"/>.
    /// </summary>
    /// <param name="publisher">Sink for <c>trulic/liveDecorations</c> notifications.</param>
    /// <param name="maxParallelSmt">Worker-pool ceiling, or null for the default.</param>
    /// <param name="onResultsChanged">
    /// Invoked with a file URI whenever that file's verification results
    /// change, so the server can re-publish merged (parse + verify)
    /// diagnostics. Null in tests that only assert on the decoration channel.
    /// </param>
    /// <param name="cacheRoot">
    /// Workspace root for the proof-discharge cache (#207, ADR-0002).
    /// Passed straight to the driver, which writes
    /// <c>&lt;root&gt;/.trulic/proof-cache/</c> — the same location
    /// <c>trulic compile</c> uses, so live and CLI runs share cache hits.
    /// Null disables the cache (every discharge runs fresh).
    /// </param>
    /// <param name="collectProofEvidence">
    /// Runs the separate proof-evidence solve after a verified discharge.
    /// </param>
    /// <param name="configuredSeverities">
    /// The project's current <c>trulic.json</c>, read at each run for its
    /// <c>diagnostics</c> overrides, so an error the project lowers does not
    /// stop live verification, as it does not stop <c>trulic compile</c>
    /// (#1276). Null judges by the raw severities.
    /// </param>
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

    /// <summary>
    /// Read-only access to the latest result store. The CodeLens and
    /// diagnostics handlers query this on demand.
    /// </summary>
    public VerificationStateStore States => _store;

    /// <summary>
    /// Diagnostics the LSP must surface that aren't already produced by the
    /// workspace's own semantic analysis — the outcome obligation (TRULIC3005,
    /// #302) over the rows the current dead-outcome reports ran
    /// (<see cref="OutcomeObligation"/>), and the landing-run failures.
    /// Recomputed on every diagnostics publish, so it clears automatically
    /// once the user adds a row that takes the outcome.
    /// </summary>
    /// <param name="resolutionClosure">
    /// Produces the parsed modules the checker resolves imports through — the
    /// WORKSPACE's parsed file set when the caller has one
    /// (<c>TrulicLanguageServer.BuildMergedDiagnostics</c> passes it), because
    /// the coordinator's own mirror tracks open documents and drops a file on
    /// <c>didClose</c>: with the mirror as the closure, closing the tab of an
    /// imported file made this file's import stop resolving and its TRULIC3005
    /// vanish while <c>trulic compile</c> still reported it. Null falls back to
    /// the mirror (callers with no workspace, e.g. coordinator-level tests).
    /// <para>
    /// A FACTORY, not a list, because this runs on every diagnostics publish
    /// and both early returns below are the common case: an untracked file, or
    /// one with no stored results, needed the whole workspace materialised to
    /// discover it needed nothing. The factory is invoked at most once, after
    /// the last early return.
    /// </para>
    /// </param>
    public IReadOnlyList<CompilerDiagnostic> ExtraDiagnosticsForFile(
        string filePath, Func<IReadOnlyList<ModuleDecl>>? resolutionClosure = null)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ModuleDecl? target;
        long generation;
        lock (_gate)
        {
            // The tracked module IS the one the stored results were computed
            // from — `OnDocumentChangedAsync` writes both — and it is kept, not
            // merely tested for, because the results below are only meaningful
            // against it.
            if (!_modules.TryGetValue(filePath, out target))
                return Array.Empty<CompilerDiagnostic>();
            generation = _historyGeneration;
        }
        var results = _store.SnapshotForFile(filePath);
        if (results.Count == 0) return Array.Empty<CompilerDiagnostic>();

        // Every tracked document, not just this one: the checker types a match
        // subject through the module's imports, and a single-document set left
        // an imported Boolean alias unresolved. Only this file has stored
        // results, so only its functions are reported on either way; the rest
        // are the resolution closure.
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

        // The TARGET is this coordinator's own module; the closure supplies
        // only the OTHERS. The two are not interchangeable: the workspace is
        // updated and published from before `OnDocumentChangedAsync` runs, so
        // mid-edit it holds the NEXT version of this file while `results` still
        // describes the previous one. Resolving the requirement against the new
        // arms and comparing it to the old traces reports a TRULIC3005 the CLI
        // does not — and the reverse edit hides a real one.
        //
        // Pairing them here makes that structural rather than a property of
        // handler ordering, which the next edit to the handler could silently
        // take away. The workspace copy is dropped BY NAME, so the checker's
        // first-wins dedup cannot pick it up behind this one.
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

        // A row that threw at a landing (#751, R2.4), by the rule
        // `trulic compile` reads it with: a row input that fails its
        // parameter's alias is a sure failure (TRULIC2173), and a throw where
        // the gate proved the function's landings of that alias is the
        // soundness alarm (TRULIC3021). Only this file's rows are stored, so
        // only the target's path is named.
        var paths = closure.Select((_, i) => i == 0 ? filePath : string.Empty).ToList();
        diagnostics.AddRange(VerifyRunner.LandingRunFailures(
                results, results, closure, paths)
            .Select(found => found.Diagnostic));
        return diagnostics;
    }

    /// <summary>
    /// Initial workspace seed: every open document's parsed module gets
    /// fed in here on LSP startup so the driver opens with the right
    /// warm state.
    /// </summary>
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

    /// <summary>
    /// Called on every <c>didChange</c> after the workspace's parser
    /// produced a new AST. The coordinator applies the edit through the
    /// scheduler (which handles cancel-by-Logic-Hash-diff and tier
    /// dispatch), reconciles its per-file state against the obligations
    /// that still exist, then publishes the resulting decoration set.
    /// </summary>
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

    /// <summary>
    /// Called when an edit leaves a document unparsable (no <see cref="ModuleDecl"/>).
    /// Drops all live verification state for the file — stored results and
    /// decorations — and publishes an empty decoration set plus a diagnostics
    /// refresh, so stale Problems entries / gutter dots don't linger on a file
    /// that no longer has those obligations until a valid parse returns.
    ///
    /// <para>The file's last-valid module is also removed from the workspace
    /// mirror and the driver: while the document doesn't parse its obligations
    /// don't exist, and leaving the stale AST in the driver would let an edit
    /// in another file (or an already-running discharge) keep compiling and
    /// publishing against a version the user has already edited away. A later
    /// valid parse re-adds it through <see cref="OnDocumentChangedAsync"/>.</para>
    /// </summary>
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
            _modules.Remove(filePath);
            pool = _pool;
            remaining = _modules.Select(kv => (kv.Key, kv.Value)).ToList();
        }
        // Serialised through the pool so it can't race an in-flight discharge;
        // awaited so the didChange path stays responsive.
        if (pool is not null)
            await pool.RemoveModuleAsync(remaining, filePath).ConfigureAwait(false);
        PublishFile(filePath);
    }

    /// <summary>
    /// Called on <c>didClose</c> when the user closes a file. The
    /// module is dropped from the workspace mirror so its entries no
    /// longer participate in subsequent discharges, and an empty
    /// decoration set is published so the client clears the file's dots.
    /// </summary>
    public async Task OnDocumentClosedAsync(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        DriverPool? pool;
        IReadOnlyList<(string, ModuleDecl)> remaining;
        bool hadDecorations;
        lock (_gate)
        {
            if (!_modules.Remove(filePath)) return;
            _historyGeneration++;
            hadDecorations = _decorationsByFile.Remove(filePath);
            _runDiagnosticsByFile.Remove(filePath);
            // The dead-outcome reports stay: a callee's obligation reads the
            // rows they ran, each only while its hash matches the workspace's
            // text, and the file's own TRULIC3022s show only for an entry the
            // driver still has.
            pool = _pool;
            remaining = _modules.Select(kv => (kv.Key, kv.Value)).ToList();
            // The store keeps prior results for the closed file so a
            // re-open within the session sees them; they'll be replaced
            // by a fresh discharge on the next edit.
        }
        // Route removal through the pool so it serialises with any in-flight
        // discharge rather than mutating the driver concurrently. Awaited (not
        // blocking) so the LSP didClose thread stays responsive.
        if (pool is not null)
            await pool.RemoveModuleAsync(remaining, filePath).ConfigureAwait(false);
        // Publish the now-empty decoration set so the client drops the file's
        // gutter/inline dots. Without this the VS Code extension keeps the
        // prior session's rows in liveDecorationsByUri and can reapply them on
        // reopen (especially if the reopened content doesn't parse, where
        // didOpen never invalidates).
        if (hadDecorations)
            PublishFile(filePath);
    }

    /// <summary>
    /// Called after a <c>trulic.json</c> reload: re-run every entry of every
    /// live shard, over the modules each holds now
    /// (<see cref="DriverPool.ExecuteAllAsync"/>). The configured severities
    /// decide which errors stop a run (#1276), and a reload changes no Logic
    /// Hash, so without this an entry that a lowered error used to stop kept
    /// its "could not run" state until its function was edited. An edit or a
    /// close made meanwhile stands: no module is replayed. The files still
    /// tracked then publish, so the placeholders of work in flight show.
    /// </summary>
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

    private async Task RunAndPublishAsync(
        DriverPool pool,
        IReadOnlyList<(string, ModuleDecl)> snapshot,
        string filePath,
        ModuleDecl module,
        CancellationToken cancellationToken)
    {
        // Instant-tier results publish synchronously via OnResult below;
        // Fast/Background tiers publish later as they land. The pool routes the
        // edit to the file's import-closure shard.
        await pool.ApplyEditAsync(snapshot, filePath, module, cancellationToken).ConfigureAwait(false);

        // Reconcile against the obligations that still exist after the edit
        // (authoritative, lock-free snapshot from the pool). Drops the cached
        // state of any deleted / renamed block so it stops republishing, and
        // surfaces a final snapshot carrying the Running placeholders for work
        // still in flight.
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
            // A location-only edit (e.g. a comment inserted above a verify)
            // leaves the Logic Hash stable, so nothing re-dispatches — but the
            // entries' lines shifted. Move the cached decorations to the new
            // positions from the descriptor snapshot so they don't render at
            // stale lines until the next semantic edit.
            repositioned = RepositionDecorationsLocked(filePath, currentEntries);
            runningPending = _decorationsByFile.TryGetValue(filePath, out var map)
                && map.Values.Any(d => d.State == LiveDecorationState.Running);
            deadOutcomesPruned = PruneDeadOutcomesLocked(filePath, currentEntries);
        }

        // A dead-outcome report whose entry is gone or was re-hashed is
        // dropped here, and the file is republished: a function whose only
        // entry was its DeadOutcomes one prunes no result and no decoration,
        // and the publish on the edit ran before the driver dropped the
        // entry, so it kept the TRULIC3022 (Copilot r4441173439).
        if (resultsPruned || decorationsPruned || repositioned || runningPending || deadOutcomesPruned)
            PublishFile(filePath);
    }

    /// <summary>Drops the reports of <paramref name="filePath"/> that
    /// <see cref="CurrentDeadOutcomes"/> no longer shows: their entry is gone
    /// or carries another hash. True when one was dropped.</summary>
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

                // Keep the cached result's location in lockstep with the
                // decoration. Diagnostics are projected from the store
                // (VerifyDiagnosticsConverter), so a location-only edit that
                // shifts a verify must move its stored result too — otherwise
                // the Problems-panel entry / squiggle points at the pre-edit
                // line even though the decoration moved.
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
            // A file closed or invalidated while a run that listed it was in
            // flight shows nothing of that run (pass-8 review B13).
            if (!_modules.ContainsKey(decoration.SourceFile)) return;
            if (!_decorationsByFile.TryGetValue(decoration.SourceFile, out var map))
                _decorationsByFile[decoration.SourceFile] = map = new(StringComparer.Ordinal);
            map[decoration.EntryName] = decoration;
        }
    }

    private void OnResult(VerificationResult result)
    {
        // The matching FromResult decoration was already recorded by the
        // scheduler's publishDecoration call immediately before this; flush
        // the file so the resolved row (and any async tier's result) reaches
        // the client, and refresh diagnostics. A file closed meanwhile is not
        // published: its close published its empty set (pass-8 review B13).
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
        // Mirror VerificationStateStore.RetainForFile: any decoration whose
        // entry name no longer exists in the live descriptor list is stale.
        // Module-VC decorations are enumerated (EntryKind.ModuleVc, #311), so
        // they reconcile here like every other kind — no claim-based exemption.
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
            configuredSeverities: _configuredSeverities);
        return _pool;
    }

    /// <summary>Record the outcomes the run's proven claims reached (#302).</summary>
    private void OnCoverage(DriverRun run)
    {
        lock (_gate)
        {
            _historyGeneration++;
            foreach (var result in run.Results.Where(VerificationStatePolicy.IsForall))
                _claimOutcomes.Remove(VerifyRun.ClaimKey(result.TargetFunction, result.EntryName));
            foreach (var (key, reached) in run.ClaimOutcomes)
                _claimOutcomes[key] = reached;
        }
    }

    /// <summary>
    /// The functions with a body, and the declarations whose transitions
    /// carry rows, that call each function of <paramref name="closure"/>,
    /// directly or through others: those whose rows can run it. Keyed
    /// <c>Module.Function</c> (<c>Module.Decl</c> for a transitions block).
    /// </summary>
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
                // A function of the same name is one entry with the block
                // (review B8): its rows' target is theirs too.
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

    /// <summary>
    /// The outcome obligation (TRULIC3005, #302) of the functions of
    /// <paramref name="closure"/>'s first module, as <c>trulic compile</c>
    /// judges it: over the rows of every current dead-outcome report (each
    /// ran its function's rows against the text it names, and a row credits
    /// every function it runs, #1278), the claims that answered, and the
    /// outcomes Z3 proved dead.
    /// <para>
    /// A function is judged only once all of that is current, so the editor
    /// never names an outcome a row it has not run yet takes: its own report
    /// is current and was computed from the text in the closure, each of its
    /// claims has a result, and every row that credits it ran against a build
    /// whose decisions in it sit where they sit now. A closure that does not
    /// resolve runs no row, so it reports nothing here (TRULIC3001 is
    /// analysis's). Until then the function shows no TRULIC3005.
    /// </para>
    /// </summary>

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

        // A report is current while its hash is the one its entry has over
        // the closure, which is the workspace's modules: closing a tab does
        // not change the text the rows ran against.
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

        // A row of any function that calls the target credits it (#1278 D),
        // so the target waits until every caller's rows ran against the
        // current text: each caller with a body has a current report.
        var callers = CallersOf(closure);
        foreach (var target in judged.ToList())
            if (callers.GetValueOrDefault(target) is { } of && of.Any(caller => !current.ContainsKey(caller)))
                judged.Remove(target);
        if (judged.Count == 0) return null;

        // A row credits a judged function only when the build it ran against
        // put that function's decisions where they are now; otherwise its
        // keys name other text, and the function waits for the row to run again.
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

    /// <summary>Private rejection counts over the same current reports as
    /// diagnostics. A workspace copy from another edit gets no measurement.</summary>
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

    /// <summary>Refresh closed reports with one current run per target.</summary>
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
        catch (Exception) { }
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

    /// <summary>The rows for <paramref name="asked"/>: those named before for
    /// the same hash, and Z3's answer for the rest.</summary>
    private RowSuggestion.RowBatch SuggestedRows(
        IReadOnlyList<ModuleDecl> closure,
        IReadOnlyDictionary<string, IReadOnlyList<OutcomeKey>> asked,
        Dictionary<string, ulong> hashes)
    {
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

    /// <summary>
    /// Record each function's latest dead-outcome report (#1276) and
    /// re-publish the files they name, so a finding appears, moves or clears
    /// as its entry is answered. The open files of the functions the
    /// report's rows ran, before and after, are re-published too (review
    /// r4438958005): a caller's row credits its callee, so a new caller
    /// report can add or clear the callee's TRULIC3005.
    /// </summary>
    private void OnDeadOutcomes(IReadOnlyList<DeadOutcomeReport> reports) => RecordDeadOutcomes(reports, open: true);

    /// <summary>
    /// <see cref="OnDeadOutcomes"/> for the reports of open files, or, with
    /// <paramref name="open"/> false, of closed files run again over the
    /// workspace text (<see cref="RunClosedAgain"/>): each is kept only while
    /// its file is still open, or still closed, as it was run.
    /// </summary>
    private void RecordDeadOutcomes(IReadOnlyList<DeadOutcomeReport> reports, bool open, ClosedRun? owner = null)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        lock (_gate)
        {
            if (_disposed != 0) return;
            var credited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var report in reports)
            {
                // A file closed or invalidated meanwhile keeps nothing from
                // its shard, and one opened meanwhile nothing from a run
                // over the workspace text.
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

    /// <summary>The functions a report's rows ran: those whose outcomes a
    /// row took, and those it called.</summary>
    private static IEnumerable<string> Ran(DeadOutcomeReport report) =>
        report.Rows.SelectMany(row => row.Taken.Keys.Concat((row.Row.Calls ?? []).Select(call => call.Function)));

    /// <summary>
    /// The reports of <paramref name="filePath"/> whose entry still has the
    /// hash it was asked with: a function an edit changed, moved or deleted
    /// shows nothing until its entry is answered again.
    /// </summary>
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

    /// <summary>
    /// The dead outcomes (TRULIC3022, #1276) the editor's DeadOutcomes entries
    /// found in <paramref name="filePath"/>, as <c>trulic compile</c> reports
    /// them, for the server to merge into <c>textDocument/publishDiagnostics</c>.
    /// </summary>
    public IReadOnlyList<CompilerDiagnostic> DeadOutcomeDiagnosticsForFile(string filePath) =>
        [.. DeadOutcomeFindingsForFile(filePath).Select(f => f.Diagnostic)];

    /// <summary>
    /// The findings behind <see cref="DeadOutcomeDiagnosticsForFile"/>, each
    /// with the span of its dead code (<see cref="DeadOutcomeRule.Finding.End"/>),
    /// which the server greys.
    /// </summary>
    public IReadOnlyList<DeadOutcomeRule.Finding> DeadOutcomeFindingsForFile(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        return [.. CurrentDeadOutcomes(filePath).SelectMany(r => r.Findings)];
    }

    /// <summary>
    /// The current finding behind a TRULIC3022 diagnostic at
    /// (<paramref name="line"/>, <paramref name="column"/>) with
    /// <paramref name="message"/>, and the report it came from, or null when
    /// none is current. The quick fix reads it, so it removes exactly what
    /// Z3 proved dead.
    /// </summary>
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

    /// <summary>
    /// Record the tool-internal diagnostics from a discharge (generated-C#
    /// compile failures, encoder failures) for the file that triggered it,
    /// then re-publish that file's merged diagnostics so they reach the
    /// Problems panel. Semantic / contract diagnostics in the run are dropped
    /// here — they're already owned by the workspace's per-file analysis and
    /// the verify-result projection, so re-surfacing them would duplicate (and,
    /// since driver diagnostics carry no file, could mis-attribute) them.
    /// </summary>
    private void OnRunDiagnostics(string filePath, IReadOnlyList<CompilerDiagnostic> diagnostics)
    {
        var toolInternal = diagnostics.Where(d => IsToolInternal(d.Code)).ToList();
        lock (_gate)
        {
            if (toolInternal.Count == 0)
                _runDiagnosticsByFile.Remove(filePath);
            else
                _runDiagnosticsByFile[filePath] = toolInternal;
        }
        _onResultsChanged?.Invoke(filePath);
    }

    // Generated-code compile failures (TRULIC0001) and tool-internal encoder
    // failures (TRULIC8xxx) — the categories no per-file channel publishes.
    private static bool IsToolInternal(string code) =>
        code.StartsWith("TRULIC0", StringComparison.Ordinal) ||
        code.StartsWith("TRULIC8", StringComparison.Ordinal);

    /// <summary>
    /// Tool-internal diagnostics (generated-C# compile / encoder failures)
    /// recorded for <paramref name="filePath"/> by the most recent discharge,
    /// for the server to merge into <c>textDocument/publishDiagnostics</c>.
    /// </summary>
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

    /// <summary>
    /// Reuse a warm shard's instrumented execution stage to capture a mutation
    /// baseline covering <paramref name="runModuleNames"/> without a second
    /// baseline compile. Returns null when no warm shard covers the scope.
    /// </summary>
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

    /// <inheritdoc/>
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
#pragma warning disable VSTHRD002 // Synchronous IDisposable drains outside the coordinator lock.
        Task.WaitAll(pending);
#pragma warning restore VSTHRD002
    }
}
