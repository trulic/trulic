using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Golden tests over the <c>samples/bad/</c> corpus (#263): every deliberately
/// broken <c>.trulic</c> file must produce a parse or analysis error, and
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

    private static string BadSamplesDir =>
        Path.Combine(GoldenFile.RepoRoot(), "samples", "bad");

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
        var diagnostics = Diagnostics(source);

        Assert.Contains(diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [MemberData(nameof(BadSampleNames))]
    public void BadSample_DiagnosticLocations_ArePopulated(string name)
    {
        var source = ReadSample(name);
        var diagnostics = Diagnostics(source);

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
        var diagnostics = Diagnostics(source);
        Assert.NotEmpty(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, $"{name}.trulic");

        GoldenFile.AssertMatches(
            Path.Combine(ExpectedDir, name + ".txt"), rendered,
            $"Rendered diagnostic drift for samples/bad/{name}.trulic.");
    }

    /// <summary>
    /// Every golden corresponds to a live sample — stale goldens (sample
    /// deleted or renamed without regenerating) fail here.
    /// </summary>
    [Fact]
    public void NoOrphanedGoldens()
    {
        var samples = Directory.GetFiles(BadSamplesDir, "*.trulic")
            .Select(Path.GetFileNameWithoutExtension)
            .ToHashSet(StringComparer.Ordinal);

        var orphans = Directory.GetFiles(ExpectedDir, "*.txt")
            .Select(Path.GetFileNameWithoutExtension)
            .ToHashSet(StringComparer.Ordinal);
        orphans.ExceptWith(samples);

        Assert.Empty(orphans);
    }

    private static string ReadSample(string name) =>
        File.ReadAllText(Path.Combine(BadSamplesDir, name + ".trulic"));

    private static IReadOnlyList<Diagnostic> Diagnostics(string source)
    {
        var (module, parseDiagnostics) = TrulicParser.TryParse(source);
        return module is null
            ? parseDiagnostics
            : SemanticAnalyzer.Analyze([module]).Diagnostics;
    }
}
