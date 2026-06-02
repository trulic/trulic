using System.Text;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Golden tests over the <c>samples/bad/</c> corpus (#263): every deliberately
/// broken <c>.trulic</c> file must produce at least one error diagnostic, and
/// its full rendered diagnostic output is locked by a snapshot under
/// <c>samples/bad/expected/</c>.
/// <para>
/// Regenerate intentionally-changed goldens with <c>UPDATE_GOLDENS=1</c>.
/// </para>
/// </summary>
public class BadSamplesDiagnosticTests
{
    /// <summary>
    /// Acceptance criterion from #263: the corpus spans the grammar with at
    /// least 30 deliberately-broken files.
    /// </summary>
    private const int MinimumCorpusSize = 30;

    private static bool UpdateGoldens =>
        Environment.GetEnvironmentVariable("UPDATE_GOLDENS") is { } v
        && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase));

    private static string BadSamplesDir =>
        Path.Combine(RepoRoot(), "samples", "bad");

    private static string ExpectedDir =>
        Path.Combine(BadSamplesDir, "expected");

    public static TheoryData<string> BadSampleNames()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.GetFiles(BadSamplesDir, "*.trulic")
                     .Select(Path.GetFileNameWithoutExtension)
                     .OrderBy(n => n, StringComparer.Ordinal))
        {
            data.Add(file!);
        }
        return data;
    }

    [Fact]
    public void Corpus_HasAtLeastThirtyFiles()
    {
        var count = Directory.GetFiles(BadSamplesDir, "*.trulic").Length;
        Assert.True(count >= MinimumCorpusSize,
            $"samples/bad/ must contain at least {MinimumCorpusSize} broken files (found {count}).");
    }

    [Theory]
    [MemberData(nameof(BadSampleNames))]
    public void BadSample_ProducesErrorDiagnostics(string name)
    {
        var source = ReadSample(name);
        var (module, diagnostics) = TrulicParser.TryParse(source);

        Assert.True(
            module is null || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error),
            $"samples/bad/{name}.trulic parsed cleanly — a 'bad' sample must fail to parse.");
        Assert.NotEmpty(diagnostics);
    }

    [Theory]
    [MemberData(nameof(BadSampleNames))]
    public void BadSample_DiagnosticLocations_ArePopulated(string name)
    {
        var source = ReadSample(name);
        var (_, diagnostics) = TrulicParser.TryParse(source);

        foreach (var diag in diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
        {
            Assert.True(diag.Location.Line > 0,
                $"{name}: diagnostic '{diag.Message}' has no line number.");
            Assert.True(diag.Location.Column > 0,
                $"{name}: diagnostic '{diag.Message}' has no column.");
        }
    }

    [Theory]
    [MemberData(nameof(BadSampleNames))]
    public void BadSample_RenderedDiagnostics_MatchSnapshot(string name)
    {
        var source = ReadSample(name);
        var (_, diagnostics) = TrulicParser.TryParse(source);
        Assert.NotEmpty(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, $"{name}.trulic");
        var actual = rendered.Replace("\r\n", "\n").TrimEnd('\n') + "\n";

        var snapshotPath = Path.Combine(ExpectedDir, name + ".txt");

        if (UpdateGoldens)
        {
            Directory.CreateDirectory(ExpectedDir);
            File.WriteAllText(snapshotPath, actual);
            return;
        }

        Assert.True(File.Exists(snapshotPath),
            $"Golden missing: {snapshotPath}. Run with UPDATE_GOLDENS=1 to create it.\n" +
            $"Rendered output was:\n{actual}");

        var expected = File.ReadAllText(snapshotPath).Replace("\r\n", "\n");
        if (expected != actual)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Rendered diagnostic drift for samples/bad/{name}.trulic.");
            sb.AppendLine("If the new output is intentional, re-run with UPDATE_GOLDENS=1 and review the diff.");
            sb.AppendLine("--- expected ---");
            sb.AppendLine(expected);
            sb.AppendLine("--- actual ---");
            sb.AppendLine(actual);
            Assert.Fail(sb.ToString());
        }
    }

    /// <summary>
    /// Every golden corresponds to a live sample — stale goldens (sample
    /// deleted or renamed without regenerating) fail here.
    /// </summary>
    [Fact]
    public void NoOrphanedGoldens()
    {
        if (!Directory.Exists(ExpectedDir))
            return;

        var samples = Directory.GetFiles(BadSamplesDir, "*.trulic")
            .Select(Path.GetFileNameWithoutExtension)
            .ToHashSet(StringComparer.Ordinal);

        var orphans = Directory.GetFiles(ExpectedDir, "*.txt")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(g => !samples.Contains(g))
            .ToList();

        Assert.True(orphans.Count == 0,
            "Goldens without a matching sample (delete them or restore the sample): " +
            string.Join(", ", orphans));
    }

    private static string ReadSample(string name) =>
        File.ReadAllText(Path.Combine(BadSamplesDir, name + ".trulic"));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src"))
                && Directory.Exists(Path.Combine(dir.FullName, "samples")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate repo root (a directory containing both 'src' and 'samples').");
    }
}
