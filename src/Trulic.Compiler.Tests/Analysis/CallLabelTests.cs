using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class CallLabelTests
{
    [Theory]
    [InlineData("Less(b: 2, 1)", "TRULIC2179@1")]
    [InlineData("Less(a: 2)", "TRULIC2180@)")]
    [InlineData("Less(1, b: 3, b: 4)", "TRULIC2181@b: 4")]
    [InlineData("Less(1, a: 2, b: 3)", "TRULIC2181@a: 2")]
    [InlineData("Less(a: 1, b: 2, c: 3)", "TRULIC2182@c: 3")]
    [InlineData("Less(b: true, a: 1)", "TRULIC2115@true")]
    [InlineData("Less(b: 2, a: 1)", "")]
    [InlineData("Less(1, b: 2)", "")]
    public void LabelsBindToDeclaredParameters(string call, string expected)
    {
        const string prefix = "  return ";
        var source = $$"""
            module Check.Call
            private pure Less(a: Integer, b: Integer): Integer { return a - b }
            private pure Net(): Integer {
              return {{call}}
            }
            """;
        var errors = Errors(source);
        if (expected.Length == 0) Assert.Empty(errors);
        else
        {
            var parts = expected.Split('@');
            var error = Assert.Single(errors);
            Assert.Equal((parts[0], 4, prefix.Length + call.IndexOf(parts[1], StringComparison.Ordinal) + 1),
                (error.Code, error.Location.Line, error.Location.Column));
        }
    }

    [Fact]
    public void QualifiedCallsKeepThePositionalPrefixAndWrittenLabels()
    {
        const string library = """
            module Rates
            pure Price(n: Integer, rush: Boolean, fee: Integer): Integer {
              return rush ? n + fee : n
              verify "rate" { (2, true, fee: 3) == 5 }
            }
            """;
        const string source = """
            module Shop

            import Rates as R { Price }

            private pure Net(): Integer {
                return R.Price(2, fee: 3, rush: true)
            }
            """;
        var formatted = Formatter.Format(source.Replace("fee: 3, rush: true", "fee:3,rush:true"));
        Assert.Equal(source + "\n", formatted.Output?.ReplaceLineEndings("\n"));
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(library), TrulicParser.Parse(source)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void SelfComparisonUsesParameterOrder()
    {
        var errors = Errors("""
            module Check.Call
            pure Less(a: Integer, b: Integer): Integer {
              return a - b
              verify "diff" {
                (a: 5, b: 2) == Less(b: 2, a: 5)
                (a: 5, b: 2) != Less(b: 5, a: 2)
              }
            }
            """);
        var error = Assert.Single(errors);
        Assert.Equal(("TRULIC2188", 5), (error.Code, error.Location.Line));
    }

    [Fact]
    public void OrdinaryCallsCannotOverrideCapabilities()
    {
        var errors = Errors("""
            module Check.Call
            contextual Due(flag: Boolean): Instant using [Moment] {
              return Moment
              verify "time" {
                (true, Moment: "2026-01-01T00:00:00Z") == Due(flag: false, Moment: "2026-02-01T00:00:00Z")
              }
            }
            """);
        Assert.Equal("TRULIC2182", Assert.Single(errors).Code);
    }

    [Fact]
    public void LabelsDoNotConstructVariantsOrNameIntrinsicArguments()
    {
        var errors = Errors("""
            module Check.Call
            union U { Plain, Item(N: Integer), Both(A: Integer, B: Integer) }
            private pure One(): U { return U.Item(N: 1) }
            private pure Two(): U { return U.Both(A: 1, B: 2) }
            private pure Three(): List<Integer> { return List.Repeat(value: 1, count: 2) }
            private pure Four(): U { return U.Both { A: 1, B: 2 } }
            """);
        Assert.Equal(["3:TRULIC2182", "4:TRULIC2067", "4:TRULIC2182", "5:TRULIC2182"],
            errors.Select(d => $"{d.Location.Line}:{d.Code}").Order());
    }

    private static Diagnostic[] Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)];
}
