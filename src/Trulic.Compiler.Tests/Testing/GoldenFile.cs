using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text;
using Xunit;

namespace Trulic.Testing;

/// <summary>
/// Shared golden-file plumbing for snapshot tests: locating the repo root,
/// honoring <c>UPDATE_GOLDENS</c>, and reporting drift with a full diff.
/// <para>
/// One definition, many callers: this file is <c>Compile</c>-linked into every
/// test project that needs it (the same pattern as <see cref="TestRepo"/>), so
/// the <c>UPDATE_GOLDENS</c> contract and the drift report live in exactly one
/// place rather than being copied per project.
/// </para>
/// </summary>
[ExcludeFromCodeCoverage(Justification =
    "Golden-file harness: the regeneration and drift-reporting branches only " +
    "execute when goldens are being updated or have drifted, never in a passing run.")]
internal static class GoldenFile
{
    public static bool UpdateGoldens =>
        Environment.GetEnvironmentVariable("UPDATE_GOLDENS") is { } v
        && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Compares rendered content against a committed golden file, regenerating
    /// it instead when <c>UPDATE_GOLDENS</c> is set. Content is normalized to
    /// LF with a single trailing newline.
    /// </summary>
    public static void AssertMatches(string goldenPath, string content, string driftHint)
    {
        var actual = content.Replace("\r\n", "\n").TrimEnd('\n') + "\n";

        if (UpdateGoldens)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(goldenPath)!);
            File.WriteAllText(goldenPath, actual);
            return;
        }

        Assert.True(File.Exists(goldenPath),
            $"Golden missing: {goldenPath}. Run with UPDATE_GOLDENS=1 to create it.\n" +
            $"Rendered output was:\n{actual}");

        var expected = File.ReadAllText(goldenPath).Replace("\r\n", "\n");
        if (expected != actual)
        {
            var sb = new StringBuilder();
            sb.AppendLine(driftHint);
            sb.AppendLine("If the new output is intentional, re-run with UPDATE_GOLDENS=1 and review the diff.");
            sb.AppendLine("--- expected ---");
            sb.AppendLine(expected);
            sb.AppendLine("--- actual ---");
            sb.AppendLine(actual);
            Assert.Fail(sb.ToString());
        }
    }

    /// <summary>Walks up from the test bin directory to the repository root.</summary>
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src"))
                && Directory.Exists(Path.Combine(dir.FullName, "docs"))
                && Directory.Exists(Path.Combine(dir.FullName, "samples")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate repo root (a directory containing 'src', 'docs', and 'samples').");
    }
}
