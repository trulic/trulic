using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Compiles the first <c>```trulic</c> code block in the onboarding docs
/// (README, getting-started). Those "first example" snippets are meant to be
/// complete, copy-pasteable modules — but docs aren't otherwise run through the
/// compiler by CI, so they had silently drifted into non-compiling source
/// (#409: a reserved-word parameter and a missing statement terminator). This
/// guards the exact path a newcomer follows.
/// </summary>
public class DocExampleCompilationTests
{
    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/getting-started.md")]
    public void OnboardingExample_ParsesAndAnalyzesWithoutErrors(string relativePath)
    {
        var source = FirstTrulicBlock(Path.Combine(GoldenFile.RepoRoot(), relativePath));

        var (module, parseDiagnostics) = TrulicParser.TryParse(source);
        AssertNoErrors(parseDiagnostics, relativePath, "parse");
        Assert.NotNull(module);

        var analysis = SemanticAnalyzer.Analyze([module!]);
        AssertNoErrors(analysis.Diagnostics, relativePath, "semantic analysis");
    }

    private static void AssertNoErrors(
        IReadOnlyList<Diagnostic> diagnostics, string path, string phase)
    {
        var errors = diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"  {d.Code} @ {d.Location.Line}:{d.Location.Column}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            $"The first `trulic` block in {path} failed {phase} — onboarding code " +
            $"must compile:\n{string.Join("\n", errors)}");
    }

    private static string FirstTrulicBlock(string path)
    {
        var text = File.ReadAllText(path).Replace("\r\n", "\n");
        var match = Regex.Match(text, "```trulic\n(.*?)```", RegexOptions.Singleline);
        Assert.True(match.Success, $"No ```trulic code block found in {path}");
        return match.Groups[1].Value;
    }
}
