using System;
using System.Buffers;
using System.IO;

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
    /// The catch is unreachable on net10.0: <c>File.Exists</c> answers false
    /// for a path this platform cannot express and catches the argument
    /// exception itself, and neither <c>Path.IsPathRooted</c> nor
    /// <c>Path.Combine</c> has validated characters since .NET Core 2.1. It
    /// stays because the recorded path is arbitrary text from another build
    /// machine, and because one throw here ends discovery for the whole
    /// session. <c>SourceFileLocatorTests</c> re-takes that measurement, and
    /// pins the one call this method must not make: <c>Path.GetFullPath</c>
    /// still throws on an embedded NUL.
    /// </summary>
    private static bool Exists(string path, Func<string, bool> fileExists)
    {
        if (IsRemote(path)) return false;
        try
        {
            return fileExists(path);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// A UNC path names another machine, and <c>File.Exists</c> on it waits on
    /// the network. A device path is local only when it names a drive or a
    /// volume and has no <c>.</c> or <c>..</c> segment: Windows normalizes
    /// <c>\\.\C:\..\UNC\</c> into a share. The rule reads the text alone on
    /// every platform, because the manifest comes from another machine.
    /// <c>SourceFileLocatorTests</c> records the probes for each spelling.
    /// </summary>
    private static bool IsRemote(string path)
    {
        var device = path.StartsWith(@"\??\", StringComparison.Ordinal)
            || (path.Length >= 4 && IsSeparator(path[0]) && IsSeparator(path[1])
                && path[2] is '.' or '?' && IsSeparator(path[3]));
        if (!device)
            return path.Length >= 2 && IsSeparator(path[0]) && IsSeparator(path[1]);

        var volume = path.AsSpan(4);
        foreach (var segment in volume.SplitAny(Separators))
        {
            if (volume[segment] is "." or "..") return true;
        }
        var drive = volume.Length >= 2 && char.IsAsciiLetter(volume[0]) && volume[1] == ':';
        return !drive && !volume.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSeparator(char c) => c is '/' or '\\';
}
