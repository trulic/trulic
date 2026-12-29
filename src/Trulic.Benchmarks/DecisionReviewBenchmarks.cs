using System.Globalization;
using System.Text;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Lsp;
using Trulic.Lsp.Refactoring;
using Trulic.Verification;

namespace Trulic.Benchmarks;

/// <summary>
/// Benchmarks for business decisions (#2132, #2143, #2160, #2165) and editor
/// extraction refactorings (<see cref="ExtractEngine"/>, <see cref="DecisionEdits"/>).
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class DecisionReviewBenchmarks
{
    private string _tempDir = null!;
    private ParsedModule[] _modules = null!;
    private AnalysisResult _analysis = null!;
    private Dictionary<string, string> _coldFiles = null!;
    private Dictionary<string, string> _warmFiles = null!;
    private IReadOnlyList<VerificationResult> _results = null!;

    private TrulicWorkspace _lspWorkspace = null!;
    private string _extractUri = null!;
    private string _decisionUri = null!;

    [GlobalSetup]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-decision-bench-" + Guid.NewGuid().ToString("N"));
        var coldDir = Path.Combine(_tempDir, "cold");
        var warmDir = Path.Combine(_tempDir, "warm");
        Directory.CreateDirectory(coldDir);
        Directory.CreateDirectory(warmDir);

        _modules = BuildDecisionCorpus(moduleCount: 5, decisionsPerModule: 4);
        _analysis = SemanticAnalyzer.Analyze(_modules);
        if (_analysis.Diagnostics.Any(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error))
            throw new InvalidOperationException("Decision corpus has analysis errors: " + string.Join("; ", _analysis.Diagnostics));

        _coldFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        _warmFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < _modules.Length; i++)
        {
            var m = _modules[i];
            var text = m.SyntaxTree.Text;
            var coldPath = Path.Combine(coldDir, $"Mod{i}.trulic");
            var warmPath = Path.Combine(warmDir, $"Mod{i}.trulic");
            File.WriteAllText(coldPath, text);
            File.WriteAllText(warmPath, text);
            _coldFiles[m.Name] = coldPath;
            _warmFiles[m.Name] = warmPath;
        }

        // Run verification once so specification targets have real evidence.
        var run = VerifyRunner.RunFiles([.. _warmFiles.Values], cacheRoot: null, configDirectory: warmDir);
        _results = run.Results;

        // Seed .decisions.json files for the warm-match benchmark.
        var initialComparisons = DecisionReviews.Compare(_analysis, _warmFiles, warmDir, _results, _ => { });
        foreach (var group in initialComparisons.GroupBy(c => _warmFiles[c.Decision.Module]))
        {
            var reviewPath = Path.ChangeExtension(group.Key, ".decisions.json");
            var reviewed = group
                .Select(c => new ReviewedTarget(c.Current, "Reviewer", new DateOnly(2026, 12, 28)))
                .ToArray();
            var reviewFile = new ReviewFile(1, reviewed);
            File.WriteAllText(reviewPath, JsonSerializer.Serialize(reviewFile, ReviewFile.Options));
        }

        // Verify warm match produces zero needs-review warnings.
        var warmWarnings = 0;
        var warmComparisons = DecisionReviews.Compare(_analysis, _warmFiles, warmDir, _results, d =>
        {
            if (d.Diagnostic.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.DecisionNeedsReview)
                warmWarnings++;
        });
        if (warmComparisons.Count == 0 || warmWarnings != 0)
            throw new InvalidOperationException($"Warm decision review setup expected 0 needs-review warnings, got {warmWarnings} over {warmComparisons.Count} targets.");

        // LSP workspace for ExtractType, ExtractFunction, and DecisionEdits.Extract.
        _lspWorkspace = new TrulicWorkspace();
        _extractUri = "file:///bench/Extract.trulic";
        _lspWorkspace.OpenDocument(_extractUri, """
            module Bench.Extract

            error ValidationError {
              InvalidAmount
            }

            pure Charge(amount: Decimal, rate: Decimal): Decimal
              check amount > 0.0 rejects InvalidAmount
              rejects ValidationError
            {
              let base = amount * rate
              return base + 1.0
            }
            """, version: 1);

        _decisionUri = "file:///bench/InlineDecision.trulic";
        _lspWorkspace.OpenDocument(_decisionUri, """
            module Bench.InlineDecision

            pure Refund(days: Integer): Boolean {
              return days <= 14 [# "How long is the refund window?"]
            }
            """, version: 1);

        if (Lsp_ExtractType() == 0)
            throw new InvalidOperationException("ExtractType benchmark must produce edits.");
        if (Lsp_ExtractFunction() == 0)
            throw new InvalidOperationException("ExtractFunction benchmark must produce edits.");
        if (Lsp_ExtractDecision() == 0)
            throw new InvalidOperationException("DecisionEdits.Extract benchmark must produce edits.");
    }

    [GlobalCleanup]
    public void Cleanup() => BenchmarkHelpers.DeleteDirectoryBestEffort(_tempDir);

    [Benchmark(Baseline = true, Description = "DecisionIndex.Bind: 20 decisions (5 modules)")]
    public int BindDecisions_20Decisions() =>
        SemanticAnalyzer.Analyze(_modules).Decisions.Entries.Count;

    [Benchmark(Description = "DecisionReviews.Compare: cold (no .decisions.json)")]
    public int CompareReviews_Cold() =>
        DecisionReviews.Compare(_analysis, _coldFiles, Path.Combine(_tempDir, "cold"), _results, _ => { }).Count;

    [Benchmark(Description = "DecisionReviews.Compare: warm match (40 targets)")]
    public int CompareReviews_WarmMatch() =>
        DecisionReviews.Compare(_analysis, _warmFiles, Path.Combine(_tempDir, "warm"), _results, _ => { }).Count;

    [Benchmark(Description = "LSP ExtractType: check clause to alias")]
    public int Lsp_ExtractType() =>
        ExtractEngine.ExtractType(_lspWorkspace, _extractUri, 8, 5, "PositiveAmount").Edits?.Count ?? 0;

    [Benchmark(Description = "LSP ExtractFunction: expression to pure function")]
    public int Lsp_ExtractFunction() =>
        ExtractEngine.ExtractFunction(_lspWorkspace, _extractUri, 11, 14, 11, 27, "ComputeBase").Edits?.Count ?? 0;

    [Benchmark(Description = "LSP DecisionEdits.Extract: inline question to named decision")]
    public int Lsp_ExtractDecision() =>
        DecisionEdits.Extract(_lspWorkspace, _decisionUri, 4, 24, version: 1, "RefundWindow").Edits?.Count ?? 0;

    internal static ParsedModule[] BuildDecisionCorpus(int moduleCount, int decisionsPerModule)
    {
        var result = new ParsedModule[moduleCount];
        for (var m = 0; m < moduleCount; m++)
        {
            var sb = new StringBuilder();
            sb.AppendLine(CultureInfo.InvariantCulture, $"module Bench.Decisions{m}");
            sb.AppendLine();
            for (var d = 0; d < decisionsPerModule; d++)
            {
                var limit = 10 + m * 5 + d;
                var name = $"Rule{d}";
                var id = $"Policy{m}_{d}";
                sb.AppendLine(CultureInfo.InvariantCulture, $$"""
                    pure {{name}}(days: Integer): Boolean {
                      return days <= {{limit}} [#{{id}}]

                      verify "boundary" {
                        ({{limit}}) == true [#{{id}}]
                        ({{limit + 1}}) == false
                      }
                    }

                    [#{{id}}]: "What is the limit for {{name}}?" {
                      decision "{{limit}} days."
                      date "2026-12-28"
                      because "Policy specification {{m}}.{{d}}"
                    }

                    """);
            }
            result[m] = TrulicParser.Parse(sb.ToString());
        }
        return result;
    }
}
