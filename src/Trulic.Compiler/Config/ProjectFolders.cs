using System.IO;
using System.Runtime.InteropServices;

namespace Trulic.Compiler.Config;

/// <summary>The folder paths that <c>projects</c> and <c>references</c> name (ADR-0050).</summary>
public static class ProjectFolders
{
    /// <summary>The path with <c>/</c> separators and no empty or <c>.</c> segment, or null when it is empty,
    /// rooted or holds a character no path can.</summary>
    public static string? Normalize(string raw)
    {
        var path = raw.Trim().Replace('\\', '/');
        if (path.Length == 0 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.IndexOf('\0') >= 0)
            return null;
        if (path.StartsWith("/", StringComparison.Ordinal) || Path.IsPathRooted(path))
            return null;
        var segments = path.Split('/').Where(s => s.Length > 0 && s != ".").ToList();
        return segments.Count == 0 ? "." : string.Join("/", segments);
    }

    /// <summary>The full path of <paramref name="folder"/>, or null when the operating system refuses it.</summary>
    public static string? Resolve(string configDirectory, string folder)
    {
        try
        {
            return Trim(Path.Combine(configDirectory, folder.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>How this platform's default file system compares paths.</summary>
    public static StringComparison Comparison =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    public static StringComparer Comparer =>
        Comparison == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static bool SamePath(string a, string b) => string.Equals(Trim(a), Trim(b), Comparison);

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or lies below it.</summary>
    public static bool IsAtOrBelow(string folder, string path)
    {
        var f = Trim(folder);
        var p = Trim(path);
        return string.Equals(f, p, Comparison)
            || p.StartsWith(f + Path.DirectorySeparatorChar, Comparison);
    }

    private static string Trim(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
