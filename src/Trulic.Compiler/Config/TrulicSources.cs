using System.IO;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Config;

/// <summary>
/// The one rule for which <c>.trulic</c> files belong to a Trulic system
/// (#922): every <c>**/*.trulic</c> under the root, except files inside a
/// directory named in <see cref="SkippedDirectories"/>, files that an
/// <c>exclude</c> glob of the root <c>trulic.json</c> matches, and every file
/// under a directory whose own <c>trulic.json</c> an exclude glob matches:
/// that directory is the root of another system, which owns all of it. The
/// CLI and the language server scan with <see cref="Scan"/>; the source
/// generator, which cannot read the filesystem, filters the files MSBuild
/// hands it with <see cref="IsSource"/>. <c>.gitignore</c> is not read.
/// </summary>
public static class TrulicSources
{
    /// <summary>Directory names the scan never enters, at any depth.</summary>
    public static IReadOnlyList<string> SkippedDirectories { get; } = ["bin", "obj", ".git", "node_modules"];

    /// <summary>
    /// Whether the <c>.trulic</c> file at <paramref name="relativePath"/>
    /// (relative to the root, <c>/</c> separators) is a source of the system.
    /// <paramref name="hasConfig"/> answers whether a <c>trulic.json</c> sits
    /// at a root-relative path; without it no directory is taken for a nested
    /// root.
    /// </summary>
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

    /// <summary>
    /// <paramref name="path"/> relative to <paramref name="rootDirectory"/>
    /// with <c>/</c> separators, or null when the file is not under it.
    /// </summary>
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

    /// <summary>
    /// Every source under <paramref name="rootDirectory"/>, as full paths in
    /// ordinal order of their root-relative paths, plus the errors the scan
    /// found: an exclude glob that matches no <c>.trulic</c> file and no
    /// <c>trulic.json</c> (<see cref="DiagnosticCodes.ConfigInvalidExclude"/>),
    /// and a <c>trulic.json</c> below the root that no exclude glob matches
    /// (<see cref="DiagnosticCodes.ConfigNestedRoot"/>). A matched
    /// <c>trulic.json</c> is the root of another system, which the CLI uses
    /// when it runs inside that directory, so the scan leaves its whole
    /// directory out. <paramref name="configPath"/> names
    /// the root's <c>trulic.json</c> in messages. It is null for a folder with
    /// no root, which the language server scans with its defaults; such a
    /// folder has no layout to break, so it reports no nested root.
    /// </summary>
    public static SourceScan Scan(string rootDirectory, IReadOnlyList<SourceGlob> exclude, string? configPath)
    {
        var root = Path.GetFullPath(rootDirectory);
        var sources = new List<(string Relative, string Full)>();
        var nestedConfigs = new List<string>();
        var matched = new HashSet<SourceGlob>();

        // Reparse points are not entered, so a directory link cannot loop the
        // walk or pull in files from outside the root.
        var pending = new Stack<(DirectoryInfo Directory, string Relative)>();
        pending.Push((new DirectoryInfo(root), ""));
        while (pending.Count > 0)
        {
            var (directory, relative) = pending.Pop();
            if (relative.Length > 0)
            {
                var config = relative + "/" + TrulicProjectConfigLoader.FileName;
                var claimedBy = exclude.Where(glob => glob.IsMatch(config)).ToList();
                if (claimedBy.Count > 0 && File.Exists(Path.Combine(directory.FullName, TrulicProjectConfigLoader.FileName)))
                {
                    matched.UnionWith(claimedBy);
                    continue;
                }
            }

            FileSystemInfo[] entries;
            try
            {
                entries = directory.GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                var path = relative.Length == 0 ? entry.Name : relative + "/" + entry.Name;
                if (entry is DirectoryInfo child)
                {
                    if (!SkippedDirectories.Contains(child.Name)
                        && (child.Attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        pending.Push((child, path));
                    }
                    continue;
                }

                var isConfig = relative.Length > 0
                    && entry.Name.Equals(TrulicProjectConfigLoader.FileName, StringComparison.Ordinal);
                var isSource = entry.Name.EndsWith(".trulic", StringComparison.Ordinal);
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
        foreach (var glob in exclude.Where(g => !matched.Contains(g)))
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
                $"'{nested}' is a second trulic.json inside the root '{root}'. Add an exclude glob that matches it to '{configName}': that leaves its whole directory to it as a root of its own. Or delete it.",
                DiagnosticSeverity.Error,
                new SourceLocation(0, 0)));
        }

        sources.Sort((a, b) => StringComparer.Ordinal.Compare(a.Relative, b.Relative));
        return new SourceScan(sources.Select(s => s.Full).ToList(), diagnostics);
    }
}

/// <summary>The result of <see cref="TrulicSources.Scan"/>.</summary>
/// <param name="Sources">Full paths, in ordinal order of their root-relative paths.</param>
/// <param name="Diagnostics">Errors in the root's exclude list or layout.</param>
public sealed record SourceScan(IReadOnlyList<string> Sources, IReadOnlyList<Diagnostic> Diagnostics);
