using System.IO;

namespace Trulic.Compiler.Config;

/// <summary>The folder paths that <c>projects</c> and <c>references</c> name (ADR-0050).</summary>
public static class ProjectFolders
{
    /// <summary>The path with <c>/</c> separators and no empty or <c>.</c> segment, or null when it is empty or rooted.</summary>
    public static string? Normalize(string raw)
    {
        var path = raw.Trim().Replace('\\', '/');
        if (path.Length == 0 || path.StartsWith("/", StringComparison.Ordinal) || Path.IsPathRooted(path))
            return null;
        var segments = path.Split('/').Where(s => s.Length > 0 && s != ".").ToList();
        return segments.Count == 0 ? "." : string.Join("/", segments);
    }

    public static string Resolve(string configDirectory, string folder) =>
        Path.GetFullPath(Path.Combine(configDirectory, folder.Replace('/', Path.DirectorySeparatorChar)));

    public static bool SamePath(string a, string b) =>
        string.Equals(Trim(a), Trim(b), Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or lies below it.</summary>
    public static bool IsAtOrBelow(string folder, string path) =>
        SamePath(folder, path) || TrulicSources.RelativeToRoot(folder, path) is not null;

    private static string Trim(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
