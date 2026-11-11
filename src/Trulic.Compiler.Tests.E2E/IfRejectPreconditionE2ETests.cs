using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// End-to-end coverage for the <c>if</c>-reject → <c>check</c> precondition
/// analyzer and rewriter (#209): it stays silent on the canonical example /
/// stdlib tree (those functions already use declarative <c>check</c>), and the
/// rewrite round-trips on a realistic module without changing its meaning.
/// </summary>
public class IfRejectPreconditionE2ETests
{
    private static readonly string[] CorpusDirs =
    {
        Path.Combine(AppContext.BaseDirectory, "examples"),
        Path.Combine(AppContext.BaseDirectory, "stdlib"),
    };

    [Fact]
    public void Analyzer_IsSilent_OnCanonicalExamplesAndStdlib()
    {
        // The whole shipped corpus already expresses preconditions declaratively,
        // so the analyzer must produce no TRULIC6xxx suggestions on it. This is
        // the regression guard against the analyzer misfiring on real code.
        var offenders = new List<string>();

        foreach (var dir in CorpusDirs)
        {
            if (!Directory.Exists(dir))
                continue;

            foreach (var file in Directory.GetFiles(dir, "*.trulic", SearchOption.AllDirectories))
            {
                var (module, parseDiagnostics) = TrulicParser.TryParse(File.ReadAllText(file));
                if (module is null || parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                    continue;

                offenders.AddRange(IfRejectPreconditionAnalyzer.Analyze(module)
                    .Where(d => d.Code.StartsWith("TRULIC6", System.StringComparison.Ordinal))
                    .Select(d => $"{Path.GetFileName(file)}:{d.Location.Line} {d.Code}"));
            }
        }

        Assert.Empty(offenders);
    }

    private const string GuardedModule = """
        module E2E.Guards

        error MoneyError {
          CurrencyMismatch(Expected: String, Actual: String)
        }

        shape MoneyValue {
          Amount: Rational
          Currency: String

          example TenUsd {
            Amount: 10.00
            Currency: "USD"
          }

          example FiveEur {
            Amount: 5.00
            Currency: "EUR"
          }
        }

        pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
          rejects MoneyError
          verify "Same currency adds" {
            (a: MoneyValue.TenUsd, b: MoneyValue.TenUsd) is { Amount: 20.00, Currency: "USD" }
          }
          verify "Different currency rejects" {
            (a: MoneyValue.TenUsd, b: MoneyValue.FiveEur) rejects MoneyError.CurrencyMismatch { Expected: "USD", Actual: "EUR" }
          }
        {
          if (a.Currency != b.Currency) {
            reject MoneyError.CurrencyMismatch { Expected: a.Currency, Actual: b.Currency };
          }
          return MoneyValue {
            Amount: a.Amount + b.Amount,
            Currency: a.Currency,
          };
        }
        """;

    [Fact]
    public void Rewrite_OnRealisticModule_RoundTripsCleanly()
    {
        var result = IfRejectRewriter.Rewrite(GuardedModule);

        Assert.Equal(1, result.Applied);
        Assert.Contains("check a.Currency == b.Currency rejects MoneyError.CurrencyMismatch { Expected: a.Currency, Actual: b.Currency }", result.Output);

        // The rewritten source parses and analyzes without errors and without
        // leaving any residual TRULIC6xxx suggestion.
        var (module, parseDiagnostics) = TrulicParser.TryParse(result.Output!);
        Assert.NotNull(module);
        Assert.DoesNotContain(parseDiagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var analysis = SemanticAnalyzer.Analyze(new[] { module! });
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Code.StartsWith("TRULIC6", System.StringComparison.Ordinal));

        // Idempotent: a second pass finds nothing left to rewrite.
        var second = IfRejectRewriter.Rewrite(result.Output!);
        Assert.Equal(0, second.Applied);
    }
}
