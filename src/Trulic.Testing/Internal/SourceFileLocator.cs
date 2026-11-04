using System;
using System.Buffers;
using System.IO;
using System.Linq;

namespace Trulic.Testing.Internal;

/// <summary>
/// Resolves the <c>.trulic</c> path a manifest row records onto a path that
/// exists on this machine. The manifest holds the path the compiler saw, which
/// is a build-machine path and can also carry the other platform's separator.
/// A path that resolves nowhere is returned unchanged: the recorded path is
/// evidence, and a probed path that does not exist would be an invention.
/// </summary>
internal static class SourceFileLocator
{
    private static readonly SearchValues<char> Separators = SearchValues.Create("/\\");
    private static readonly char[] InvalidCharacters = Path.GetInvalidFileNameChars()
        .Where(character => character != Path.DirectorySeparatorChar
            && character != Path.AltDirectorySeparatorChar && character != Path.VolumeSeparatorChar)
        .ToArray();

    public static string Resolve(string sourceFile, string baseDirectory)
        => Resolve(sourceFile, baseDirectory, File.Exists);

    internal static string Resolve(string sourceFile, string baseDirectory, Func<string, bool> fileExists)
    {
        if (string.IsNullOrEmpty(sourceFile)) return sourceFile;
        if (Exists(sourceFile, fileExists)) return sourceFile;
        if (string.IsNullOrEmpty(baseDirectory)) return sourceFile;

        var native = sourceFile
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);

        var separator = sourceFile.AsSpan().LastIndexOfAny(Separators);
        var fileName = separator >= 0 ? sourceFile[(separator + 1)..] : sourceFile;

        foreach (var candidate in new[] { native, fileName })
        {
            if (Path.IsPathRooted(candidate)) continue;
            var probed = Path.Combine(baseDirectory, candidate);
            if (Exists(probed, fileExists)) return probed;
        }

        return sourceFile;
    }

    /// <summary>
    /// Reject invalid characters before a UNC path can start network access.
    /// A manifest can carry paths from another platform.
    /// </summary>
    private static bool Exists(string path, Func<string, bool> fileExists)
    {
        var namespaceLength = OperatingSystem.IsWindows()
            && (path.StartsWith(@"\\?\", StringComparison.Ordinal)
                || path.StartsWith(@"\\.\", StringComparison.Ordinal)) ? 4 : 0;
        if (path.AsSpan(namespaceLength).IndexOfAny(InvalidCharacters) >= 0) return false;
        if (OperatingSystem.IsWindows())
        {
            var lastSeparator = path.AsSpan().LastIndexOfAny(Separators);
            for (var index = namespaceLength; index < path.Length; index++)
            {
                if (path[index] != ':') continue;
                var drive = index == namespaceLength + 1 && char.IsAsciiLetter(path[namespaceLength]);
                var stream = index > lastSeparator + 1;
                if (!drive && !stream) return false;
            }
        }
        try
        {
            return fileExists(path);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
