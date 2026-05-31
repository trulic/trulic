using System.Collections.Concurrent;
using Trulic.Verification;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Per-workspace cache of the latest <see cref="VerificationResult"/>
/// observed for each entry. The scheduler writes here as discharges
/// land; the LSP CodeLens / hover / diagnostics handlers read on
/// request. Thread-safe.
///
/// <para>Entries are keyed by <c>(SourceFile, EntryName)</c>, not by
/// <c>EntryName</c> alone: entry names are not module-qualified (two
/// modules can both contain a function <c>F</c> with a verify block of the
/// same label), so a name-only key would let results from different files
/// overwrite each other and corrupt multi-module workspaces.</para>
/// </summary>
public sealed class VerificationStateStore
{
    private readonly ConcurrentDictionary<(string SourceFile, string EntryName), VerificationResult> _byEntry =
        new(EntryKeyComparer.Instance);

    /// <summary>
    /// Store or replace the result for the given entry. Last-write-wins
    /// per <c>(SourceFile, EntryName)</c>; the scheduler serialises
    /// overlapping discharges for the same entry so callers don't race
    /// themselves.
    /// </summary>
    public void Update(VerificationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _byEntry[(result.SourceFile, result.EntryName)] = result;
    }

    /// <summary>
    /// Drop the cached result for one entry. Used when an entry has been
    /// removed (e.g. the verify block was deleted in an edit).
    /// </summary>
    public bool Remove(string sourceFile, string entryName)
    {
        ArgumentNullException.ThrowIfNull(sourceFile);
        ArgumentNullException.ThrowIfNull(entryName);
        return _byEntry.TryRemove((sourceFile, entryName), out _);
    }

    /// <summary>
    /// Drop every cached result for <paramref name="sourceFile"/> whose
    /// entry name is not in <paramref name="liveEntryNames"/>. Called on
    /// each edit so a deleted or renamed verify / proof / conjecture block
    /// stops republishing its stale last result. Returns <c>true</c> if
    /// anything was removed.
    ///
    /// <para>Module-VC rows (<see cref="VerificationResult.Claim"/> ≠
    /// <see cref="ModuleVcClaim.None"/>) are never pruned here: they are not
    /// enumerated in the scheduler's descriptor list, so they would always
    /// look "stale" and vanish on the next edit. They're reconciled by the
    /// next whole-module discharge instead.</para>
    /// </summary>
    public bool RetainForFile(string sourceFile, ISet<string> liveEntryNames)
    {
        ArgumentNullException.ThrowIfNull(sourceFile);
        ArgumentNullException.ThrowIfNull(liveEntryNames);
        var removed = false;
        foreach (var kv in _byEntry)
        {
            if (string.Equals(kv.Key.SourceFile, sourceFile, StringComparison.Ordinal) &&
                kv.Value.Claim == ModuleVcClaim.None &&
                !liveEntryNames.Contains(kv.Key.EntryName))
            {
                removed |= _byEntry.TryRemove(kv.Key, out _);
            }
        }
        return removed;
    }

    /// <summary>
    /// Drop every cached result for <paramref name="sourceFile"/>, including
    /// module-VC rows. Used when a file no longer parses, so none of its
    /// obligations are valid any more. Returns <c>true</c> if anything was removed.
    /// </summary>
    public bool RemoveFile(string sourceFile)
    {
        ArgumentNullException.ThrowIfNull(sourceFile);
        var removed = false;
        foreach (var key in _byEntry.Keys)
        {
            if (string.Equals(key.SourceFile, sourceFile, StringComparison.Ordinal))
                removed |= _byEntry.TryRemove(key, out _);
        }
        return removed;
    }

    /// <summary>
    /// Snapshot of every result stored. The snapshot is decoupled from
    /// the live dictionary, so callers can iterate without worrying about
    /// concurrent modification.
    /// </summary>
    public IReadOnlyList<VerificationResult> Snapshot() =>
        _byEntry.Values.ToList();

    /// <summary>
    /// Snapshot scoped to a single source file. Pre-filtered so CodeLens
    /// and hover handlers don't pull in unrelated modules' results.
    /// </summary>
    public IReadOnlyList<VerificationResult> SnapshotForFile(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        return _byEntry
            .Where(kv => string.Equals(kv.Key.SourceFile, filePath, StringComparison.Ordinal))
            .Select(kv => kv.Value)
            .ToList();
    }

    /// <summary>
    /// Result for a single entry in a file, or null if no result has been
    /// observed for it yet (the scheduler is still en route to producing one).
    /// </summary>
    public VerificationResult? TryGet(string sourceFile, string entryName)
    {
        ArgumentNullException.ThrowIfNull(sourceFile);
        ArgumentNullException.ThrowIfNull(entryName);
        return _byEntry.TryGetValue((sourceFile, entryName), out var result) ? result : null;
    }

    /// <summary>
    /// Total number of cached results. Useful in tests and telemetry.
    /// </summary>
    public int Count => _byEntry.Count;

    private sealed class EntryKeyComparer : IEqualityComparer<(string SourceFile, string EntryName)>
    {
        public static readonly EntryKeyComparer Instance = new();

        public bool Equals((string SourceFile, string EntryName) x, (string SourceFile, string EntryName) y) =>
            string.Equals(x.SourceFile, y.SourceFile, StringComparison.Ordinal) &&
            string.Equals(x.EntryName, y.EntryName, StringComparison.Ordinal);

        public int GetHashCode((string SourceFile, string EntryName) obj) =>
            HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(obj.SourceFile),
                StringComparer.Ordinal.GetHashCode(obj.EntryName));
    }
}
