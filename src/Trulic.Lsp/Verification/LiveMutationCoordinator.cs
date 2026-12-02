using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Runtime.Verification;
using Trulic.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Policy = Trulic.Lsp.MutationFeedbackPolicy;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Point-in-time live mutation status for one declaration, passed to
/// <see cref="MutationStatus.Describe"/>.
/// </summary>
internal sealed record LiveMutationSnapshot(
    Policy.LiveEvidenceState State,
    DocMutationCounts? Counts = null);

/// <summary>
/// Freshness inputs evaluated before publishing a batch result to the
/// declaration evidence store.
/// </summary>
internal sealed record LiveMutationPublishCheck(
    bool SameSnapshot,
    bool SameLogicHash,
    bool SameRowsHash,
    bool SameHostStamp);

/// <summary>
/// Workspace-scoped coordinator for idle live mutation feedback (#1463).
/// Tracks declaration-level in-memory evidence keyed by Logic Hash, Rows Hash,
/// effective mutation config fingerprint, and bound host C# content stamps;
/// invalidates precisely on edits, file changes, config reloads, and host C#
/// edits; keeps <see cref="OnWorkspaceChanged"/> O(1) on the edit lane by
/// reconciling lazily on hover or idle; runs checks off the edit lane on a
/// bounded worker pool separate from the SMT pool; cancels obsolete checks on
/// edit without stranding siblings; rejects stale results on publish and on
/// read; and drains admitted work on <see cref="Dispose"/>.
/// </summary>
internal sealed class LiveMutationCoordinator : IDisposable
{
    /// <summary>
    /// Idle delay after workspace activity before dispatching queued mutation
    /// batches. Derived from the root-system stage measurements in ADR-0046.
    /// </summary>
    internal static readonly TimeSpan DefaultIdleDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Bounded worker pool ceiling for concurrent live mutation batches,
    /// separate from the SMT pool. Derived from ADR-0046 measurements so live
    /// mutation leaves cores free for editor responsiveness and inline rows.
    /// </summary>
    internal static int DefaultMaxWorkers =>
        Math.Min(2, Math.Max(1, Environment.ProcessorCount / 4));

    private static readonly TimeSpan DisposeDrainBound = TimeSpan.FromSeconds(5);

    private readonly ILiveMutationExecutor _executor;
    private readonly TimeProvider _time;
    private readonly TimeSpan _idleDelay;
    private readonly int _maxWorkers;
    private readonly SemaphoreSlim _workerPool;
    private readonly Func<LiveMutationPublishCheck, bool> _publishGuard;
    private readonly Action<LiveMutationRunRecord>? _onBatchCompleted;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private readonly Dictionary<string, DeclarationEvidence> _evidence = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Logic, string Rows)> _lastHashes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _lastHostStamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _lastSeenHostStamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ((System.DateTime WrittenUtc, long Length)? Stamp, long Seq)> _pendingImplBuildStamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _lastImplToTargets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _lastHostReachableModules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _uriToModuleName = new(StringComparer.Ordinal);
    private readonly HashSet<string> _queuedTargets = new(StringComparer.Ordinal);
    private readonly List<InFlightBatch> _inFlight = [];
    private readonly HashSet<Task> _activeTasks = [];
    private readonly TaskCompletionSource _disposalCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private long _snapshotVersion;
    private long _changeGeneration;
    private long _idleTimerGeneration;
    private long _implStampSeq;
    private int _runnerLaunchesForTest;
    private string _lastConfigFingerprint = string.Empty;
    private string _lastSeenConfigFingerprint = string.Empty;
    private string? _lastRootPath;
    private string? _lastEditedModuleName;
    private TrulicWorkspace.WorkspaceAnalysisSnapshot? _latestSnapshot;
    private HashSet<string> _cachedClosureErrors = new(StringComparer.Ordinal);
    private TrulicWorkspace? _pendingWorkspace;
    private string? _pendingEditedUri;
    private bool _pendingCheckHostStamps;
    private bool _hasPendingBuildStamp;
    private (System.DateTime WrittenUtc, long Length)? _pendingBuildStamp;
    private long _pendingBuildStampSeq;
    private bool _reconcilePending;
    private ITimer? _idleTimer;
    private bool _initialized;
    private int _disposed;

    /// <summary>Optional test hook fired inside <see cref="ReconcileIfPending"/>
    /// after snapshot capture and before committing under <see cref="_gate"/>.</summary>
    internal Action? BeforeReconcileCommitForTest { get; set; }

    /// <summary>Optional test hook fired inside <see cref="OnIdleTimerFired"/>
    /// after planning and before taking <see cref="_gate"/> to dispatch.</summary>
    internal Action? BeforeIdleDispatchForTest { get; set; }

    /// <summary>Number of background batch runners admitted after planning.</summary>
    internal int RunnerLaunchesForTest => Volatile.Read(ref _runnerLaunchesForTest);

    public LiveMutationCoordinator(
        ILiveMutationExecutor executor,
        TimeProvider? timeProvider = null,
        TimeSpan? idleDelay = null,
        int? maxWorkers = null,
        Action<LiveMutationRunRecord>? onBatchCompleted = null,
        Func<LiveMutationPublishCheck, bool>? publishGuard = null)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _time = timeProvider ?? TimeProvider.System;
        _idleDelay = idleDelay ?? DefaultIdleDelay;
        if (_idleDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(idleDelay), "must be non-negative");
        _maxWorkers = maxWorkers ?? DefaultMaxWorkers;
        if (_maxWorkers <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxWorkers), "must be positive");
        _workerPool = new SemaphoreSlim(_maxWorkers, _maxWorkers);
        _onBatchCompleted = onBatchCompleted;
        _publishGuard = publishGuard ?? DefaultPublishGuard;
    }

    internal static bool DefaultPublishGuard(LiveMutationPublishCheck check) =>
        Policy.MutationFeedbackPolicyFunctions.IsFreshPublish(
            check.SameSnapshot, check.SameLogicHash, check.SameRowsHash, check.SameHostStamp);

    /// <summary>Completes once all admitted mutation work has finished and resources are released.</summary>
    internal Task DisposalCompleted => _disposalCompleted.Task;

    /// <summary>Completes once all currently running mutation tasks finish.</summary>
    internal Task WorkIdle
    {
        get
        {
            lock (_gate)
                return _activeTasks.Count == 0 ? Task.CompletedTask : Task.WhenAll(_activeTasks.ToArray());
        }
    }

    /// <summary>
    /// Seed initial workspace hashes and host stamps on startup without
    /// triggering a workspace-wide mutation sweep.
    /// </summary>
    public void Initialize(TrulicWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var snapshot = workspace.CaptureAnalysisSnapshot();
        var hashes = ComputeDeclarationHashes(snapshot.AnalyzedModules);
        var hostStamps = HostSourceStamps.ComputeForModules(snapshot.AnalyzedModules, snapshot.ModuleUris);
        var implToTargets = hostStamps.Count > 0
            ? ComputeImplToTargets(snapshot.AnalyzedModules, snapshot.ModuleUris, snapshot.RootPath)
            : new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var hostReachable = hostStamps.Count > 0
            ? ComputeHostReachableModules(snapshot.AnalyzedModules, snapshot.ModuleUris)
            : new HashSet<string>(StringComparer.Ordinal);
        var configFingerprint = ComputeConfigFingerprint(snapshot.ProjectConfig);
        var closureErrors = ComputeModulesWithClosureErrors(snapshot);

        lock (_gate)
        {
            if (_disposed != 0) return;
            _initialized = true;
            _pendingWorkspace = workspace;
            _latestSnapshot = snapshot;
            _cachedClosureErrors = closureErrors;
            _lastRootPath = snapshot.RootPath;
            _lastConfigFingerprint = configFingerprint;
            _lastSeenConfigFingerprint = configFingerprint;
            _reconcilePending = false;
            _pendingCheckHostStamps = false;
            _hasPendingBuildStamp = false;
            _pendingBuildStamp = null;
            _pendingBuildStampSeq = 0;
            _pendingEditedUri = null;
            _pendingImplBuildStamps.Clear();
            _lastHashes.Clear();
            foreach (var (target, entry) in hashes)
                _lastHashes[target] = entry;
            _lastHostStamps.Clear();
            _lastSeenHostStamps.Clear();
            foreach (var (path, stamp) in hostStamps)
            {
                _lastHostStamps[path] = stamp;
                _lastSeenHostStamps[path] = stamp;
            }
            _lastImplToTargets.Clear();
            foreach (var (path, targets) in implToTargets)
                _lastImplToTargets[path] = targets;
            _lastHostReachableModules.Clear();
            _lastHostReachableModules.UnionWith(hostReachable);
            UpdateUriModuleMapLocked(snapshot);
        }
    }

    /// <summary>
    /// Record workspace activity on the edit lane in O(1) time: cancel
    /// affected in-flight batches synchronously, re-queue their targets so no
    /// sibling strands, advance the snapshot version, and arm the idle timer.
    /// Full hash/closure/host reconciliation runs lazily off the edit lane on
    /// idle or on hover read.
    /// </summary>
    public void OnWorkspaceChanged(
        TrulicWorkspace workspace,
        string? editedUri = null,
        bool checkHostStamps = false)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        if (Volatile.Read(ref _disposed) != 0) return;

        var editedModuleName = editedUri is not null
            ? workspace.GetDocumentModule(editedUri)?.Name
            : null;
        // Capture the build-results stamp at change arrival for host/config
        // notifications so a fresh build written before lazy reconciliation
        // runs is never falsely superseded.
        var captureBuildStamp = checkHostStamps || editedUri is null;
        var buildStampAtEvent = captureBuildStamp
            ? MutationStatus.BuildResultsFileStamp(workspace.RootPath)
            : null;
        var configFingerprintAtEvent = captureBuildStamp
            ? ComputeConfigFingerprint(workspace.ProjectConfig)
            : null;

        List<string>? pathsToCheck = null;
        if (checkHostStamps)
        {
            lock (_gate)
            {
                if (_disposed != 0) return;
                if (_lastSeenHostStamps.Count > 0 || _lastHostStamps.Count > 0)
                {
                    pathsToCheck = _lastSeenHostStamps.Keys
                        .Union(_lastHostStamps.Keys, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
            }
        }
        var eventHostStamps = pathsToCheck is { Count: > 0 }
            ? HostSourceStamps.ComputeForPaths(pathsToCheck)
            : null;

        List<CancellationTokenSource> toCancel = [];

        lock (_gate)
        {
            if (_disposed != 0) return;

            if (editedModuleName is null && editedUri is not null)
                _uriToModuleName.TryGetValue(editedUri, out editedModuleName);

            _snapshotVersion++;
            _changeGeneration++;
            _pendingWorkspace = workspace;
            _reconcilePending = true;
            _pendingCheckHostStamps |= checkHostStamps;
            _pendingEditedUri = editedUri;

            if (eventHostStamps is not null && pathsToCheck is not null)
            {
                foreach (var path in pathsToCheck)
                {
                    var hasCurrent = eventHostStamps.TryGetValue(path, out var currentStamp);
                    var hasPrior = _lastSeenHostStamps.TryGetValue(path, out var priorStamp);
                    if (hasCurrent && (!hasPrior || !string.Equals(priorStamp, currentStamp, StringComparison.Ordinal)))
                    {
                        _lastSeenHostStamps[path] = currentStamp!;
                        _pendingImplBuildStamps[path] = (buildStampAtEvent, ++_implStampSeq);
                    }
                    else if (!hasCurrent && hasPrior)
                    {
                        _lastSeenHostStamps.Remove(path);
                        _pendingImplBuildStamps[path] = (buildStampAtEvent, ++_implStampSeq);
                    }
                }
            }

            if (captureBuildStamp)
            {
                var configMoved = configFingerprintAtEvent is not null
                    && !string.Equals(configFingerprintAtEvent, _lastSeenConfigFingerprint, StringComparison.Ordinal);
                if (configMoved)
                    _lastSeenConfigFingerprint = configFingerprintAtEvent!;
                if (configMoved || !_hasPendingBuildStamp)
                {
                    _pendingBuildStamp = buildStampAtEvent;
                    _pendingBuildStampSeq = configMoved ? ++_implStampSeq : 0;
                    _hasPendingBuildStamp = true;
                }
            }

            // Cancel any in-flight batch whose scope includes the edited module
            // (or all batches on config/host/multi-file/unparsed changes), and
            // re-queue every cancelled target so no sibling strands in Checking.
            foreach (var batch in _inFlight)
            {
                if (editedModuleName is null
                    || checkHostStamps
                    || batch.RunModuleNames.Contains(editedModuleName))
                {
                    toCancel.Add(batch.Cts);
                    RequeueBatchTargetsLocked(batch.Targets);
                }
            }

            ResetIdleTimerLocked();
        }

        foreach (var cts in toCancel)
            SafeCancel(cts);
    }

    /// <summary>
    /// Handle a watched host <c>.cs</c> file change by checking bound impl
    /// content stamps and invalidating affected declarations.
    /// </summary>
    public void OnHostFileChanged(TrulicWorkspace workspace, string fullPath)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(fullPath);
        OnWorkspaceChanged(workspace, editedUri: null, checkHostStamps: true);
    }

    /// <summary>
    /// Whether a host C# or <c>trulic.json</c> change has invalidated
    /// <paramref name="moduleName"/>.<paramref name="declarationName"/> since
    /// the current <c>.trulic/mutation-results.json</c> on disk was written.
    /// </summary>
    public bool IsBuildResultSuperseded(
        TrulicWorkspace workspace,
        string moduleName,
        string declarationName)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(moduleName);
        ArgumentNullException.ThrowIfNull(declarationName);

        ReconcileIfPending(workspace);
        var target = moduleName + "." + declarationName;
        DeclarationEvidence? stored;
        lock (_gate)
        {
            _evidence.TryGetValue(target, out stored);
        }
        if (stored is null)
            return false;

        if (stored.SupersededBuildStamp is { } stamp)
        {
            var currentBuildStamp = MutationStatus.BuildResultsFileStamp(workspace.RootPath);
            if (currentBuildStamp is { } now && now == stamp)
                return true;
        }

        if (stored.HostStamps.Count > 0 && !HostSourceStamps.MatchesOnDisk(stored.HostStamps))
            return true;

        return false;
    }

    /// <summary>
    /// Read the current live mutation status for
    /// <paramref name="moduleName"/>.<paramref name="declarationName"/>,
    /// reconciling pending edits lazily, surfacing unavailable states even for
    /// unedited declarations, and enforcing freshness on read against current
    /// hashes, config, and host impl files on disk.
    /// </summary>
    public LiveMutationSnapshot GetLiveEvidence(
        TrulicWorkspace workspace,
        string moduleName,
        string declarationName,
        VerificationStateStore? states = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(moduleName);
        ArgumentNullException.ThrowIfNull(declarationName);

        ReconcileIfPending(workspace);

        var hasRoot = !string.IsNullOrEmpty(workspace.RootPath);
        var folderModuleNames = workspace.ProjectConfig?.ModuleNames?.Mode == ModuleNamesMode.Folders;

        HashSet<string> closureErrors;
        DeclarationEvidence? stored;
        var target = moduleName + "." + declarationName;
        lock (_gate)
        {
            closureErrors = _cachedClosureErrors;
            _evidence.TryGetValue(target, out stored);
        }

        // If Initialize was never called, compute closure errors from the live workspace.
        if (!_initialized)
            closureErrors = ComputeModulesWithClosureErrors(workspace.CaptureAnalysisSnapshot());

        var hasClosureErrors = closureErrors.Contains(moduleName);
        var ownRowsFailed = states is not null && HasFailedOwnVerifyRows(workspace, moduleName, declarationName, states);

        var admission = Policy.MutationFeedbackPolicyFunctions.DecideAdmission(
            hasRoot, folderModuleNames, hasClosureErrors, ownRowsFailed);
        if (admission is not Policy.AdmissionKind.Variants.Admit)
            return new LiveMutationSnapshot(ToUnavailableState(admission));

        if (stored is null)
            return new LiveMutationSnapshot(Policy.LiveEvidenceState.Unmeasured);

        // Verify freshness on read: hashes, effective mutation config, and
        // bound host impl content on disk must still match.
        var analyzed = workspace.GetAnalyzedModules();
        var current = MutationStatus.CurrentHashes(analyzed, target);
        var currentConfig = ComputeConfigFingerprint(workspace.ProjectConfig);
        if (current is not var (logic, rows)
            || !string.Equals(stored.LogicHash, logic, StringComparison.Ordinal)
            || !string.Equals(stored.RowsHash, rows, StringComparison.Ordinal)
            || !string.Equals(stored.ConfigFingerprint, currentConfig, StringComparison.Ordinal))
        {
            return new LiveMutationSnapshot(Policy.LiveEvidenceState.Pending);
        }

        if (stored.HostStamps.Count > 0 && !HostSourceStamps.MatchesOnDisk(stored.HostStamps))
        {
            return new LiveMutationSnapshot(Policy.LiveEvidenceState.Pending);
        }

        if (stored.State is Policy.LiveEvidenceState.Variants.Current && stored.Counts is null)
            return new LiveMutationSnapshot(Policy.LiveEvidenceState.Pending);

        return new LiveMutationSnapshot(stored.State, stored.Counts);
    }

    private void ReconcileIfPending(TrulicWorkspace? workspace)
    {
        while (true)
        {
            TrulicWorkspace? targetWorkspace;
            string? editedUri;
            bool checkHostStamps;
            bool hasCapturedBuildStamp;
            (System.DateTime WrittenUtc, long Length)? capturedBuildStamp;
            long capturedBuildStampSeq;
            Dictionary<string, ((System.DateTime WrittenUtc, long Length)? Stamp, long Seq)> capturedImplBuildStamps;
            HashSet<string> priorModuleNames;
            bool needInitialSeed;
            long capturedGen;
            HashSet<string> knownImplPaths;

            lock (_gate)
            {
                if (_disposed != 0) return;
                if (!_reconcilePending && _initialized) return;
                targetWorkspace = workspace ?? _pendingWorkspace;
                if (targetWorkspace is null) return;
                capturedGen = _changeGeneration;
                editedUri = _pendingEditedUri;
                checkHostStamps = _pendingCheckHostStamps;
                hasCapturedBuildStamp = _hasPendingBuildStamp;
                capturedBuildStamp = _pendingBuildStamp;
                capturedBuildStampSeq = _pendingBuildStampSeq;
                capturedImplBuildStamps = new Dictionary<string, ((System.DateTime WrittenUtc, long Length)? Stamp, long Seq)>(
                    _pendingImplBuildStamps,
                    StringComparer.OrdinalIgnoreCase);
                priorModuleNames = _latestSnapshot is { } prevSnap
                    ? prevSnap.AnalyzedModules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal)
                    : new HashSet<string>(StringComparer.Ordinal);
                needInitialSeed = !_initialized;
                knownImplPaths = new HashSet<string>(_lastHostStamps.Keys, StringComparer.OrdinalIgnoreCase);
            }

            var snapshot = targetWorkspace.CaptureAnalysisSnapshot();
            var currentHashes = ComputeDeclarationHashes(snapshot.AnalyzedModules);
            var configFingerprint = ComputeConfigFingerprint(snapshot.ProjectConfig);
            var boundImplFiles = LiveMutationPlanner.BoundImplFilesOf(snapshot.AnalyzedModules, snapshot.ModuleUris);
            var implSetChanged = boundImplFiles.Count != knownImplPaths.Count
                || boundImplFiles.Any(p => !knownImplPaths.Contains(p));
            var moduleNamesChanged = needInitialSeed
                || snapshot.AnalyzedModules.Count != priorModuleNames.Count
                || snapshot.AnalyzedModules.Any(m => !priorModuleNames.Contains(m.Name));

            // Only hash host impl files on disk when a host/config event asked for
            // it, on initial seed, or when bound impl paths changed.
            Dictionary<string, string>? computedHostStamps = null;
            Dictionary<string, HashSet<string>>? computedImplToTargets = null;
            if (checkHostStamps || needInitialSeed || implSetChanged)
            {
                computedHostStamps = HostSourceStamps.ComputeForPaths(boundImplFiles);
                computedImplToTargets = computedHostStamps.Count > 0
                    ? ComputeImplToTargets(snapshot.AnalyzedModules, snapshot.ModuleUris, snapshot.RootPath)
                    : new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            }

            // Compute host-reachable modules off _gate so comment-only edits
            // never parse `.impl.cs` files under the edit-lane lock.
            HashSet<string>? computedHostReachable = null;
            if (checkHostStamps || needInitialSeed || implSetChanged || moduleNamesChanged)
            {
                computedHostReachable = boundImplFiles.Count > 0
                    ? ComputeHostReachableModules(snapshot.AnalyzedModules, snapshot.ModuleUris)
                    : new HashSet<string>(StringComparer.Ordinal);
            }

            var editedModuleName = ResolveEditedModuleName(snapshot, editedUri);
            var modulesWithClosureErrors = ComputeModulesWithClosureErrors(snapshot);
            var buildStamp = hasCapturedBuildStamp
                ? capturedBuildStamp
                : MutationStatus.BuildResultsFileStamp(snapshot.RootPath);

            BeforeReconcileCommitForTest?.Invoke();

            List<CancellationTokenSource> toCancel = [];
            var retryNeeded = false;

            lock (_gate)
            {
                if (_disposed != 0) return;

                // Another edit or host-file notification arrived while we were
                // computing hashes/stamps off the lock: discard this stale pass
                // and re-loop so no notification or stamp is ever dropped.
                if (_changeGeneration != capturedGen)
                {
                    retryNeeded = true;
                }
                else
                {
                    var currentHostStamps = computedHostStamps
                        ?? new Dictionary<string, string>(_lastHostStamps, StringComparer.OrdinalIgnoreCase);

                    if (!_initialized)
                    {
                        _initialized = true;
                        _lastRootPath = snapshot.RootPath;
                        _lastConfigFingerprint = configFingerprint;
                        _lastSeenConfigFingerprint = configFingerprint;
                        foreach (var (k, v) in currentHostStamps)
                        {
                            _lastHostStamps[k] = v;
                            _lastSeenHostStamps[k] = v;
                        }
                    }

                    var rootChanged = !string.Equals(_lastRootPath, snapshot.RootPath, StringComparison.Ordinal);
                    var configChanged = !string.Equals(_lastConfigFingerprint, configFingerprint, StringComparison.Ordinal);

                    var changedImplPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (computedHostStamps is not null && !HostSourceStamps.Matches(_lastHostStamps, currentHostStamps))
                    {
                        foreach (var (path, stamp) in currentHostStamps)
                        {
                            if (!_lastHostStamps.TryGetValue(path, out var prior)
                                || !string.Equals(prior, stamp, StringComparison.Ordinal))
                                changedImplPaths.Add(path);
                        }
                        foreach (var path in _lastHostStamps.Keys)
                        {
                            if (!currentHostStamps.ContainsKey(path))
                                changedImplPaths.Add(path);
                        }
                    }

                    var invalidated = new HashSet<string>(StringComparer.Ordinal);
                    var buildSupersededStamps = new Dictionary<string, ((System.DateTime WrittenUtc, long Length)? Stamp, long Seq)>(StringComparer.Ordinal);
                    void RecordSuperseded(string target, (System.DateTime WrittenUtc, long Length)? stamp, long seq)
                    {
                        if (!buildSupersededStamps.TryGetValue(target, out var existing) || seq >= existing.Seq)
                            buildSupersededStamps[target] = (stamp, seq);
                    }
                    var changedModules = new HashSet<string>(StringComparer.Ordinal);
                    var changedHostModules = new HashSet<string>(StringComparer.Ordinal);
                    var hostModuleNames = snapshot.AnalyzedModules
                        .Where(m => m.ImplPaths.Count > 0)
                        .Select(m => m.Name)
                        .ToHashSet(StringComparer.Ordinal);
                    var moduleIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (var i = 0; i < snapshot.AnalyzedModules.Count; i++)
                        moduleIndexByName.TryAdd(snapshot.AnalyzedModules[i].Name, i);

                    foreach (var (target, hashes) in currentHashes)
                    {
                        var mod = LiveMutationPlanner.ResolveModuleName(target, moduleIndexByName);
                        var hashMoved = !_lastHashes.TryGetValue(target, out var prior)
                            || !string.Equals(prior.Logic, hashes.Logic, StringComparison.Ordinal)
                            || !string.Equals(prior.Rows, hashes.Rows, StringComparison.Ordinal);

                        if (rootChanged || configChanged || hashMoved)
                        {
                            invalidated.Add(target);
                            if (configChanged)
                                RecordSuperseded(target, buildStamp, capturedBuildStampSeq);
                            if (mod is not null)
                            {
                                changedModules.Add(mod);
                                if (hostModuleNames.Contains(mod))
                                    changedHostModules.Add(mod);
                            }
                        }
                        else if (_evidence.TryGetValue(target, out var existing)
                            && existing.State is Policy.LiveEvidenceState.Variants.UnavailableClosureErrors
                            && mod is not null
                            && !modulesWithClosureErrors.Contains(mod))
                        {
                            // A closure error cleared while hashes stayed identical: re-admit.
                            invalidated.Add(target);
                        }
                        else if (mod is not null
                            && modulesWithClosureErrors.Contains(mod)
                            && _evidence.TryGetValue(target, out var prevEvidence)
                            && prevEvidence.State is not Policy.LiveEvidenceState.Variants.UnavailableClosureErrors)
                        {
                            invalidated.Add(target);
                        }
                    }

                    // Expand invalidation for host C# changes (impl files or host module rows),
                    // applying the build stamp captured when each changed impl file's bytes moved.
                    if (changedImplPaths.Count > 0)
                    {
                        foreach (var changedPath in changedImplPaths)
                        {
                            ((System.DateTime WrittenUtc, long Length)? Stamp, long Seq) implEntry =
                                capturedImplBuildStamps.TryGetValue(changedPath, out var captured)
                                    ? captured
                                    : (buildStamp, 0L);

                            if (computedImplToTargets is not null
                                && computedImplToTargets.TryGetValue(changedPath, out var currentTargets))
                            {
                                foreach (var target in currentTargets)
                                {
                                    invalidated.Add(target);
                                    RecordSuperseded(target, implEntry.Stamp, implEntry.Seq);
                                }
                            }

                            if (_lastImplToTargets.TryGetValue(changedPath, out var priorTargets))
                            {
                                foreach (var target in priorTargets)
                                {
                                    invalidated.Add(target);
                                    RecordSuperseded(target, implEntry.Stamp, implEntry.Seq);
                                }
                            }

                            foreach (var (target, existing) in _evidence)
                            {
                                if (existing.HostStamps is { Count: > 0 } stamps
                                    && stamps.Keys.Any(k => string.Equals(k, changedPath, StringComparison.OrdinalIgnoreCase)))
                                {
                                    invalidated.Add(target);
                                    RecordSuperseded(target, implEntry.Stamp, implEntry.Seq);
                                }
                            }
                        }
                    }

                    if (changedHostModules.Count > 0)
                    {
                        var hostModuleAffected = LiveMutationPlanner.AffectedByHostChanges(
                            snapshot.AnalyzedModules,
                            snapshot.ModuleUris,
                            snapshot.RootPath,
                            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                            changedHostModules);
                        foreach (var target in hostModuleAffected)
                        {
                            invalidated.Add(target);
                            RecordSuperseded(target, buildStamp, 0L);
                        }
                    }

                    // Remove declarations that no longer exist, and record their prior
                    // modules so deleting a C#-called Trulic helper invalidates
                    // host-scoped declarations that depended on it.
                    var removedTargets = _lastHashes.Keys
                        .Where(k => !currentHashes.ContainsKey(k))
                        .ToList();
                    if (removedTargets.Count > 0 && _latestSnapshot is { } priorSnapshot)
                    {
                        var priorSnapModules = priorSnapshot.AnalyzedModules
                            .Select(m => m.Name)
                            .ToHashSet(StringComparer.Ordinal);
                        foreach (var removed in removedTargets)
                        {
                            if (MutationScope.ResolveModuleName(removed, priorSnapModules.Contains) is { } removedMod)
                                changedModules.Add(removedMod);
                        }
                    }
                    foreach (var removed in removedTargets)
                    {
                        _evidence.Remove(removed);
                        _queuedTargets.Remove(removed);
                    }

                    // Sibling host helper invalidation: if a pure module reachable from
                    // a host `.impl.cs` changed or was deleted, invalidate every surviving
                    // non-extern host-scoped declaration (whether live-tracked or build-only)
                    // so stale build verdicts cannot survive a deleted/edited C#-called helper.
                    var currentHostReachable = computedHostReachable
                        ?? new HashSet<string>(_lastHostReachableModules, StringComparer.Ordinal);
                    if (changedModules.Count > 0
                        && (changedModules.Overlaps(currentHostReachable)
                            || changedModules.Overlaps(_lastHostReachableModules)))
                    {
                        var externTargets = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var m in snapshot.AnalyzedModules)
                        {
                            foreach (var fn in m.Declarations.OfType<FunctionDecl>())
                            {
                                if (fn.Kind == FunctionKind.Extern)
                                    externTargets.Add(m.Name + "." + fn.Name);
                            }
                        }

                        foreach (var target in currentHashes.Keys)
                        {
                            if (externTargets.Contains(target))
                                continue;
                            var mod = LiveMutationPlanner.ResolveModuleName(target, moduleIndexByName);
                            var trackedHost = _evidence.TryGetValue(target, out var existing) && existing.HasHostCode;
                            if (trackedHost
                                || (mod is not null
                                    && (hostModuleNames.Contains(mod)
                                        || currentHostReachable.Contains(mod)
                                        || _lastHostReachableModules.Contains(mod))))
                            {
                                invalidated.Add(target);
                                RecordSuperseded(target, buildStamp, 0L);
                            }
                        }
                    }

                    // Advance snapshot version if reconciliation found new invalidations.
                    if (invalidated.Count > 0 || removedTargets.Count > 0 || rootChanged || configChanged)
                        _snapshotVersion++;

                    _latestSnapshot = snapshot;
                    _cachedClosureErrors = modulesWithClosureErrors;
                    _lastHostReachableModules.Clear();
                    _lastHostReachableModules.UnionWith(currentHostReachable);
                    _lastRootPath = snapshot.RootPath;
                    _lastConfigFingerprint = configFingerprint;
                    _lastSeenConfigFingerprint = configFingerprint;
                    _lastEditedModuleName = editedModuleName;
                    _reconcilePending = false;
                    _pendingCheckHostStamps = false;
                    _hasPendingBuildStamp = false;
                    _pendingBuildStamp = null;
                    _pendingBuildStampSeq = 0;
                    _pendingEditedUri = null;
                    _pendingImplBuildStamps.Clear();
                    _lastHashes.Clear();
                    foreach (var (target, entry) in currentHashes)
                        _lastHashes[target] = entry;
                    if (computedHostStamps is not null)
                    {
                        _lastHostStamps.Clear();
                        _lastSeenHostStamps.Clear();
                        foreach (var (path, stamp) in currentHostStamps)
                        {
                            _lastHostStamps[path] = stamp;
                            _lastSeenHostStamps[path] = stamp;
                        }
                    }
                    if (computedImplToTargets is not null)
                    {
                        _lastImplToTargets.Clear();
                        foreach (var (path, targets) in computedImplToTargets)
                            _lastImplToTargets[path] = targets;
                    }
                    UpdateUriModuleMapLocked(snapshot);

                    // Cancel any in-flight batches affected by newly-discovered invalidations,
                    // and re-queue unedited siblings so nothing strands in Checking.
                    var cancelSet = new HashSet<string>(invalidated, StringComparer.Ordinal);
                    cancelSet.UnionWith(removedTargets);
                    foreach (var batch in _inFlight)
                    {
                        if (rootChanged || configChanged || batch.Targets.Overlaps(cancelSet))
                        {
                            toCancel.Add(batch.Cts);
                            RequeueBatchTargetsLocked(batch.Targets);
                        }
                    }

                    var hasRoot = !string.IsNullOrEmpty(snapshot.RootPath);
                    var folderModuleNames = snapshot.ProjectConfig?.ModuleNames?.Mode == ModuleNamesMode.Folders;

                    foreach (var target in invalidated)
                    {
                        if (!currentHashes.TryGetValue(target, out var hashes))
                            continue;
                        var moduleName = LiveMutationPlanner.ResolveModuleName(target, moduleIndexByName);
                        var hasClosureErrors = moduleName is null || modulesWithClosureErrors.Contains(moduleName);
                        var admission = Policy.MutationFeedbackPolicyFunctions.DecideAdmission(
                            hasRoot, folderModuleNames, hasClosureErrors, ownRowsFailed: false);

                        var priorEvidence = _evidence.GetValueOrDefault(target);
                        var supersededStamp = buildSupersededStamps.TryGetValue(target, out var supersededEntry)
                            ? supersededEntry.Stamp
                            : priorEvidence?.SupersededBuildStamp;
                        var hasHostCode = priorEvidence?.HasHostCode ?? false;

                        if (admission is Policy.AdmissionKind.Variants.Admit)
                        {
                            _evidence[target] = new DeclarationEvidence(
                                Policy.LiveEvidenceState.Pending,
                                hashes.Logic,
                                hashes.Rows,
                                configFingerprint,
                                new Dictionary<string, string>(StringComparer.Ordinal),
                                Counts: null,
                                _snapshotVersion,
                                hasHostCode,
                                supersededStamp,
                                ConsecutiveFaults: 0);
                            _queuedTargets.Add(target);
                        }
                        else
                        {
                            _queuedTargets.Remove(target);
                            _evidence[target] = new DeclarationEvidence(
                                ToUnavailableState(admission),
                                hashes.Logic,
                                hashes.Rows,
                                configFingerprint,
                                new Dictionary<string, string>(StringComparer.Ordinal),
                                Counts: null,
                                _snapshotVersion,
                                hasHostCode,
                                supersededStamp,
                                ConsecutiveFaults: 0);
                        }
                    }

                    // Ensure any already-queued target (e.g. re-queued sibling from a
                    // cancelled batch) still passes admission; otherwise move it to
                    // Unavailable rather than stranding it in Pending.
                    foreach (var queued in _queuedTargets.ToList())
                    {
                        if (!currentHashes.TryGetValue(queued, out var hashes))
                        {
                            _queuedTargets.Remove(queued);
                            _evidence.Remove(queued);
                            continue;
                        }
                        var moduleName = LiveMutationPlanner.ResolveModuleName(queued, moduleIndexByName);
                        var hasClosureErrors = moduleName is null || modulesWithClosureErrors.Contains(moduleName);
                        var admission = Policy.MutationFeedbackPolicyFunctions.DecideAdmission(
                            hasRoot, folderModuleNames, hasClosureErrors, ownRowsFailed: false);
                        if (admission is not Policy.AdmissionKind.Variants.Admit)
                        {
                            _queuedTargets.Remove(queued);
                            var prior = _evidence.GetValueOrDefault(queued);
                            _evidence[queued] = new DeclarationEvidence(
                                ToUnavailableState(admission),
                                hashes.Logic,
                                hashes.Rows,
                                configFingerprint,
                                new Dictionary<string, string>(StringComparer.Ordinal),
                                Counts: null,
                                _snapshotVersion,
                                prior?.HasHostCode ?? false,
                                prior?.SupersededBuildStamp,
                                ConsecutiveFaults: 0);
                        }
                    }
                }
            }

            foreach (var cts in toCancel)
                SafeCancel(cts);

            if (!retryNeeded)
                return;
        }
    }

    private void RequeueBatchTargetsLocked(HashSet<string> batchTargets)
    {
        foreach (var target in batchTargets)
        {
            if (_evidence.TryGetValue(target, out var existing)
                && existing.State is Policy.LiveEvidenceState.Variants.Pending
                    or Policy.LiveEvidenceState.Variants.Checking)
            {
                _evidence[target] = existing with
                {
                    State = Policy.LiveEvidenceState.Pending,
                    SnapshotVersion = _snapshotVersion,
                };
                _queuedTargets.Add(target);
            }
        }
    }

    private void UpdateUriModuleMapLocked(TrulicWorkspace.WorkspaceAnalysisSnapshot snapshot)
    {
        _uriToModuleName.Clear();
        for (var i = 0; i < snapshot.AnalyzedModules.Count && i < snapshot.ModuleUris.Count; i++)
            _uriToModuleName[snapshot.ModuleUris[i]] = snapshot.AnalyzedModules[i].Name;
    }

    private void ResetIdleTimerLocked()
    {
        DisposeIdleTimerLocked();
        var timerGen = ++_idleTimerGeneration;
        _idleTimer = _time.CreateTimer(
            static state =>
            {
                var (owner, gen) = ((LiveMutationCoordinator, long))state!;
                owner.OnIdleTimerFired(gen);
            },
            (this, timerGen),
            _idleDelay,
            Timeout.InfiniteTimeSpan);
    }

    private void DisposeIdleTimerLocked()
    {
        _idleTimer?.Dispose();
        _idleTimer = null;
    }

    private void OnIdleTimerFired(long timerGen)
    {
        ReconcileIfPending(workspace: null);

        TrulicWorkspace.WorkspaceAnalysisSnapshot? snapshot;
        HashSet<string> targetsToRun;
        long snapshotVersion;
        string? editedModuleName;
        string configFingerprint;

        lock (_gate)
        {
            if (_disposed != 0) return;
            // If a newer edit re-armed the idle timer while ReconcileIfPending
            // was running, leave that newer timer intact and let it dispatch.
            if (timerGen != _idleTimerGeneration || _reconcilePending)
                return;
            DisposeIdleTimerLocked();
            if (_queuedTargets.Count == 0 || _latestSnapshot is null)
                return;

            snapshot = _latestSnapshot;
            targetsToRun = new HashSet<string>(_queuedTargets, StringComparer.Ordinal);
            _queuedTargets.Clear();
            snapshotVersion = _snapshotVersion;
            editedModuleName = _lastEditedModuleName;
            configFingerprint = _lastConfigFingerprint;

            // Bind every dequeued target to this snapshot version so targets
            // queued before an unrelated edit publish cleanly, while any later
            // edit to a target advances its SnapshotVersion and rejects this batch.
            foreach (var target in targetsToRun)
            {
                if (_evidence.TryGetValue(target, out var pending))
                    _evidence[target] = pending with { SnapshotVersion = snapshotVersion };
            }
        }

        var planStart = Stopwatch.GetTimestamp();
        var planned = LiveMutationPlanner.Plan(
            snapshot.AnalyzedModules,
            snapshot.ModuleUris,
            snapshot.RootPath,
            targetsToRun,
            editedModuleName);
        var planMs = Stopwatch.GetElapsedTime(planStart).TotalMilliseconds;

        // Record HasHostCode from the plan immediately (before deferred host
        // batches wait on pure batches) and drop any unresolvable target so
        // nothing strands in Pending.
        var plannedByName = planned.ToDictionary(t => t.TargetFqn, StringComparer.Ordinal);
        BeforeIdleDispatchForTest?.Invoke();

        // Group into priority-ordered batches using the dogfooded SchedulingLane policy:
        // EditedPure -> AffectedPure -> EditedHost -> AffectedHost.
        var groupedBatches = planned
            .GroupBy(t => (
                Priority: PriorityRank(Policy.MutationFeedbackPolicyFunctions.SchedulingLane(t.InEditedFile, t.HasHostCode)),
                t.ScopeKey))
            .OrderBy(g => g.Key.Priority)
            .ThenBy(g => g.Key.ScopeKey, StringComparer.Ordinal)
            .Select(g => g.ToList())
            .ToList();

        var pureBatches = groupedBatches
            .Where(b => !b[0].HasHostCode)
            .ToList();
        var hostBatches = groupedBatches
            .Where(b => b[0].HasHostCode)
            .ToList();

        Task? runnerTask = null;
        lock (_gate)
        {
            if (_disposed != 0)
                return;

            foreach (var target in targetsToRun)
            {
                if (plannedByName.TryGetValue(target, out var targetPlan))
                {
                    if (_evidence.TryGetValue(target, out var ev) && ev.SnapshotVersion == snapshotVersion)
                        _evidence[target] = ev with { HasHostCode = targetPlan.HasHostCode };
                }
                else if (_evidence.TryGetValue(target, out var ev)
                    && ev.SnapshotVersion == snapshotVersion
                    && ev.State is Policy.LiveEvidenceState.Variants.Pending)
                {
                    _evidence.Remove(target);
                }
            }

            if (planned.Count == 0)
                return;

            // Register runnerTask in _activeTasks under the same lock that checks
            // _disposed so Dispose() never releases resources before seeing it.
            Interlocked.Increment(ref _runnerLaunchesForTest);
            runnerTask = Task.Run(() => RunBatchesAsync(
                snapshot, snapshotVersion, configFingerprint,
                pureBatches, hostBatches, planMs));
            _activeTasks.Add(runnerTask);
        }

        AttachTaskCleanup(runnerTask);
    }

    private async Task RunBatchesAsync(
        TrulicWorkspace.WorkspaceAnalysisSnapshot snapshot,
        long snapshotVersion,
        string configFingerprint,
        List<List<LiveMutationTarget>> pureBatches,
        List<List<LiveMutationTarget>> hostBatches,
        double planMs)
    {
        // Cap per-batch variant parallelism at 1 so overlapping batches across
        // concurrent snapshots never exceed _maxWorkers total variant workers.
        var pureTasks = pureBatches
            .Select((batch, idx) => ExecuteBatchAsync(
                snapshot, snapshotVersion, configFingerprint,
                batch, maxVariantParallelism: 1, idx == 0 ? planMs : 0.0))
            .ToList();
        if (pureTasks.Count > 0)
            await Task.WhenAll(pureTasks).ConfigureAwait(false);

        if (hostBatches.Count > 0)
        {
            var hostTasks = hostBatches
                .Select((batch, idx) => ExecuteBatchAsync(
                    snapshot, snapshotVersion, configFingerprint,
                    batch, maxVariantParallelism: 1, pureTasks.Count == 0 && idx == 0 ? planMs : 0.0))
                .ToList();
            await Task.WhenAll(hostTasks).ConfigureAwait(false);
        }
    }

    private async Task ExecuteBatchAsync(
        TrulicWorkspace.WorkspaceAnalysisSnapshot snapshot,
        long snapshotVersion,
        string configFingerprint,
        List<LiveMutationTarget> batchTargets,
        int maxVariantParallelism,
        double planMs)
    {
        var targetSet = batchTargets.Select(t => t.TargetFqn).ToHashSet(StringComparer.Ordinal);
        var hasHostCodeByTarget = batchTargets.ToDictionary(t => t.TargetFqn, t => t.HasHostCode, StringComparer.Ordinal);
        var runModuleNames = batchTargets[0].RunModuleNames;
        var boundImplFiles = batchTargets
            .SelectMany(t => t.BoundImplFiles)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        var initialHostStamps = HostSourceStamps.ComputeForPaths(boundImplFiles);

        CancellationTokenSource? batchCts = null;
        InFlightBatch? inFlight = null;
        var slotAcquired = false;
        try
        {
            lock (_gate)
            {
                if (_disposed != 0 || !AnyTargetStillAtSnapshotLocked(targetSet, snapshotVersion))
                    return;
                batchCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
                inFlight = new InFlightBatch(batchCts, targetSet, runModuleNames);
                _inFlight.Add(inFlight);
            }

            await _workerPool.WaitAsync(batchCts.Token).ConfigureAwait(false);
            slotAcquired = true;

            // Transition admitted targets from Pending -> Checking once a worker
            // slot is acquired.
            lock (_gate)
            {
                if (_disposed != 0 || !AnyTargetStillAtSnapshotLocked(targetSet, snapshotVersion))
                    return;
                foreach (var target in targetSet)
                {
                    if (_evidence.TryGetValue(target, out var current)
                        && current.SnapshotVersion == snapshotVersion)
                    {
                        _evidence[target] = current with
                        {
                            State = Policy.LiveEvidenceState.Checking,
                            HostStamps = initialHostStamps,
                            HasHostCode = hasHostCodeByTarget.GetValueOrDefault(target),
                        };
                    }
                }
            }

            var request = new LiveMutationBatchRequest(
                snapshotVersion,
                snapshot.RootPath,
                snapshot.ProjectConfig,
                snapshot.AnalyzedModules,
                snapshot.ModuleUris,
                batchTargets,
                runModuleNames,
                boundImplFiles,
                initialHostStamps,
                MaxVariantParallelism: Math.Max(1, maxVariantParallelism));

            var output = await _executor.ExecuteAsync(request, batchCts.Token).ConfigureAwait(false);

            // Reconcile any edit that arrived while executing so the publish
            // guard compares against the latest workspace hashes and snapshot.
            ReconcileIfPending(workspace: null);

            var publishStart = Stopwatch.GetTimestamp();
            var currentHostStamps = boundImplFiles.Count == 0
                ? initialHostStamps
                : HostSourceStamps.ComputeForPaths(boundImplFiles);
            var hostMatches = HostSourceStamps.Matches(initialHostStamps, currentHostStamps)
                && (output.BaselineHostStamps.Count == 0
                    || HostSourceStamps.MatchesOnDisk(output.BaselineHostStamps));

            var anyPublished = false;
            var needRetryTimer = false;
            lock (_gate)
            {
                if (_disposed != 0)
                    return;

                foreach (var target in targetSet)
                {
                    var hasMeasured = output.MeasuredHashes.TryGetValue(target, out var measuredHashes);
                    var sameSnapshot = _evidence.TryGetValue(target, out var storedEntry)
                        && storedEntry.SnapshotVersion == snapshotVersion
                        && string.Equals(_lastConfigFingerprint, configFingerprint, StringComparison.Ordinal);
                    var sameLogic = hasMeasured
                        && _lastHashes.TryGetValue(target, out var nowHashes)
                        && string.Equals(nowHashes.Logic, measuredHashes.Logic, StringComparison.Ordinal);
                    var sameRows = hasMeasured
                        && _lastHashes.TryGetValue(target, out var nowRows)
                        && string.Equals(nowRows.Rows, measuredHashes.Rows, StringComparison.Ordinal);

                    var check = new LiveMutationPublishCheck(sameSnapshot, sameLogic, sameRows, hostMatches);
                    if (!_publishGuard(check))
                    {
                        if (sameSnapshot && storedEntry is { State: Policy.LiveEvidenceState.Variants.Checking })
                        {
                            _evidence[target] = storedEntry with { State = Policy.LiveEvidenceState.Pending };
                            if (!hostMatches)
                            {
                                _queuedTargets.Add(target);
                                needRetryTimer = true;
                            }
                        }
                        continue;
                    }

                    var hasHostCode = hasHostCodeByTarget.GetValueOrDefault(target);
                    var supersededStamp = storedEntry?.SupersededBuildStamp;

                    if (output.BaselineUnavailable)
                    {
                        anyPublished = true;
                        _evidence[target] = new DeclarationEvidence(
                            Policy.LiveEvidenceState.UnavailableClosureErrors,
                            measuredHashes.Logic,
                            measuredHashes.Rows,
                            configFingerprint,
                            currentHostStamps,
                            Counts: null,
                            snapshotVersion,
                            hasHostCode,
                            supersededStamp,
                            ConsecutiveFaults: 0);
                    }
                    else if (output.SkippedDeclarations.Contains(target))
                    {
                        anyPublished = true;
                        _evidence[target] = new DeclarationEvidence(
                            Policy.LiveEvidenceState.UnavailableOwnRowsFailed,
                            measuredHashes.Logic,
                            measuredHashes.Rows,
                            configFingerprint,
                            currentHostStamps,
                            Counts: null,
                            snapshotVersion,
                            hasHostCode,
                            supersededStamp,
                            ConsecutiveFaults: 0);
                    }
                    else if (output.CountsByTarget.TryGetValue(target, out var measuredCounts))
                    {
                        anyPublished = true;
                        _evidence[target] = new DeclarationEvidence(
                            Policy.LiveEvidenceState.Current,
                            measuredHashes.Logic,
                            measuredHashes.Rows,
                            configFingerprint,
                            currentHostStamps,
                            Counts: measuredCounts,
                            snapshotVersion,
                            hasHostCode,
                            supersededStamp,
                            ConsecutiveFaults: 0);
                    }
                    else if (sameSnapshot && storedEntry is { State: Policy.LiveEvidenceState.Variants.Checking })
                    {
                        // Executor returned neither counts nor an unavailability signal;
                        // never fabricate "no variants".
                        _evidence[target] = storedEntry with { State = Policy.LiveEvidenceState.Pending };
                    }
                }

                if (needRetryTimer)
                {
                    // Do NOT overwrite _lastHostStamps here: mark a pending host
                    // reconcile so all declarations bound to the changed impl file
                    // (including siblings whose watcher notification arrives late)
                    // are invalidated and receive SupersededBuildStamp.
                    _changeGeneration++;
                    _reconcilePending = true;
                    _pendingCheckHostStamps = true;
                    if (!_hasPendingBuildStamp)
                    {
                        _pendingBuildStamp = MutationStatus.BuildResultsFileStamp(snapshot.RootPath);
                        _hasPendingBuildStamp = true;
                    }
                    ResetIdleTimerLocked();
                }
            }
            var publishMs = Stopwatch.GetElapsedTime(publishStart).TotalMilliseconds;

            _onBatchCompleted?.Invoke(new LiveMutationRunRecord(
                snapshotVersion,
                batchTargets.Select(t => t.TargetFqn).ToList(),
                output.CompiledModules,
                output.ExecutedRows,
                output.VariantExecutedRowCount,
                output.BaselineLoadCount,
                output.UsedWarmDriver,
                anyPublished,
                output.Timings with { PlanMs = planMs, PublishMs = publishMs }));
        }
        catch (OperationCanceledException) when (batchCts?.IsCancellationRequested == true)
        {
            // Cancelled by a superseding edit or Dispose; unedited siblings were
            // already re-queued under _gate before cancellation fired.
        }
#pragma warning disable CA1031 // Never strand targets in Checking or leak unobserved background faults.
        catch (Exception)
#pragma warning restore CA1031
        {
            lock (_gate)
            {
                if (_disposed == 0)
                {
                    var scheduledRetry = false;
                    foreach (var target in targetSet)
                    {
                        if (_evidence.TryGetValue(target, out var current)
                            && current.SnapshotVersion == snapshotVersion
                            && current.State is Policy.LiveEvidenceState.Variants.Checking)
                        {
                            if (current.ConsecutiveFaults < 1)
                            {
                                // One bounded retry for transient executor faults.
                                _evidence[target] = current with
                                {
                                    State = Policy.LiveEvidenceState.Pending,
                                    ConsecutiveFaults = current.ConsecutiveFaults + 1,
                                };
                                _queuedTargets.Add(target);
                                scheduledRetry = true;
                            }
                            else
                            {
                                // Retries exhausted: record an explicit terminal unavailable state
                                // so hover never shows "mutation pending" beside a stale build.
                                _evidence[target] = current with
                                {
                                    State = Policy.LiveEvidenceState.UnavailableCheckFailed,
                                    Counts = null,
                                    ConsecutiveFaults = current.ConsecutiveFaults + 1,
                                };
                                _queuedTargets.Remove(target);
                            }
                        }
                    }
                    if (scheduledRetry)
                        ResetIdleTimerLocked();
                }
            }
        }
        finally
        {
            if (slotAcquired)
                _workerPool.Release();
            if (inFlight is not null)
            {
                lock (_gate)
                {
                    _inFlight.Remove(inFlight);
                }
            }
            batchCts?.Dispose();
        }
    }

    private void AttachTaskCleanup(Task task)
    {
        _ = task.ContinueWith(
            (t, state) =>
            {
                var owner = (LiveMutationCoordinator)state!;
                lock (owner._gate)
                {
                    owner._activeTasks.Remove(t);
                }
            },
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        List<CancellationTokenSource> toCancel;
        Task drained;
        lock (_gate)
        {
            DisposeIdleTimerLocked();
            _queuedTargets.Clear();
            toCancel = _inFlight.Select(b => b.Cts).ToList();
            drained = _activeTasks.Count == 0
                ? Task.CompletedTask
                : Task.WhenAll(_activeTasks.ToArray());
        }

        SafeCancel(_disposeCts);
        foreach (var cts in toCancel)
            SafeCancel(cts);

#pragma warning disable VSTHRD002 // Bounded synchronous drain on IDisposable; resources release after drain.
        try { drained.Wait(DisposeDrainBound); }
        catch (AggregateException) { }
#pragma warning restore VSTHRD002

        if (drained.IsCompleted)
            ReleaseResources();
        else
            _ = drained.ContinueWith(
                _ => ReleaseResources(),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
    }

    private void ReleaseResources()
    {
        try
        {
            _disposeCts.Dispose();
            _workerPool.Dispose();
            _executor.Dispose();
            _disposalCompleted.TrySetResult();
        }
        catch (Exception ex)
        {
            _disposalCompleted.TrySetException(ex);
            throw;
        }
    }

    private static bool HasFailedOwnVerifyRows(
        TrulicWorkspace workspace,
        string moduleName,
        string declarationName,
        VerificationStateStore states)
    {
        var uri = workspace.GetUriForModule(moduleName);
        if (uri is null) return false;
        var module = workspace.GetDocumentModule(uri);
        if (module is null) return false;

        foreach (var decl in module.Declarations)
        {
            if (!string.Equals(LogicHasher.DeclName(decl), declarationName, StringComparison.Ordinal))
                continue;

            switch (decl)
            {
                case FunctionDecl fn:
                    if (HasFailedRows(uri, fn.Name, fn.VerifyBlocks, states))
                        return true;
                    break;
                case TypeAliasDecl alias:
                    if (HasFailedRows(uri, alias.Name, alias.VerifyBlocks, states, isAlias: true))
                        return true;
                    break;
                case ShapeDecl shape when shape.Transitions is not null:
                    if (HasFailedRows(uri, shape.Name, shape.Transitions.VerifyBlocks, states))
                        return true;
                    break;
                case EntityDecl entity when entity.Transitions is not null:
                    if (HasFailedRows(uri, entity.Name, entity.Transitions.VerifyBlocks, states))
                        return true;
                    break;
                case UnionDecl union when union.Transitions is not null:
                    if (HasFailedRows(uri, union.Name, union.Transitions.VerifyBlocks, states))
                        return true;
                    break;
            }
        }

        return false;
    }

    private static bool HasFailedRows(
        string uri,
        string ownerName,
        IReadOnlyList<VerifyBlock> blocks,
        VerificationStateStore states,
        bool isAlias = false)
    {
        foreach (var block in blocks)
        {
            for (var i = 0; i < block.Assertions.Count; i++)
            {
                var entryName = isAlias
                    ? VerifyEntryNaming.AliasEntryName(ownerName, block.Name, i, block.Assertions.Count)
                    : VerifyEntryNaming.EntryName(ownerName, block.Name, i, block.Assertions.Count);
                if (states.TryGet(uri, entryName)?.State == VerificationState.Failed)
                    return true;
            }
        }
        return false;
    }

    private static Dictionary<string, HashSet<string>> ComputeImplToTargets(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        string? configDirectory)
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (modules.Count == 0 || !modules.Any(m => m.ImplPaths.Count > 0))
            return map;

        var absolutePaths = modulePaths.Select(VerificationPipeline.ResolveSourcePath).ToList();
        var hostNames = MutationScope.HostNamesOf(modules, modulePaths);
        for (var i = 0; i < modules.Count; i++)
        {
            var scope = MutationScope.Of(modules, modulePaths, absolutePaths, configDirectory, i, hostNames);
            var implFiles = LiveMutationPlanner.BoundImplFilesOf(scope.Modules, scope.ModulePaths);
            if (implFiles.Count == 0) continue;

            foreach (var decl in modules[i].Declarations)
            {
                if (LogicHasher.DeclName(decl) is not { } name) continue;
                var target = modules[i].Name + "." + name;
                foreach (var implPath in implFiles)
                {
                    if (!map.TryGetValue(implPath, out var set))
                        map[implPath] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(target);
                }
            }
        }
        return map;
    }

    private static HashSet<string> ComputeHostReachableModules(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths)
    {
        var hostNames = MutationScope.HostNamesOf(modules, modulePaths);
        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var m in modules)
            byName.TryAdd(m.Name, m);

        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<ModuleDecl>();
        for (var i = 0; i < modules.Count; i++)
        {
            if (modules[i].ImplPaths.Count == 0) continue;
            if (reachable.Add(modules[i].Name))
                pending.Push(modules[i]);
            foreach (var targetIdx in hostNames[i])
            {
                if (reachable.Add(modules[targetIdx].Name))
                    pending.Push(modules[targetIdx]);
            }
        }
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var imp in current.Imports)
            {
                if (byName.TryGetValue(imp.ModulePath, out var imported) && reachable.Add(imported.Name))
                    pending.Push(imported);
            }
        }
        return reachable;
    }

    private static int PriorityRank(Policy.SchedulePriority priority) => priority switch
    {
        Policy.SchedulePriority.Variants.EditedPure => 0,
        Policy.SchedulePriority.Variants.AffectedPure => 1,
        Policy.SchedulePriority.Variants.EditedHost => 2,
        Policy.SchedulePriority.Variants.AffectedHost => 3,
        _ => 4,
    };

    private static Policy.LiveEvidenceState ToUnavailableState(Policy.AdmissionKind admission) => admission switch
    {
        Policy.AdmissionKind.Variants.UnavailableNoRoot => Policy.LiveEvidenceState.UnavailableNoRoot,
        Policy.AdmissionKind.Variants.UnavailableFolderModuleNames => Policy.LiveEvidenceState.UnavailableFolderModuleNames,
        Policy.AdmissionKind.Variants.UnavailableClosureErrors => Policy.LiveEvidenceState.UnavailableClosureErrors,
        Policy.AdmissionKind.Variants.UnavailableOwnRowsFailed => Policy.LiveEvidenceState.UnavailableOwnRowsFailed,
        _ => throw new ArgumentOutOfRangeException(nameof(admission)),
    };

    private static Dictionary<string, (string Logic, string Rows)> ComputeDeclarationHashes(
        IReadOnlyList<ModuleDecl> modules)
    {
        var current = MutationStatus.CurrentHashes(modules);
        var map = new Dictionary<string, (string, string)>(current.Count, StringComparer.Ordinal);
        foreach (var (target, entry) in current)
            map[target] = (entry.Logic, entry.Rows);
        return map;
    }

    private static string ComputeConfigFingerprint(TrulicProjectConfig? config)
    {
        if (config is null) return string.Empty;
        var moduleNames = config.ModuleNames is { } mn
            ? $"{mn.Mode}|{mn.Root}|{mn.Prefix}"
            : "Declared";
        var diags = string.Join(";",
            config.Diagnostics
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"{kv.Key}={kv.Value}"));
        return $"{config.NamespacePrefix ?? ""}|{moduleNames}|{diags}";
    }

    private static string? ResolveEditedModuleName(
        TrulicWorkspace.WorkspaceAnalysisSnapshot snapshot,
        string? editedUri)
    {
        if (string.IsNullOrEmpty(editedUri)) return null;
        for (var i = 0; i < snapshot.ModuleUris.Count && i < snapshot.AnalyzedModules.Count; i++)
        {
            if (string.Equals(snapshot.ModuleUris[i], editedUri, StringComparison.Ordinal))
                return snapshot.AnalyzedModules[i].Name;
        }
        return null;
    }

    /// <summary>
    /// Every module whose own diagnostics or any transitively imported
    /// module's diagnostics carry an effective error (after <c>trulic.json</c>
    /// overrides), excluding TRULIC3005 (untaken outcome). Unparsed files that
    /// cause unresolved imports produce TRULIC2xxx errors on their importers.
    /// </summary>
    private static HashSet<string> ComputeModulesWithClosureErrors(
        TrulicWorkspace.WorkspaceAnalysisSnapshot snapshot)
    {
        var errored = new HashSet<string>(StringComparer.Ordinal);
        var moduleNames = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < snapshot.AnalyzedModules.Count && i < snapshot.ModuleUris.Count; i++)
        {
            var module = snapshot.AnalyzedModules[i];
            var uri = snapshot.ModuleUris[i];
            moduleNames.Add(module.Name);

            if (snapshot.DiagnosticsByUri.TryGetValue(uri, out var diags) && diags.Count > 0)
            {
                var effective = snapshot.ProjectConfig is null
                    ? diags
                    : TrulicProjectConfigLoader.ApplyOverrides(diags, snapshot.ProjectConfig);
                if (effective.Any(d =>
                    d.Severity == DiagnosticSeverity.Error
                    && d.Code != DiagnosticCodes.UntakenOutcome))
                {
                    errored.Add(module.Name);
                }
            }
        }

        bool added;
        do
        {
            added = false;
            foreach (var module in snapshot.AnalyzedModules)
            {
                if (errored.Contains(module.Name))
                {
                    foreach (var imp in module.Imports)
                        if (moduleNames.Contains(imp.ModulePath))
                            added |= errored.Add(imp.ModulePath);
                }
                else if (module.Imports.Any(imp => errored.Contains(imp.ModulePath)))
                {
                    added |= errored.Add(module.Name);
                }
            }
        }
        while (added);

        return errored;
    }

    private bool AnyTargetStillAtSnapshotLocked(HashSet<string> targetSet, long snapshotVersion)
    {
        foreach (var target in targetSet)
        {
            if (_evidence.TryGetValue(target, out var entry) && entry.SnapshotVersion == snapshotVersion)
                return true;
        }
        return false;
    }

    private static void SafeCancel(CancellationTokenSource cts)
    {
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private sealed record DeclarationEvidence(
        Policy.LiveEvidenceState State,
        string LogicHash,
        string RowsHash,
        string ConfigFingerprint,
        Dictionary<string, string> HostStamps,
        DocMutationCounts? Counts,
        long SnapshotVersion,
        bool HasHostCode,
        (System.DateTime WrittenUtc, long Length)? SupersededBuildStamp,
        int ConsecutiveFaults = 0);

    private sealed record InFlightBatch(
        CancellationTokenSource Cts,
        HashSet<string> Targets,
        IReadOnlySet<string> RunModuleNames);
}
