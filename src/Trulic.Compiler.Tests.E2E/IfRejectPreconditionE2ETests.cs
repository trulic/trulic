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
    public void CompileFixKeepsAnEagerEmission()
    {
        const string source = """
            module Test.Guard
            error E { Bad }
            union Ev { Done }
            pure Make(n: Integer): E
              verify "make" { (1) == E.Bad emits [Ev.Done] }
            { emit Ev.Done; return E.Bad; }
            pure F(n: Integer): Integer rejects E
              verify "paths" {
                (1) == 1 emits [Ev.Done]
                (7) rejects E.Bad
              }
            {
              let err = Make(n);
              if (n == 7) { reject err; }
              return n;
            }
            """;

        var rewrite = IfRejectRewriter.Rewrite(source);
        Assert.Equal(0, rewrite.Applied);
        Assert.Equal(source, rewrite.Output);

        var directHead = source.Replace("let err = Make(n);", "", StringComparison.Ordinal)
            .Replace("reject err;", "reject Make(n);", StringComparison.Ordinal)
            .Replace("(1) == 1 emits [Ev.Done]", "(1) == 1", StringComparison.Ordinal);
        Assert.Equal(1, IfRejectRewriter.Rewrite(directHead).Applied);
    }

    [Theory]
    [InlineData("Holder { Value: n }.Value")]
    [InlineData("Copy(n)")]
    [InlineData("Build(n)")]
    public void CompileFixKeepsAnEagerCheckedConversion(string initialValue)
    {
        var source = $$"""
            module Test.Guard
            error E { Bad(N: Integer) }
            type Code: Integer
              check value != 0 rejects Blank
            shape Holder { Value: Code }
            private pure Copy(code: Code): Code { return code; }
            private pure Build(n: Integer): Code { return n; }
            pure F(n: Integer): Integer rejects E | Code.Blank
            {
              let code = {{initialValue}};
              if (n == 7) { reject E.Bad(code); }
              return n;
            }
            """;

        var rewrite = IfRejectRewriter.Rewrite(source);
        Assert.Equal(0, rewrite.Applied);
        Assert.Equal(source, rewrite.Output);
        var uncheckedSource = source.Replace("  check value != 0 rejects Blank", "", StringComparison.Ordinal)
            .Replace("E | Code.Blank", "E", StringComparison.Ordinal);
        Assert.Equal(1, IfRejectRewriter.Rewrite(uncheckedSource).Applied);
    }

    [Theory]
    [InlineData("Box { Values: codes }.Values.Length")]
    [InlineData("Count(codes)")]
    [InlineData("Build(codes).Length")]
    public void CompileFixKeepsEagerCheckedConversionsOfStoredElements(string initialValue)
    {
        var source = $$"""
            module Test.Guard
            error E { Bad(N: Integer) }
            type Code: Integer
              check value != 0 rejects Blank
            shape Box { Values: List<Code> }
            private pure Count(values: List<Code>): Integer { return values.Length; }
            private pure Build(values: List<Integer>): List<Code> { return values; }
            pure F(n: Integer, codes: List<Integer>): Integer rejects E
            {
              let count = {{initialValue}};
              if (n == 7) { reject E.Bad(count); }
              return n;
            }
            """;

        var rewrite = IfRejectRewriter.Rewrite(source);
        Assert.Equal(0, rewrite.Applied);
        Assert.Equal(source, rewrite.Output);
        var uncheckedSource = source.Replace("  check value != 0 rejects Blank", "", StringComparison.Ordinal);
        Assert.Equal(1, IfRejectRewriter.Rewrite(uncheckedSource).Applied);
    }

    [Theory]
    [InlineData("IsBad(n)", "")]
    [InlineData("n.IsBad()", "")]
    [InlineData("IsBad(n)", "rejects E")]
    [InlineData("n.IsBad()", "rejects E")]
    public void CompileFixKeepsAConditionThatEmitsOrRejects(string condition, string rejects)
    {
        var effect = rejects.Length == 0 ? "emit Ev.Done;" : "if (n == 8) { reject E.Invalid; }";
        var source = $$"""
            module Test.Guard
            error E { Bad, Invalid }
            union Ev { Done }
            private pure IsBad(n: Integer): Boolean {{rejects}}
            { {{effect}} return n == 7; }
            pure F(n: Integer): Integer rejects E
            {
              if ({{condition}}) { reject E.Bad; }
              return n;
            }
            """;

        var findings = IfRejectPreconditionAnalyzer.Collect(TrulicParser.Parse(source));
        Assert.DoesNotContain(findings, finding => finding.Rewrite?.Function.Name == "F");
    }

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
