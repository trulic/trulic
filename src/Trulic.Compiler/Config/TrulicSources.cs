using System.IO;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Config;

public static class TrulicSources
{
    public static IReadOnlyList<string> SkippedDirectories { get; } = ["bin", "obj", ".git", "node_modules"];

    public static bool IsSource(
        string relativePath, IReadOnlyList<SourceGlob> exclude, Func<string, bool>? hasConfig = null)
    {
        var segments = relativePath.Split('/');
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (SkippedDirectories.Contains(segments[i]))
                return false;
            if (hasConfig is not null)
            {
                var config = string.Join("/", segments, 0, i + 1) + "/" + TrulicProjectConfigLoader.FileName;
                if (hasConfig(config) && exclude.Any(glob => glob.IsMatch(config)))
                    return false;
            }
        }
        return !exclude.Any(glob => glob.IsMatch(relativePath));
    }

    public static string? RelativeToRoot(string rootDirectory, string path)
    {
        var root = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        // Windows paths compare without case; the globs themselves never do.
        var comparison = Path.DirectorySeparatorChar == '\\'
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return full.StartsWith(root, comparison)
            ? full.Substring(root.Length).Replace('\\', '/')
            : null;
    }

    /// <summary>The sources under a root. <paramref name="claimed"/> are the full paths of folders a workspace
    /// gives to other projects, which the scan leaves alone; <paramref name="workspace"/> when the root is one.
    /// <paramref name="files"/> is where the scan looks: the disk unless a build gives the files.</summary>
    public static SourceScan Scan(
        string rootDirectory, IReadOnlyList<SourceGlob> exclude, string? configPath,
        IReadOnlyList<string>? claimed = null, bool workspace = false, TrulicFiles? files = null)
    {
        files ??= TrulicFiles.Disk;
        var root = Path.GetFullPath(rootDirectory);
        var sources = new List<(string Relative, string Full)>();
        var nestedConfigs = new List<string>();
        var reviewFiles = new List<string>();
        var matched = new HashSet<SourceGlob>();

        var pending = new Stack<(string Directory, string Relative)>();
        pending.Push((root, ""));
        while (pending.Count > 0)
        {
            var (directory, relative) = pending.Pop();
            if (relative.Length > 0 && claimed is not null && claimed.Any(folder => ProjectFolders.SamePath(folder, directory)))
                continue;
            if (relative.Length > 0)
            {
                var config = relative + "/" + TrulicProjectConfigLoader.FileName;
                var claimedBy = exclude.Where(glob => glob.IsMatch(config)).ToList();
                if (claimedBy.Count > 0 && files.ConfigExists(Path.Combine(directory, TrulicProjectConfigLoader.FileName)))
                {
                    matched.UnionWith(claimedBy);
                    continue;
                }
            }

            foreach (var entry in files.EntriesOf(directory))
            {
                var path = relative.Length == 0 ? entry.Name : relative + "/" + entry.Name;
                if (entry.IsDirectory)
                {
                    if (!SkippedDirectories.Contains(entry.Name))
                        pending.Push((entry.FullName, path));
                    continue;
                }

                var isConfig = relative.Length > 0
                    && entry.Name.Equals(TrulicProjectConfigLoader.FileName, StringComparison.OrdinalIgnoreCase);
                var isSource = entry.Name.EndsWith(".trulic", StringComparison.OrdinalIgnoreCase);
                if (entry.Name.EndsWith(".decisions.json", StringComparison.OrdinalIgnoreCase)
                    && !exclude.Any(glob => glob.IsMatch(path) || glob.IsMatch(path.Substring(0, path.Length - ".decisions.json".Length) + ".trulic")))
                    reviewFiles.Add(entry.FullName);
                if (!isConfig && !isSource)
                    continue;

                var excludedBy = exclude.Where(glob => glob.IsMatch(path)).ToList();
                matched.UnionWith(excludedBy);
                if (excludedBy.Count > 0)
                    continue;

                if (isConfig)
                    nestedConfigs.Add(path);
                else
                    sources.Add((path, entry.FullName));
            }
        }

        var diagnostics = new List<Diagnostic>();
        var configName = configPath ?? Path.Combine(root, TrulicProjectConfigLoader.FileName);
        if (configPath is null)
            nestedConfigs.Clear();
        var judgesGlobs = files.HoldsEveryFileUnder(root);
        foreach (var glob in exclude.Where(g => judgesGlobs && !matched.Contains(g)))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigInvalidExclude,
                $"Exclude glob '{glob.Pattern}' in '{configName}' matches no .trulic file and no trulic.json under '{root}'. Remove it, or fix the glob.",
                DiagnosticSeverity.Error,
                new SourceLocation(0, 0)));
        }

        nestedConfigs.Sort(StringComparer.Ordinal);
        foreach (var nested in nestedConfigs)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigNestedRoot,
                !workspace
                    ? $"'{nested}' is a second trulic.json inside the root '{root}'. Add an exclude glob that matches it to '{configName}': that leaves its whole directory to it as a root of its own. Or delete it."
                    : $"'{nested}' is a trulic.json inside the workspace '{root}' that 'projects' does not list. List its folder in 'projects' of '{configName}', or add an exclude glob that matches it.",
                DiagnosticSeverity.Error,
                new SourceLocation(0, 0)));
        }

        sources.Sort((a, b) => StringComparer.Ordinal.Compare(a.Relative, b.Relative));
        return new SourceScan(sources.Select(s => s.Full).ToList(), diagnostics) { ReviewFiles = reviewFiles };
    }

    /// <summary>Every <c>.cs</c> file under a project root, leaving out build/tool folders (<see cref="SkippedDirectories"/>
    /// and <c>.trulic</c>), workspace sibling folders in <paramref name="claimed"/>, and excluded nested projects.</summary>
    public static IReadOnlyList<string> ScanCSharpFiles(
        string rootDirectory,
        IReadOnlyList<SourceGlob> exclude,
        IReadOnlyList<string>? claimed = null,
        TrulicFiles? files = null)
    {
        files ??= TrulicFiles.Disk;
        var root = Path.GetFullPath(rootDirectory);
        var found = new List<(string Relative, string Full)>();

        var pending = new Stack<(string Directory, string Relative)>();
        pending.Push((root, ""));
        while (pending.Count > 0)
        {
            var (directory, relative) = pending.Pop();
            if (relative.Length > 0 && claimed is not null && claimed.Any(folder => ProjectFolders.SamePath(folder, directory)))
                continue;
            if (relative.Length > 0)
            {
                var nestedConfig = relative + "/" + TrulicProjectConfigLoader.FileName;
                if (files.ConfigExists(Path.Combine(directory, TrulicProjectConfigLoader.FileName))
                    && exclude.Any(glob => glob.IsMatch(nestedConfig)))
                {
                    continue;
                }
            }

            foreach (var entry in files.EntriesOf(directory))
            {
                var path = relative.Length == 0 ? entry.Name : relative + "/" + entry.Name;
                if (entry.IsDirectory)
                {
                    if (!SkippedDirectories.Contains(entry.Name)
                        && !string.Equals(entry.Name, ".trulic", StringComparison.Ordinal))
                    {
                        pending.Push((entry.FullName, path));
                    }
                    continue;
                }

                if (!entry.Name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    continue;
                found.Add((path, entry.FullName));
            }
        }

        found.Sort((a, b) => StringComparer.Ordinal.Compare(a.Relative, b.Relative));
        return found.Select(f => f.Full).ToList();
    }
}

public sealed record SourceScan(IReadOnlyList<string> Sources, IReadOnlyList<Diagnostic> Diagnostics)
{
    internal IReadOnlyList<string> ReviewFiles { get; init; } = [];
}
