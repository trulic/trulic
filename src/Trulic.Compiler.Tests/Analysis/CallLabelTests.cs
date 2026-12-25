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

    [Theory]
    [InlineData("it(b: 1, a: 9)", "TRULIC2182@b: 1", "TRULIC2182@a: 9")]
    [InlineData("it(9, b: 1)", "TRULIC2182@b: 1")]
    [InlineData("it(b: 1, 9)", "TRULIC2182@b: 1")]
    [InlineData("it(9)", "TRULIC2128@it(9)")]
    [InlineData("it(9, c: 1)", "TRULIC2128@it(9", "TRULIC2182@c: 1")]
    [InlineData("it(9, 1)")]
    public void ItRefusesAParameterLabelWithoutACountError(string call, params string[] expected)
    {
        const string prefix = "  verify \"diff\" { (1, 9) != ";
        var errors = Errors($$"""
            module Check.Call
            pure Less(a: Integer, b: Integer): Integer {
              return a - b
            {{prefix}}{{call}} }
              verify "same" { (3, 1) == 2 }
            }
            """);
        Assert.Equal(expected.Select(e => e.Split('@')).Select(e => (e[0], prefix.Length + call.IndexOf(e[1], StringComparison.Ordinal) + 1)),
            errors.OrderBy(e => e.Location.Column).Select(e => (e.Code, e.Location.Column)));
        var labels = errors.Where(e => e.Label == "parameter label").ToList();
        Assert.Equal(call.Contains("b: 1", StringComparison.Ordinal), labels.Count > 0);
        Assert.All(labels, error =>
        {
            Assert.EndsWith("is a parameter of 'Less', and `it(…)` takes parameters by position", error.Message, StringComparison.Ordinal);
            Assert.Contains("`it(a, b)`", error.Help, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ATransitionRowRefusesAParameterLabelWithoutACountError()
    {
        var errors = Errors("""
            module Check.Call
            union Status {
              Draft
              Sent

              transitions {
                Send(count: Integer, limit: Integer): Draft => Sent

                verify "send" {
                  Send(Draft, limit: 1, count: 3) == Sent
                  Send(Draft, 3) == Sent
                  Send(Draft, 3, 1) == Sent
                }
              }
            }
            """);
        Assert.Equal([("TRULIC2182", 10, 19), ("TRULIC2182", 10, 29), ("TRULIC2128", 11, 7)],
            errors.OrderBy(e => e.Location.Line).ThenBy(e => e.Location.Column).Select(e => (e.Code, e.Location.Line, e.Location.Column)));
        Assert.Contains("`Send(state, count, limit)`", errors.First(e => e.Code == "TRULIC2182").Help, StringComparison.Ordinal);
    }

    /// <summary>The labels select the overload that has them, and the help names the arguments that this row writes: a
    /// <c>then</c> row takes the state from the row before it.</summary>
    [Theory]
    [InlineData("Go(Off, y: 1, x: 2) == Dim", "Go(state, x, y)", "y: 1", "x: 2")]
    [InlineData("Go(Off, 1, y: 2) == Dim", "Go(state, x, y)", "y: 2")]
    [InlineData("Go(Off, x: 1) == On", "Go(state, x)", "x: 1")]
    [InlineData("Go(Off, 1) == On then Step(z: 1) == Dim", "Step(z)", "z: 1")]
    [InlineData("Set(Off, v: 1) == On", "Set(state, v)", "v: 1")]
    [InlineData("Set(Off, 1, v: 2) == On", "Set(state, v)", "v: 2")]
    [InlineData("Put(v: 1) == Off", "Put(v)", "v: 1")]
    [InlineData("Go(Off, 1, 2, x: 3) == Dim", "Go(state, x)", "x: 3")]
    [InlineData("Go(Off, 1, 2, 3) == Dim", null)]
    [InlineData("Go(Off, 1, 2) == Dim", null)]
    public void ALabelInATransitionRow_NamesTheOverloadThatHasIt(string row, string? form, params string[] labels)
    {
        var errors = Errors($$"""
            module Check.Call
            union Lamp {
              Off
              On
              Dim

              transitions {
                Go(x: Integer): Off => On
                Go(x: Integer, y: Integer): Off => Dim
                Step(z: Integer): On => Dim
                Set(v: Integer): Off => On
                Set(v: Boolean): Off => Dim
                Put(v: Integer): Off => On
                Put(v: Integer): init => Off

                verify "go" {
            {{row}}
                  Go(Off, 1) == On
                  Go(Off, 1, 2) == Dim
                  Step(On, 1) == Dim
                  Set(Off, 1) == On
                  Set(Off, true) == Dim
                  Put(Off, 1) == On
                  Put(1) == Off
                }
              }
            }
            """);
        if (form is null)
        {
            Assert.Equal(row.Contains('3') ? ["TRULIC2128"] : [], errors.Select(e => e.Code));
            return;
        }
        Assert.Equal(labels.Select(label => ("TRULIC2182", 17, row.IndexOf(label, StringComparison.Ordinal) + 1)), errors.OrderBy(e => e.Location.Column).Select(e => (e.Code, e.Location.Line, e.Location.Column)));
        Assert.All(errors, e => Assert.Contains($"the order `{form}`, without", e.Help, StringComparison.Ordinal));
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
