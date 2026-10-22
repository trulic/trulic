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
    /// String comparer used to hash and compare file paths for cleanup
    /// matching. Callers that compare or hash path strings (e.g.
    /// <see cref="HashSet{T}"/>) should use this comparer so cleanup works
    /// reliably without special-casing at every call site.
    /// <para>
    /// Defaults to <see cref="StringComparer.OrdinalIgnoreCase"/> on
    /// Windows and macOS and <see cref="StringComparer.Ordinal"/> on
    /// other platforms. This is an approximation — real filesystem
    /// case-sensitivity is a per-volume property (HFS+/APFS default to
    /// case-insensitive but can be formatted otherwise; NTFS is
    /// configurable per directory on Windows). The default errs on the
    /// side of case-insensitive for the two platforms whose default
    /// filesystems are typically case-insensitive, because the failure
    /// mode of "false cleanup mismatch" (a just-emitted file is treated
    /// as stale and deleted) is worse than "false cleanup match"
    /// (a stale file from a case-renamed module lingers until the next
    /// run that actually overwrites it).
    /// </para>
    /// </summary>
    public static StringComparer PathComparer { get; } = IsCaseInsensitivePlatform()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private static bool IsCaseInsensitivePlatform() =>
        System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
            System.Runtime.InteropServices.OSPlatform.Windows)
        || System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
            System.Runtime.InteropServices.OSPlatform.OSX);

    /// <summary>
    /// The outcome of a single cleanup pass.
    /// <see cref="DeletedPaths"/> contains the full paths of files that were
    /// successfully removed. <see cref="Errors"/> contains one entry per
    /// file the cleanup tried to delete but couldn't — covers file locks
    /// (<see cref="System.IO.IOException"/>), permission denials
    /// (<see cref="UnauthorizedAccessException"/>), and security policy
    /// denials (<see cref="System.Security.SecurityException"/>).
    /// </summary>
    public sealed record CleanupResult(
        IReadOnlyList<string> DeletedPaths,
        IReadOnlyList<(string Path, string Error)> Errors);

    /// <summary>
    /// Reads the manifest from a previous run and returns the recorded
    /// file paths resolved relative to <paramref name="outputDir"/>.
    /// Returns an empty set if the manifest doesn't exist or can't be read —
    /// those cases are treated as "no prior state, nothing to clean up".
    /// Paths are hashed using <see cref="PathComparer"/> so lookups match
    /// the host filesystem's case sensitivity.
    /// <para>
    /// Defensive against tampered manifests: rooted entries (e.g.
    /// <c>/etc/passwd</c>) and <c>../</c>-style traversal that escapes
    /// <paramref name="outputDir"/> are silently skipped instead of being
    /// added to the set. This ensures <see cref="CleanupStale"/> can never
    /// delete files outside the output directory even if the manifest
    /// file was edited by hand or corrupted.
    /// </para>
    /// </summary>
    public static HashSet<string> Read(string manifestPath, string outputDir)
    {
        var result = new HashSet<string>(PathComparer);
        if (!File.Exists(manifestPath))
            return result;

        var baseDir = Path.GetFullPath(outputDir);
        var baseWithSep = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                  + Path.DirectorySeparatorChar;

        try
        {
            foreach (var line in File.ReadAllLines(manifestPath))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;

                // Rooted entries are always rejected — a well-formed manifest
                // written by Write() only ever contains relative paths.
                if (Path.IsPathRooted(trimmed)) continue;

                // Per-line try/catch: a single malformed entry (invalid path
                // characters, unsupported format, exceeds platform limits)
                // must skip just that line and keep the surrounding valid
                // entries usable. Without this, one bad line would crash
                // the docs render of `trulic compile` instead of falling back to "no prior
                // state for that entry" as the docstring promises.
                string resolved;
                try
                {
                    resolved = Path.GetFullPath(Path.Combine(outputDir, trimmed));
                }
                catch (ArgumentException)
                {
                    continue;
                }
                catch (NotSupportedException)
                {
                    continue;
                }
                catch (PathTooLongException)
                {
                    continue;
                }

                // Sandbox check: the resolved path must live under the output
                // directory. Rejects `../README.md` and similar traversal
                // attempts that would otherwise expand `CleanupStale`'s scope
                // to arbitrary files.
                var comparison = PathComparer == StringComparer.OrdinalIgnoreCase
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
                if (!resolved.StartsWith(baseWithSep, comparison)) continue;

                result.Add(resolved);
            }
        }
        catch (IOException)
        {
            // Corrupt / unreadable manifest — silently fall back to no prior
            // state. Worst case is a stale file remains until the next run.
        }
        catch (UnauthorizedAccessException)
        {
            // Access denied — treat as no prior state.
        }
        catch (System.Security.SecurityException)
        {
            // Security policy denied access — treat as no prior state.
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
    /// <remarks>
    /// Catches the filesystem-level exceptions <see cref="File.Delete"/> is
    /// documented to throw for runtime conditions (<see cref="IOException"/>
    /// for locks, <see cref="UnauthorizedAccessException"/> for permissions,
    /// <see cref="System.Security.SecurityException"/> for security policy)
    /// and reports them in <see cref="CleanupResult.Errors"/> rather than
    /// letting them bubble up. Argument-level failures
    /// (<see cref="ArgumentException"/>, <see cref="PathTooLongException"/>,
    /// etc.) indicate programmer errors in our path construction and are
    /// deliberately left unhandled so they surface during development.
    /// </remarks>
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
            catch (UnauthorizedAccessException ex)
            {
                errors.Add((path, ex.Message));
            }
            catch (System.Security.SecurityException ex)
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
    /// Uses <see cref="PathComparer"/> for the prefix check so Windows and
    /// macOS casing differences (drive letter case, segment case from
    /// <see cref="Path.GetFullPath"/>) don't cause the helper to emit
    /// absolute paths and leak checkout paths into the committed
    /// manifest.
    /// </para>
    /// <para>
    /// Throws <see cref="ArgumentException"/> when <paramref name="fullPath"/>
    /// is not a descendant of <paramref name="baseDir"/>. This is a
    /// programmer-error guard: the CLI only ever tracks files it wrote
    /// under its own output directory, so an out-of-base path indicates
    /// a bug; without the guard a crafted manifest could leak absolute
    /// paths and make cleanup delete arbitrary files.
    /// </para>
    /// <para>
    /// Hand-written because <c>Path.GetRelativePath</c> is not
    /// available on <c>netstandard2.0</c>, which is the target framework
    /// required for source-generator compatibility.
    /// </para>
    /// </summary>
    private static string ToRelative(string baseDir, string fullPath)
    {
        var normalizedBase = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                     + Path.DirectorySeparatorChar;
        var comparison = PathComparer == StringComparer.OrdinalIgnoreCase
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!fullPath.StartsWith(normalizedBase, comparison))
        {
            throw new ArgumentException(
                $"Path '{fullPath}' is outside the manifest base directory '{baseDir}'. " +
                "The documentation CLI may only track files it writes under the output directory.",
                nameof(fullPath));
        }
        var relative = fullPath.Substring(normalizedBase.Length);
        return relative.Replace('\\', '/');
    }
}
