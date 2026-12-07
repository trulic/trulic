using System.Collections.Concurrent;
using Trulic.Verification;

namespace Trulic.Lsp.Verification;

public sealed class VerificationStateStore
{
    private readonly ConcurrentDictionary<(string SourceFile, string EntryName), VerificationResult> _byEntry =
        new(EntryKeyComparer.Instance);

    public void Update(VerificationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _byEntry[(result.SourceFile, result.EntryName)] = result;
    }

    public bool Remove(string sourceFile, string entryName)
    {
        ArgumentNullException.ThrowIfNull(sourceFile);
        ArgumentNullException.ThrowIfNull(entryName);
        return _byEntry.TryRemove((sourceFile, entryName), out _);
    }

    public bool RetainForFile(string sourceFile, ISet<string> liveEntryNames)
    {
        ArgumentNullException.ThrowIfNull(sourceFile);
        ArgumentNullException.ThrowIfNull(liveEntryNames);
        var removed = false;
        foreach (var kv in _byEntry)
        {
            if (string.Equals(kv.Key.SourceFile, sourceFile, StringComparison.Ordinal) &&
                !liveEntryNames.Contains(kv.Key.EntryName))
            {
                removed |= _byEntry.TryRemove(kv.Key, out _);
            }
        }
        return removed;
    }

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

    public IReadOnlyList<VerificationResult> Snapshot() =>
        _byEntry.Values.ToList();

    public IReadOnlyList<VerificationResult> SnapshotForFile(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        return _byEntry
            .Where(kv => string.Equals(kv.Key.SourceFile, filePath, StringComparison.Ordinal))
            .Select(kv => kv.Value)
            .ToList();
    }

    public VerificationResult? TryGet(string sourceFile, string entryName)
    {
        ArgumentNullException.ThrowIfNull(sourceFile);
        ArgumentNullException.ThrowIfNull(entryName);
        return _byEntry.TryGetValue((sourceFile, entryName), out var result) ? result : null;
    }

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
