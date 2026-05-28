using System.Collections.Concurrent;
using Trulic.Verification;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Per-workspace cache of the latest <see cref="VerificationResult"/>
/// observed for each entry. The scheduler writes here as discharges
/// land; the LSP CodeLens / hover / diagnostics handlers read on
/// request. Thread-safe.
/// </summary>
public sealed class VerificationStateStore
{
    private readonly ConcurrentDictionary<string, VerificationResult> _byEntry = new(StringComparer.Ordinal);

    /// <summary>
    /// Store or replace the result for the given entry. Last-write-wins
    /// per entry name; the scheduler serialises overlapping discharges
    /// for the same entry so callers don't race themselves.
    /// </summary>
    public void Update(VerificationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _byEntry[result.EntryName] = result;
    }

    /// <summary>
    /// Drop the cached result for one entry. Used when an entry has been
    /// removed (e.g. the verify block was deleted in an edit).
    /// </summary>
    public bool Remove(string entryName)
    {
        ArgumentNullException.ThrowIfNull(entryName);
        return _byEntry.TryRemove(entryName, out _);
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
        return _byEntry.Values
            .Where(r => string.Equals(r.SourceFile, filePath, StringComparison.Ordinal))
            .ToList();
    }

    /// <summary>
    /// Result for a single entry, or null if no result has been observed
    /// for it yet (the scheduler is still en route to producing one).
    /// </summary>
    public VerificationResult? TryGet(string entryName)
    {
        ArgumentNullException.ThrowIfNull(entryName);
        return _byEntry.TryGetValue(entryName, out var result) ? result : null;
    }

    /// <summary>
    /// Total number of cached results. Useful in tests and telemetry.
    /// </summary>
    public int Count => _byEntry.Count;
}
