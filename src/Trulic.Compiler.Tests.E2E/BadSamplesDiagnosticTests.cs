using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Each deliberately broken <c>samples/bad/*.trulic</c> file must produce an
/// error, and its whole rendered diagnostic output is pinned by
/// <c>samples/bad/expected/&lt;name&gt;.txt</c>.
/// </summary>
public class BadSamplesDiagnosticTests
{
    private static readonly string BadSamplesDir = Path.Combine(GoldenFile.RepoRoot(), "samples", "bad");

    public static TheoryData<string> BadSampleNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Directory.GetFiles(BadSamplesDir, "*.trulic")
                     .Select(p => Path.GetFileNameWithoutExtension(p))
                     .OrderBy(n => n, StringComparer.Ordinal))
        {
            data.Add(name);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(BadSampleNames))]
    public void BadSample_RenderedDiagnostics_MatchGolden(string name)
    {
        var source = File.ReadAllText(Path.Combine(BadSamplesDir, name + ".trulic"));
        var (module, parseDiagnostics) = TrulicParser.TryParse(source);
        var diagnostics = module is null ? parseDiagnostics : SemanticAnalyzer.Analyze([module]).Diagnostics;

        Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        GoldenFile.AssertMatches(
            Path.Combine(BadSamplesDir, "expected", name + ".txt"),
            DiagnosticRenderer.RenderAll(diagnostics, source, name + ".trulic"),
            $"Rendered diagnostic drift for samples/bad/{name}.trulic.");
    }
}
