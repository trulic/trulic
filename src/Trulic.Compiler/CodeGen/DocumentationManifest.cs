namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Tracks which files the documentation emitters wrote on a given run so the
/// next run can identify and delete stale artifacts (e.g. when a module was
/// renamed or deleted). The manifest is a plain text file listing one path
/// per line, stored relative to the output directory and always using
/// forward slashes so it round-trips identically on Windows and Unix and
/// can be committed alongside <c>docs/generated/</c> without leaking
/// developer checkout paths.
/// </summary>
/// <remarks>
/// The cleanup logic lives here (not in the CLI command) for two reasons:
/// <list type="bullet">
/// <item>It is pure file I/O with no dependency on Spectre.Console, so it
/// stays testable from the compiler test projects without pulling the CLI
/// (and its transitive dependencies) into the coverage surface.</item>
/// <item>The coverage enforcement step in CI measures the aggregate across
/// every referenced assembly; keeping integration glue out of the test
/// reference graph keeps the thresholds meaningful.</item>
/// </list>
/// </remarks>
public static class DocumentationManifest
{
    /// <summary>Default file name used under the output directory.</summary>
    public const string FileName = ".trulic-docs-manifest";

    /// <summary>
    /// The outcome of a single cleanup pass.
    /// <see cref="DeletedPaths"/> contains the full paths of files that were
    /// successfully removed. <see cref="Errors"/> contains any
    /// <see cref="System.IO.IOException"/> messages for files that were
    /// supposed to be deleted but could not be (typically because the file
    /// is locked by another process).
    /// </summary>
    public sealed record CleanupResult(
        IReadOnlyList<string> DeletedPaths,
        IReadOnlyList<(string Path, string Error)> Errors);

    /// <summary>
    /// Reads the manifest from a previous run and returns the recorded
    /// file paths resolved relative to <paramref name="outputDir"/>.
    /// Returns an empty set if the manifest doesn't exist or can't be read —
    /// those cases are treated as "no prior state, nothing to clean up".
    /// </summary>
    public static HashSet<string> Read(string manifestPath, string outputDir)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (!File.Exists(manifestPath))
            return result;
        try
        {
            foreach (var line in File.ReadAllLines(manifestPath))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;
                var resolved = Path.IsPathRooted(trimmed)
                    ? trimmed
                    : Path.Combine(outputDir, trimmed);
                result.Add(Path.GetFullPath(resolved));
            }
        }
        catch (IOException)
        {
            // Corrupt / unreadable manifest — silently fall back to no prior
            // state. Worst case is a stale file remains until the next run.
        }
        return result;
    }

    /// <summary>
    /// Writes the current run's written-paths set to disk so the next run
    /// can diff against it. Paths are stored relative to
    /// <paramref name="outputDir"/>, sorted ordinally, and always use
    /// forward slashes.
    /// </summary>
    public static void Write(string manifestPath, string outputDir, IEnumerable<string> writtenPaths)
    {
        var baseDir = Path.GetFullPath(outputDir);
        var sorted = writtenPaths
            .Select(p => ToRelative(baseDir, Path.GetFullPath(p)))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        File.WriteAllLines(manifestPath, sorted);
    }

    /// <summary>
    /// Deletes every path that appeared in the previous manifest but was not
    /// written during the current run. Files the caller never tracked —
    /// such as a hand-authored <c>README.md</c> in the output directory —
    /// are never eligible for deletion, because they never appear in a
    /// manifest.
    /// </summary>
    public static CleanupResult CleanupStale(
        HashSet<string> previousManifest,
        HashSet<string> currentWrittenPaths)
    {
        var deleted = new List<string>();
        var errors = new List<(string Path, string Error)>();
        foreach (var path in previousManifest)
        {
            if (currentWrittenPaths.Contains(path)) continue;
            if (!File.Exists(path)) continue;
            try
            {
                File.Delete(path);
                deleted.Add(path);
            }
            catch (IOException ex)
            {
                errors.Add((path, ex.Message));
            }
        }
        return new CleanupResult(deleted, errors);
    }

    /// <summary>
    /// Returns <paramref name="fullPath"/> rewritten relative to
    /// <paramref name="baseDir"/>, always using forward slashes so the
    /// resulting manifest lines are identical on Windows and Unix.
    /// <para>
    /// Hand-written because <see cref="Path.GetRelativePath"/> is not
    /// available on <c>netstandard2.0</c>, which is the target framework
    /// required for source-generator compatibility.
    /// </para>
    /// </summary>
    private static string ToRelative(string baseDir, string fullPath)
    {
        var normalizedBase = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                     + Path.DirectorySeparatorChar;
        string relative;
        if (fullPath.StartsWith(normalizedBase, StringComparison.Ordinal))
        {
            relative = fullPath.Substring(normalizedBase.Length);
        }
        else
        {
            // Fall back to the absolute path if the caller passed something
            // outside the output directory — still better than crashing.
            relative = fullPath;
        }
        return relative.Replace('\\', '/');
    }
}
