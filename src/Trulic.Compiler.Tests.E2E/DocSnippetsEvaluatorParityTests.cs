using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Testing;
using Trulic.Verification.Internal;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>The Core-IR evaluator against the emitted C# over every documentation block whose rows run: each row the
/// evaluator runs gives the evidence the emitted C# gives.</summary>
public sealed class DocSnippetsEvaluatorParityTests
{
    [Fact]
    public void ExecutedDocSnippets_EvaluatorEvidenceMatchesEmittedCSharp()
    {
        var snippets = DocsSnippetsCompilationTests.AllSnippets(GoldenFile.RepoRoot())
            .Where(snippet => snippet.RequiresEmit && !snippet.SkipsVerifyExecution)
            .ToList();
        Assert.NotEmpty(snippets);

        var failures = new StringBuilder();
        var compared = 0;
        foreach (var snippet in snippets)
        {
            var where = $"{snippet.RelativePath}#{snippet.BlockIndex}";
            var (module, parseDiagnostics) = TrulicParser.TryParse(DocSnippetChecker.Prepare(snippet.Code));
            Assert.True(module is not null && !parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error), where);
            var analysis = SemanticAnalyzer.Analyze([module!]);
            if (analysis.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                continue;
            var comparison = CoreEvaluatorParity.Compare(analysis.Modules.ToList(), [where], config: null);
            if (!comparison.Ran || comparison.Mismatches.Count > 0)
                failures.AppendLine($"{where}:").AppendLine(comparison.Report);
            compared += comparison.Compared;
        }

        Assert.True(failures.Length == 0, failures.ToString());
        Assert.True(compared > 0, "the evaluator ran no row of the documentation");
    }
}
