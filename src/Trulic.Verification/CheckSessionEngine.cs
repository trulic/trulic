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

namespace Trulic.Verification;

internal sealed class CheckSessionHooks
{
    public required Func<string, SnapshotLoadResult> LoadSnapshot { get; init; }

    public required Func<string, string, string, byte[], ParsedSource> ParseFile { get; init; }

    public required Action<string, CheckSnapshot, bool> SaveSnapshot { get; init; }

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
/// and prevents stale in-flight requests from overwriting newer verdicts.
/// </summary>
internal sealed class CheckSessionEngine
{
    private const int MaxCachedParsesPerProject = 512;

    private readonly ConcurrentDictionary<string, ProjectSession> _projects = new(StringComparer.Ordinal);
    private int _activeRequests;
    private long _lastActivityUtcTicks = DateTime.UtcNow.Ticks;

    public TimeSpan ProjectIdleTimeout { get; set; } = TimeSpan.FromMinutes(5);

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
        var session = _projects.GetOrAdd(canonicalRoot, static dir => new ProjectSession(dir));

        Interlocked.Increment(ref _activeRequests);
        session.EnterRequest();
        Touch();
        try
        {
            var requestGeneration = session.NextGeneration();
            var hooks = new CheckSessionHooks
            {
                LoadSnapshot = session.LoadSnapshot,
                ParseFile = session.GetOrParse,
                SaveSnapshot = (dir, snapshot, isFullOrAffectedSweep) =>
                    session.TryCommitSnapshot(dir, requestGeneration, snapshot, isFullOrAffectedSweep),
                BeforeExecute = beforeExecuteHook,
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
            .OrderBy(s => s.RootDirectory, StringComparer.Ordinal)
            .ToList();

    /// <summary>Evicts the session for <paramref name="rootDirectory"/> and any workspace member projects beneath it.</summary>
    public int EvictScope(string rootDirectory)
    {
        ArgumentNullException.ThrowIfNull(rootDirectory);
        var canonical = ProjectFolders.Canonical(rootDirectory);
        var removed = 0;
        foreach (var key in _projects.Keys.ToList())
        {
            if (ProjectFolders.IsAtOrBelow(canonical, key) && _projects.TryRemove(key, out _))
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
            if (session.IsIdleSince(cutoff) && _projects.TryRemove(key, out _))
                evicted++;
        }
        return evicted;
    }

    public void ClearAll() => _projects.Clear();

    private void Touch() => Volatile.Write(ref _lastActivityUtcTicks, DateTime.UtcNow.Ticks);

    private sealed class ProjectSession(string canonicalRoot)
    {
        private readonly object _commitLock = new();
        private readonly ConcurrentDictionary<(string CanonicalPath, string ContentHash), ParsedSource> _parsedCache = new();

        private long _nextGeneration;
        private long _committedGeneration;
        private int _activeRequests;
        private long _lastAccessUtcTicks = DateTime.UtcNow.Ticks;
        private CheckSnapshot? _lastSnapshot;
        private ulong? _lastSnapshotBytesHash;

        public long NextGeneration() => Interlocked.Increment(ref _nextGeneration);

        public void EnterRequest()
        {
            Interlocked.Increment(ref _activeRequests);
            Volatile.Write(ref _lastAccessUtcTicks, DateTime.UtcNow.Ticks);
        }

        public void ExitRequest()
        {
            Volatile.Write(ref _lastAccessUtcTicks, DateTime.UtcNow.Ticks);
            Interlocked.Decrement(ref _activeRequests);
        }

        public bool IsIdleSince(DateTime cutoffUtc) =>
            Volatile.Read(ref _activeRequests) == 0
            && new DateTime(Volatile.Read(ref _lastAccessUtcTicks), DateTimeKind.Utc) <= cutoffUtc;

        public SessionProjectStatus SnapshotStatus()
        {
            int entryCount;
            long committedGen;
            lock (_commitLock)
            {
                entryCount = _lastSnapshot?.Entries.Count ?? 0;
                committedGen = _committedGeneration;
            }
            return new SessionProjectStatus(
                canonicalRoot,
                new DateTime(Volatile.Read(ref _lastAccessUtcTicks), DateTimeKind.Utc),
                entryCount,
                _parsedCache.Count,
                Volatile.Read(ref _activeRequests),
                committedGen);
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
            var path = CheckSnapshotStore.SnapshotPath(rootDir);
            if (!File.Exists(path))
            {
                lock (_commitLock)
                {
                    _lastSnapshot = null;
                    _lastSnapshotBytesHash = null;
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
                    if (_lastSnapshot is not null && _lastSnapshotBytesHash == bytesHash)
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
                if (loaded.Status == SnapshotLoadStatus.Ok && loaded.Snapshot is not null)
                {
                    _lastSnapshot = loaded.Snapshot;
                    _lastSnapshotBytesHash = bytesHash;
                }
                else
                {
                    _lastSnapshot = null;
                    _lastSnapshotBytesHash = null;
                }
            }
            return loaded;
        }

        public void TryCommitSnapshot(string rootDir, long requestGeneration, CheckSnapshot candidate, bool isFullOrAffectedSweep)
        {
            lock (_commitLock)
            {
                if (requestGeneration < _committedGeneration)
                {
                    // A newer request already committed. Drop stale results if inputs moved; only merge
                    // non-conflicting entries when both requests observed the exact same disk inputs.
                    if (_lastSnapshot is null || !HasIdenticalInputs(_lastSnapshot, candidate))
                        return;

                    var merged = MergeConcurrentEntries(_lastSnapshot, candidate, isFullOrAffectedSweep);
                    var mergedHash = CheckSnapshotStore.SaveWithHash(rootDir, merged);
                    _lastSnapshot = merged;
                    _lastSnapshotBytesHash = mergedHash;
                    return;
                }

                var savedHash = CheckSnapshotStore.SaveWithHash(rootDir, candidate);
                _committedGeneration = requestGeneration;
                _lastSnapshot = candidate;
                _lastSnapshotBytesHash = savedHash;
            }
        }

        private static bool HasIdenticalInputs(CheckSnapshot a, CheckSnapshot b)
        {
            if (a.Version != b.Version
                || !string.Equals(a.ToolchainKey, b.ToolchainKey, StringComparison.Ordinal)
                || !string.Equals(a.Globalization, b.Globalization, StringComparison.Ordinal)
                || !string.Equals(a.ConfigFingerprint, b.ConfigFingerprint, StringComparison.Ordinal)
                || !string.Equals(a.LibraryCsFingerprint, b.LibraryCsFingerprint, StringComparison.Ordinal))
            {
                return false;
            }
            if (a.FileHashes.Count == 0 || b.FileHashes.Count == 0 || a.FileHashes.Count != b.FileHashes.Count)
                return false;
            foreach (var (k, v) in a.FileHashes)
                if (!b.FileHashes.TryGetValue(k, out var bv) || !string.Equals(v, bv, StringComparison.Ordinal))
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

        private static CheckSnapshot MergeConcurrentEntries(CheckSnapshot current, CheckSnapshot incoming, bool incomingIsFull)
        {
            var mergedEntries = new Dictionary<string, CachedCheckEntry>(current.Entries, StringComparer.Ordinal);
            foreach (var (k, v) in incoming.Entries)
                mergedEntries.TryAdd(k, v);
            return new CheckSnapshot
            {
                Version = current.Version,
                Complete = current.Complete || (incomingIsFull && incoming.Complete),
                HasOwnDiagnostics = current.HasOwnDiagnostics || incoming.HasOwnDiagnostics,
                HasFlowParticipations = current.HasFlowParticipations || incoming.HasFlowParticipations,
                FlowModules = current.FlowModules.Count >= incoming.FlowModules.Count ? current.FlowModules : incoming.FlowModules,
                ToolchainKey = current.ToolchainKey,
                Globalization = current.Globalization,
                ConfigFingerprint = current.ConfigFingerprint,
                LibraryCsFingerprint = current.LibraryCsFingerprint,
                ImplStamps = current.ImplStamps,
                FileHashes = current.FileHashes,
                FileToModule = current.FileToModule,
                ModuleLinks = current.ModuleLinks,
                CitedFiles = current.CitedFiles,
                OwnModuleDeclarations = current.OwnModuleDeclarations,
                AllModuleDeclarations = current.AllModuleDeclarations,
                ReferenceEdges = current.ReferenceEdges,
                OwnHashes = current.OwnHashes,
                TargetHashes = current.TargetHashes,
                ExampleHashes = current.ExampleHashes,
                Entries = mergedEntries,
            };
        }
    }
}
