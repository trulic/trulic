namespace Trulic.Verification.Internal;

/// <summary>The write time and length of a file, which stand in for a read of its content.</summary>
internal sealed record FileStamp(string Path, DateTime WrittenUtc, long Length)
{
    // Two writes in one clock tick can leave the same time. The slowest clock of a supported file system ticks each 2 s.
    private static readonly TimeSpan ClockTick = TimeSpan.FromSeconds(2);

    internal static FileStamp? Of(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new(path, info.LastWriteTimeUtc, info.Length) : null;
    }

    /// <summary>True when a later write cannot repeat this stamp, so a cache can key on it. Ask before the read.</summary>
    internal bool IsSettled => DateTime.UtcNow - WrittenUtc > ClockTick;
}
