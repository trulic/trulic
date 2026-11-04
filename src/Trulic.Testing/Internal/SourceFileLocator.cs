using System;
using System.Buffers;
using System.IO;

namespace Trulic.Testing.Internal;

/// <summary>
/// Resolves the <c>.trulic</c> path a manifest row records onto a path that
/// exists on this machine. The manifest holds the path the compiler saw, which
/// is a build-machine path and can also carry the other platform's separator.
/// UNC paths are not probed because a synchronous filesystem call can wait on
/// a machine named by untrusted manifest text. Mapped drives and mount points
/// retain their ordinary local-path behavior.
/// A path that resolves nowhere is returned unchanged: the recorded path is
/// evidence, and a probed path that does not exist would be an invention.
/// </summary>
internal static class SourceFileLocator
{
    private static readonly SearchValues<char> Separators = SearchValues.Create("/\\");

    public static string Resolve(string sourceFile, string baseDirectory) =>
        Resolve(sourceFile, baseDirectory, Exists);

    internal static string Resolve(
        string sourceFile,
        string baseDirectory,
        Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);
        if (string.IsNullOrEmpty(sourceFile)) return sourceFile;
        if (Probe(sourceFile, exists)) return sourceFile;
        if (string.IsNullOrEmpty(baseDirectory)) return sourceFile;

        var native = sourceFile
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);

        var separator = sourceFile.AsSpan().LastIndexOfAny(Separators);
        var fileName = separator >= 0 ? sourceFile[(separator + 1)..] : sourceFile;

        foreach (var candidate in new[] { native, fileName })
        {
            if (IsUnc(candidate) || Path.IsPathRooted(candidate)) continue;
            var probed = Path.Combine(baseDirectory, candidate);
            if (Probe(probed, exists)) return probed;
        }

        return sourceFile;
    }

    private static bool Probe(string path, Func<string, bool> exists) =>
        !IsUnc(path) && exists(path);

    private static bool IsUnc(ReadOnlySpan<char> path)
    {
        if (path.Length < 2 || !IsSeparator(path[0]) || !IsSeparator(path[1]))
            return false;

        if (path.Length < 4 || path[2] is not ('?' or '.') || !IsSeparator(path[3]))
            return true;

        if (path[2] == '.') return false;

        return path.Length >= 8
            && path[4..7].Equals("UNC", StringComparison.OrdinalIgnoreCase)
            && IsSeparator(path[7]);
    }

    private static bool IsSeparator(char value) => value is '/' or '\\';

    /// <summary>
    /// UNC candidates never reach this method. For local candidates on
    /// net10.0, <c>File.Exists</c> answers false for paths this platform cannot
    /// express and catches the argument exception itself. The guard remains
    /// because one throw while locating arbitrary manifest text ends discovery
    /// for the whole session. <c>SourceFileLocatorTests</c> pins both rules.
    /// </summary>
    private static bool Exists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
