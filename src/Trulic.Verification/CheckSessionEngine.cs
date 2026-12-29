using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Text;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;

namespace Trulic.Verification;

internal sealed record SessionSnapshotCommit(
    CheckSnapshot PersistedSnapshot,
    IReadOnlyDictionary<string, string> ActualFileHashes,
    IReadOnlySet<string> FreshEntryKeys,
    bool IsFullOrAffectedSweep);

internal sealed class CheckSessionHooks
{
    public required Func<string, SnapshotLoadResult> LoadSnapshot { get; init; }

    public required Func<string, string, string, byte[], ParsedSource> ParseFile { get; init; }

    public required Action<string, SessionSnapshotCommit> SaveSnapshot { get; init; }

    public Action<string, CancellationToken>? BeforeExecute { get; init; }
}

internal sealed record SessionProjectStatus(
    string RootDirectory,
    DateTime LastAccessUtc,
    int CachedEntryCount,
    int CachedFileCount,
    int ActiveRequests,
    long CommittedGeneration);

/// <summary>
/// Long-lived in-memory verification session shared across separate CLI <c>trulic check</c> calls (#2116).
/// Isolates every project or worktree strictly by its canonical root directory, always reads disk files
/// (never unsaved editor buffers), caches content-addressed parsed sources and verified snapshots in memory,
/// and prevents stale, evicted, or superseded in-flight requests from overwriting newer verdicts.
/// </summary>
internal sealed class CheckSessionEngine
{
    private const int MaxCachedParsesPerProject = 512;

    private readonly ConcurrentDictionary<string, ProjectSession> _projects = new(StringComparer.Ordinal);
    private int _activeRequests;
    private long _lastActivityUtcTicks = DateTime.UtcNow.Ticks;

    public TimeSpan ProjectIdleTimeout { get; set; } = TimeSpan.FromMinutes(5);

    internal Action<string, CancellationToken>? DefaultBeforeExecuteHook { get; set; }

    public int ActiveRequests => Volatile.Read(ref _activeRequests);

    public DateTime LastActivityUtc => new(Volatile.Read(ref _lastActivityUtcTicks), DateTimeKind.Utc);

    public FocusedCheckResult RunProjectOnDisk(
        TrulicRoot system,
        FocusedCheckRequest request,
        CancellationToken cancellationToken,
        CheckTrustPolicy? trustPolicy = null,
        Stopwatch? sharedWatch = null,
        Action<string, CancellationToken>? beforeExecuteHook = null)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(request);

        var canonicalRoot = ProjectFolders.Canonical(system.Directory);
        var session = AcquireActiveSession(canonicalRoot);

        Interlocked.Increment(ref _activeRequests);
        Touch();
        try
        {
            var requestGeneration = session.NextGeneration();
            var hooks = new CheckSessionHooks
            {
                LoadSnapshot = session.LoadSnapshot,
                ParseFile = session.GetOrParse,
                SaveSnapshot = (dir, commit) =>
                    session.TryCommitSnapshot(dir, requestGeneration, commit),
                BeforeExecute = beforeExecuteHook ?? DefaultBeforeExecuteHook,
            };

            return FocusedCheck.RunProjectOnDisk(
                system, request, cancellationToken, trustPolicy, sharedWatch, hooks);
        }
        finally
        {
            session.ExitRequest();
            Interlocked.Decrement(ref _activeRequests);
            Touch();
        }
    }

    public SnapshotLoadResult LoadSnapshotFor(string projectDirectory)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        var canonicalRoot = ProjectFolders.Canonical(projectDirectory);
        if (_projects.TryGetValue(canonicalRoot, out var session))
            return session.LoadSnapshot(projectDirectory);
        return CheckSnapshotStore.Load(projectDirectory);
    }

    public IReadOnlyList<SessionProjectStatus> ListProjects() =>
        _projects.Values
            .Select(s => s.SnapshotStatus())
            .Where(s => s is not null)
            .Select(s => s!)
            .OrderBy(s => s.RootDirectory, StringComparer.Ordinal)
            .ToList();

    /// <summary>Atomically retires and removes the session for <paramref name="rootDirectory"/> and any workspace
    /// member projects beneath it so in-flight requests on retired sessions can no longer commit.</summary>
    public int EvictScope(string rootDirectory)
    {
        ArgumentNullException.ThrowIfNull(rootDirectory);
        var canonical = ProjectFolders.Canonical(rootDirectory);
        var removed = 0;
        foreach (var (key, session) in _projects)
        {
            if (!ProjectFolders.IsAtOrBelow(canonical, key))
                continue;
            session.MarkEvicted();
            if (_projects.TryRemove(new KeyValuePair<string, ProjectSession>(key, session)))
                removed++;
        }
        return removed;
    }

    public int EvictIdleProjects(DateTime utcNow)
    {
        var cutoff = utcNow - ProjectIdleTimeout;
        var evicted = 0;
        foreach (var (key, session) in _projects)
        {
            if (session.TryEvictIfIdleSince(cutoff)
                && _projects.TryRemove(new KeyValuePair<string, ProjectSession>(key, session)))
            {
                evicted++;
            }
        }
        return evicted;
    }

    public void ClearAll()
    {
        foreach (var (key, session) in _projects)
        {
            session.MarkEvicted();
            _projects.TryRemove(new KeyValuePair<string, ProjectSession>(key, session));
        }
    }

    private ProjectSession AcquireActiveSession(string canonicalRoot)
    {
        while (true)
        {
            var session = _projects.GetOrAdd(canonicalRoot, static dir => new ProjectSession(dir));
            if (session.TryEnterRequest())
                return session;
            // Session was concurrently evicted; remove stale entry if still mapped and retry.
            _projects.TryRemove(new KeyValuePair<string, ProjectSession>(canonicalRoot, session));
        }
    }

    private void Touch() => Volatile.Write(ref _lastActivityUtcTicks, DateTime.UtcNow.Ticks);

    private sealed class ProjectSession(string canonicalRoot)
    {
        private readonly object _commitLock = new();
        private readonly ConcurrentDictionary<(string CanonicalPath, string ContentHash), ParsedSource> _parsedCache = new();

        private long _nextGeneration;
        private long _committedGeneration;
        private int _activeRequests;
        private bool _evicted;
        private long _lastAccessUtcTicks = DateTime.UtcNow.Ticks;
        private CheckSnapshot? _lastSnapshot;
        private ulong? _lastSnapshotBytesHash;
        private bool _lastWasFullOrAffected;
        private IReadOnlyDictionary<string, string>? _lastActualFileHashes;
        private HashSet<string> _lastFreshKeysForInputs = new(StringComparer.Ordinal);

        public long NextGeneration() => Interlocked.Increment(ref _nextGeneration);

        public bool TryEnterRequest()
        {
            lock (_commitLock)
            {
                if (_evicted)
                    return false;
                _activeRequests++;
                Volatile.Write(ref _lastAccessUtcTicks, DateTime.UtcNow.Ticks);
                return true;
            }
        }

        public void ExitRequest()
        {
            lock (_commitLock)
            {
                Volatile.Write(ref _lastAccessUtcTicks, DateTime.UtcNow.Ticks);
                _activeRequests--;
            }
        }

        public void MarkEvicted()
        {
            lock (_commitLock)
            {
                _evicted = true;
            }
        }

        public bool TryEvictIfIdleSince(DateTime cutoffUtc)
        {
            lock (_commitLock)
            {
                if (_evicted)
                    return false;
                if (_activeRequests != 0)
                    return false;
                if (new DateTime(Volatile.Read(ref _lastAccessUtcTicks), DateTimeKind.Utc) > cutoffUtc)
                    return false;
                _evicted = true;
                return true;
            }
        }

        public SessionProjectStatus? SnapshotStatus()
        {
            lock (_commitLock)
            {
                if (_evicted)
                    return null;
                return new SessionProjectStatus(
                    canonicalRoot,
                    new DateTime(Volatile.Read(ref _lastAccessUtcTicks), DateTimeKind.Utc),
                    _lastSnapshot?.Entries.Count ?? 0,
                    _parsedCache.Count,
                    _activeRequests,
                    _committedGeneration);
            }
        }

        public ParsedSource GetOrParse(string path, string canonicalPath, string contentHash, byte[] bytes)
        {
            var key = (canonicalPath, contentHash);
            if (_parsedCache.TryGetValue(key, out var cached)
                && string.Equals(cached.Path, path, StringComparison.Ordinal))
            {
                return cached;
            }

            using var reader = new StreamReader(
                new MemoryStream(bytes, writable: false), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var parsed = ParsedSource.Parse(path, reader.ReadToEnd());

            // Bound memory across long edit sessions; content-addressed keys make concurrent writes race-free.
            if (_parsedCache.Count >= MaxCachedParsesPerProject)
                _parsedCache.Clear();
            _parsedCache[key] = parsed;
            return parsed;
        }

        public SnapshotLoadResult LoadSnapshot(string rootDir)
        {
            long genBeforeRead;
            lock (_commitLock)
                genBeforeRead = _committedGeneration;

            var path = CheckSnapshotStore.SnapshotPath(rootDir);
            if (!File.Exists(path))
            {
                lock (_commitLock)
                {
                    if (!_evicted && _committedGeneration == genBeforeRead)
                    {
                        _lastSnapshot = null;
                        _lastSnapshotBytesHash = null;
                        _lastWasFullOrAffected = false;
                        _lastActualFileHashes = null;
                        _lastFreshKeysForInputs = new HashSet<string>(StringComparer.Ordinal);
                    }
                }
                return SnapshotLoadResult.Missing;
            }

            byte[] bytes;
            ulong bytesHash;
            try
            {
                // Hash raw bytes (~40 us for 50 KB) to avoid JSON deserialization when unchanged while catching
                // same-millisecond external writes (e.g. trulic compile seeding or toolchain upgrade fixtures).
                bytes = File.ReadAllBytes(path);
                bytesHash = XxHash64.HashToUInt64(bytes);
                lock (_commitLock)
                {
                    if (!_evicted && _lastSnapshot is not null && _lastSnapshotBytesHash == bytesHash)
                        return SnapshotLoadResult.Loaded(_lastSnapshot);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return SnapshotLoadResult.Corrupt;
            }

            var loaded = CheckSnapshotStore.DeserializeBytes(bytes);
            lock (_commitLock)
            {
                // Never downgrade _lastSnapshot if a newer commit landed while we were deserializing disk bytes.
                if (!_evicted && _committedGeneration == genBeforeRead)
                {
                    if (loaded.Status == SnapshotLoadStatus.Ok && loaded.Snapshot is not null)
                    {
                        _lastSnapshot = loaded.Snapshot;
                        _lastSnapshotBytesHash = bytesHash;
                        _lastWasFullOrAffected = loaded.Snapshot.Complete && loaded.Snapshot.FileHashes.Count > 0;
                        _lastActualFileHashes = loaded.Snapshot.FileHashes.Count > 0 ? loaded.Snapshot.FileHashes : null;
                        _lastFreshKeysForInputs = loaded.Snapshot.FileHashes.Count > 0
                            ? new HashSet<string>(loaded.Snapshot.Entries.Keys, StringComparer.Ordinal)
                            : new HashSet<string>(StringComparer.Ordinal);
                    }
                    else
                    {
                        _lastSnapshot = null;
                        _lastSnapshotBytesHash = null;
                        _lastWasFullOrAffected = false;
                        _lastActualFileHashes = null;
                        _lastFreshKeysForInputs = new HashSet<string>(StringComparer.Ordinal);
                    }
                }
            }
            return loaded;
        }

        public void TryCommitSnapshot(string rootDir, long requestGeneration, SessionSnapshotCommit commit)
        {
            lock (_commitLock)
            {
                if (_evicted)
                    return;

                var candidate = commit.PersistedSnapshot;

                // Refresh external snapshot changes (e.g. trulic compile seeding or --no-session) so an older
                // in-flight session check never clobbers a newer snapshot written outside this daemon.
                var externalChanged = RefreshExternalDiskSnapshotLocked(rootDir);

                var hadConcurrency = externalChanged
                    || Volatile.Read(ref _nextGeneration) > requestGeneration
                    || requestGeneration < _committedGeneration;

                if (hadConcurrency && commit.ActualFileHashes.Count > 0 && !DiskStillMatchesFileHashes(commit.ActualFileHashes))
                {
                    // Disk has already moved past the bytes this request verified; drop the stale commit.
                    return;
                }

                if (_lastSnapshot is not null
                    && _lastActualFileHashes is not null
                    && HasIdenticalInputs(_lastSnapshot, _lastActualFileHashes, candidate, commit.ActualFileHashes))
                {
                    // Concurrent checks on identical disk inputs merge in BOTH completion orders — including narrow
                    // checks after an edit whose persisted FileHashes are intentionally cleared to guard against reverts.
                    // When either side is a full/affected sweep, its entry population is authoritative so deleted or
                    // renamed examples from an earlier narrow snapshot can never be resurrected.
                    var incomingWins = requestGeneration >= _committedGeneration;
                    var merged = MergeConcurrentEntries(
                        _lastSnapshot, _lastWasFullOrAffected, _lastFreshKeysForInputs,
                        candidate, commit.IsFullOrAffectedSweep, commit.FreshEntryKeys,
                        incomingWins);
                    var mergedHash = CheckSnapshotStore.SaveWithHash(rootDir, merged);
                    if (incomingWins)
                        _committedGeneration = requestGeneration;
                    _lastSnapshot = merged;
                    _lastSnapshotBytesHash = mergedHash;
                    _lastWasFullOrAffected = _lastWasFullOrAffected || commit.IsFullOrAffectedSweep;
                    if (commit.IsFullOrAffectedSweep)
                    {
                        _lastFreshKeysForInputs = new HashSet<string>(merged.Entries.Keys, StringComparer.Ordinal);
                    }
                    else if (_lastWasFullOrAffected)
                    {
                        foreach (var k in commit.FreshEntryKeys)
                            if (merged.Entries.ContainsKey(k))
                                _lastFreshKeysForInputs.Add(k);
                    }
                    else
                    {
                        _lastFreshKeysForInputs.UnionWith(commit.FreshEntryKeys);
                    }
                    return;
                }

                if (requestGeneration < _committedGeneration || externalChanged)
                    return;

                var savedHash = CheckSnapshotStore.SaveWithHash(rootDir, candidate);
                _committedGeneration = requestGeneration;
                _lastSnapshot = candidate;
                _lastSnapshotBytesHash = savedHash;
                _lastWasFullOrAffected = commit.IsFullOrAffectedSweep;
                _lastActualFileHashes = commit.ActualFileHashes.Count > 0 ? commit.ActualFileHashes : null;
                _lastFreshKeysForInputs = commit.IsFullOrAffectedSweep
                    ? new HashSet<string>(candidate.Entries.Keys, StringComparer.Ordinal)
                    : new HashSet<string>(commit.FreshEntryKeys, StringComparer.Ordinal);
            }
        }

        private bool RefreshExternalDiskSnapshotLocked(string rootDir)
        {
            var path = CheckSnapshotStore.SnapshotPath(rootDir);
            if (!File.Exists(path))
                return false;
            try
            {
                var bytes = File.ReadAllBytes(path);
                var diskHash = XxHash64.HashToUInt64(bytes);
                if (_lastSnapshotBytesHash == diskHash)
                    return false;
                var loaded = CheckSnapshotStore.DeserializeBytes(bytes);
                if (loaded.Status == SnapshotLoadStatus.Ok && loaded.Snapshot is not null)
                {
                    _lastSnapshot = loaded.Snapshot;
                    _lastSnapshotBytesHash = diskHash;
                    _lastWasFullOrAffected = loaded.Snapshot.Complete && loaded.Snapshot.FileHashes.Count > 0;
                    _lastActualFileHashes = loaded.Snapshot.FileHashes.Count > 0 ? loaded.Snapshot.FileHashes : null;
                    _lastFreshKeysForInputs = loaded.Snapshot.FileHashes.Count > 0
                        ? new HashSet<string>(loaded.Snapshot.Entries.Keys, StringComparer.Ordinal)
                        : new HashSet<string>(StringComparer.Ordinal);
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            return false;
        }

        private static bool DiskStillMatchesFileHashes(IReadOnlyDictionary<string, string> expectedHashes)
        {
            foreach (var (canonicalPath, expectedHash) in expectedHashes)
            {
                try
                {
                    if (!File.Exists(canonicalPath))
                        return false;
                    var actualHash = HostSourceStamps.HashBytes(File.ReadAllBytes(canonicalPath));
                    if (!string.Equals(actualHash, expectedHash, StringComparison.Ordinal))
                        return false;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool HasIdenticalInputs(
            CheckSnapshot a,
            IReadOnlyDictionary<string, string> aFileHashes,
            CheckSnapshot b,
            IReadOnlyDictionary<string, string> bFileHashes)
        {
            if (a.Version != b.Version
                || !string.Equals(a.ToolchainKey, b.ToolchainKey, StringComparison.Ordinal)
                || !string.Equals(a.Globalization, b.Globalization, StringComparison.Ordinal)
                || !string.Equals(a.ConfigFingerprint, b.ConfigFingerprint, StringComparison.Ordinal)
                || !string.Equals(a.LibraryCsFingerprint, b.LibraryCsFingerprint, StringComparison.Ordinal))
            {
                return false;
            }
            if (aFileHashes.Count == 0 || bFileHashes.Count == 0 || aFileHashes.Count != bFileHashes.Count)
                return false;
            foreach (var (k, v) in aFileHashes)
                if (!bFileHashes.TryGetValue(k, out var bv) || !string.Equals(v, bv, StringComparison.Ordinal))
                    return false;
            if (a.ImplStamps.Count != b.ImplStamps.Count)
                return false;
            foreach (var (k, v) in a.ImplStamps)
                if (!b.ImplStamps.TryGetValue(k, out var bv) || !string.Equals(v, bv, StringComparison.Ordinal))
                    return false;
            if (a.CitedFiles.Count != b.CitedFiles.Count)
                return false;
            foreach (var (k, v) in a.CitedFiles)
                if (!b.CitedFiles.TryGetValue(k, out var bv) || !v.SequenceEqual(bv))
                    return false;
            return true;
        }

        private static CheckSnapshot MergeConcurrentEntries(
            CheckSnapshot current,
            bool currentIsFull,
            HashSet<string> currentFreshKeys,
            CheckSnapshot incoming,
            bool incomingIsFull,
            IReadOnlySet<string> incomingFreshKeys,
            bool incomingWins)
        {
            // When either side is a full/affected sweep, its live entry inventory and metadata are authoritative:
            // never resurrect deleted/renamed entries or carry over stale Complete/HasOwnDiagnostics/FlowModules flags.
            if (incomingIsFull)
            {
                var mergedEntries = new Dictionary<string, CachedCheckEntry>(incoming.Entries, StringComparer.Ordinal);
                if (!incomingWins)
                {
                    foreach (var k in currentFreshKeys)
                    {
                        if (mergedEntries.ContainsKey(k) && current.Entries.TryGetValue(k, out var currentVal))
                            mergedEntries[k] = currentVal;
                    }
                }
                return CloneWithEntries(incoming, mergedEntries);
            }

            if (currentIsFull)
            {
                var mergedEntries = new Dictionary<string, CachedCheckEntry>(current.Entries, StringComparer.Ordinal);
                if (incomingWins)
                {
                    foreach (var k in incomingFreshKeys)
                    {
                        if (mergedEntries.ContainsKey(k) && incoming.Entries.TryGetValue(k, out var incomingVal))
                            mergedEntries[k] = incomingVal;
                    }
                }
                return CloneWithEntries(current, mergedEntries);
            }

            // Both sides are narrow checks on the same edited inputs: merge disjoint fresh entries in both completion orders
            // while preserving current's FileHashes (empty after an edit to keep the revert safeguard intact).
            var narrowMerged = new Dictionary<string, CachedCheckEntry>(current.Entries, StringComparer.Ordinal);
            foreach (var k in incomingFreshKeys)
            {
                if (!incoming.Entries.TryGetValue(k, out var v))
                    continue;
                if (incomingWins || !currentFreshKeys.Contains(k))
                    narrowMerged[k] = v;
            }
            return CloneWithEntries(current, narrowMerged);
        }

        private static CheckSnapshot CloneWithEntries(CheckSnapshot source, Dictionary<string, CachedCheckEntry> entries) =>
            new()
            {
                Version = source.Version,
                Complete = source.Complete,
                HasOwnDiagnostics = source.HasOwnDiagnostics,
                HasFlowParticipations = source.HasFlowParticipations,
                FlowModules = source.FlowModules,
                ToolchainKey = source.ToolchainKey,
                Globalization = source.Globalization,
                ConfigFingerprint = source.ConfigFingerprint,
                LibraryCsFingerprint = source.LibraryCsFingerprint,
                ImplStamps = source.ImplStamps,
                FileHashes = source.FileHashes,
                FileToModule = source.FileToModule,
                ModuleLinks = source.ModuleLinks,
                CitedFiles = source.CitedFiles,
                OwnModuleDeclarations = source.OwnModuleDeclarations,
                AllModuleDeclarations = source.AllModuleDeclarations,
                ReferenceEdges = source.ReferenceEdges,
                OwnHashes = source.OwnHashes,
                TargetHashes = source.TargetHashes,
                ExampleHashes = source.ExampleHashes,
                Entries = entries,
            };
    }
}
