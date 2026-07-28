using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Compiles the first <c>```trulic</c> code block in the onboarding docs
/// (README, getting-started) end to end — parse, semantic analysis, C# emit,
/// and Roslyn compile. Those "first example" snippets are meant to be complete,
/// copy-pasteable modules, but docs aren't otherwise run through the compiler by
/// CI, so they had drifted into non-compiling source (#409). The emit+compile
/// step matters: an undeclared rejection (e.g. an alias <c>rejects</c> naming an
/// error the module never defines) is not flagged by semantic analysis today, so
/// only feeding the emitted C# to Roslyn catches it.
/// </summary>
public class DocExampleCompilationTests
{
    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/getting-started.md")]
    public void OnboardingExample_CompilesEndToEnd(string relativePath)
    {
        var source = FirstTrulicBlock(Path.Combine(GoldenFile.RepoRoot(), relativePath));

        var (module, parseDiagnostics) = TrulicParser.TryParse(source);
        AssertNoErrors(parseDiagnostics, relativePath, "parse");
        Assert.NotNull(module);

        var analysis = SemanticAnalyzer.Analyze([module!]);
        AssertNoErrors(analysis.Diagnostics, relativePath, "semantic analysis");

        var emitted = CSharpEmitter.Emit(module!).ToList();
        Assert.NotEmpty(emitted);
        var trees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();
        var compilation = CSharpCompilation.Create(
            "DocExampleAssembly",
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        RoslynCompilationAssert.NoErrors(
            compilation, emitted,
            $"The first `trulic` block in {relativePath} emitted C# that does not compile");
    }

    private static void AssertNoErrors(
        IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> diagnostics, string path, string phase)
    {
        var errors = diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"  {d.Code} @ {d.Location.Line}:{d.Location.Column}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            $"The first `trulic` block in {path} failed {phase} — onboarding code " +
            $"must compile:\n{string.Join("\n", errors)}");
    }

    private static string FirstTrulicBlock(string path)
    {
        // The opening fence may carry an info string (`emit`, `ignore`), so the
        // language token is not necessarily the whole line — #586 flagged
        // getting-started's first block `emit` and an anchored `\n` here
        // silently skipped past it to a LATER block.
        var text = File.ReadAllText(path).Replace("\r\n", "\n");
        var match = Regex.Match(text, "```trulic[^\n]*\n(.*?)```", RegexOptions.Singleline);
        Assert.True(match.Success, $"No ```trulic code block found in {path}");
        return match.Groups[1].Value;
    }
}
