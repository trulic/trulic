using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A value that fails its alias's check on every path is an error, whether or
/// not the function declares the rejection (#751, R2.1): the author writes
/// <c>reject</c>. The build judges a numeric constant without Z3, each result
/// of an <c>if</c> or a <c>match</c> alone. An operand of an operator and a
/// verify row's expectation are no landings, because the host lands neither.
/// The two gate codes cannot be lowered by a project's config.
/// </summary>
public class LandingSureFailureTests
{
    // The code is spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string SureFailure = "TRULIC2173";

    private const string Header = """
        module Sure.Test

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        type Rate: Decimal
          check value >= 0.0 && value <= 1.0 rejects OutOfRange("a rate is a share")

        """;

    private static IReadOnlyList<Diagnostic> Analyze(string body) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(Header + body)]).Diagnostics;

    private static List<Diagnostic> Sure(IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics.Where(d => d.Code == SureFailure).ToList();

    [Fact]
    public void AConstantThatFailsItsCheck_IsAnError_EvenUnderAClauseThatCarriesIt()
    {
        var diagnostics = Analyze("""
            pure Make(): Integer
              rejects WireId.OutOfRange
              verify "rows" {
                () rejects WireId.OutOfRange
              }
            {
              let wire: WireId = -1;
              return wire.Value;
            }
            """);

        var error = Assert.Single(Sure(diagnostics));
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal((14, 22), (error.Location.Line, error.Location.Column));
        Assert.StartsWith("-1 is not a valid WireId: it fails `value >= 0`", error.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ADecimalConstant_IsJudgedWithTheHostsDecimal()
    {
        var diagnostics = Analyze("""
            pure Discount(): Decimal
              verify "rows" { () == 0.5 }
            {
              let half: Rate = 0.5;
              let over: Rate = 1.01;
              return half.Value;
            }
            """);

        var error = Assert.Single(Sure(diagnostics));
        Assert.StartsWith("1.01 is not a valid Rate", error.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void EachResultOfAConditional_IsJudgedAlone()
    {
        var diagnostics = Analyze("""
            pure Pick(flag: Boolean): Integer
              verify "rows" { (true) == 5 }
            {
              let wire: WireId = if (flag) { 5 } else { -2 };
              return wire.Value;
            }
            """);

        var error = Assert.Single(Sure(diagnostics));
        Assert.StartsWith("-2 is not a valid WireId", error.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AnOperandOfAComparison_IsNoLanding()
    {
        // `n > 1000` runs as `n.Value > 1000`: the constant never becomes a
        // WireId, so it fails nothing, though the typing pass checks it at
        // the other operand's type.
        var diagnostics = Analyze("""
            type Small: Integer
              check value <= 10 rejects TooBig("small")

            pure Big(n: Small): Boolean
              verify "rows" { (5) == false }
            {
              return n > 1000;
            }
            """);

        Assert.Empty(Sure(diagnostics));
    }

    [Fact]
    public void AnAliasCallInsideAnOperand_StillLands()
    {
        // `Small(1000)` builds a `Small` wherever it stands.
        var diagnostics = Analyze("""
            type Small: Integer
              check value <= 10 rejects TooBig("small")

            pure Same(n: Option<Small>): Boolean
              verify "rows" { (None) == false }
            {
              return n == Some(Small(1000));
            }
            """);

        var error = Assert.Single(Sure(diagnostics));
        Assert.StartsWith("1000 is not a valid Small", error.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AnElementTheComparisonConverts_IsLeftToItsOwnRefusal()
    {
        // `Some(1000)` beside an `Option<Small>` takes the other operand's
        // type, and TRULIC2094 refuses that conversion whatever the value:
        // one refusal, not two.
        var diagnostics = Analyze("""
            type Small: Integer
              check value <= 10 rejects TooBig("small")

            pure Same(n: Option<Small>): Boolean
              verify "rows" { (None) == false }
            {
              return n == Some(1000);
            }
            """);

        Assert.Empty(Sure(diagnostics));
        Assert.Contains(diagnostics, d => d.Code == "TRULIC2094");
    }

    [Fact]
    public void AnInputOfARejectsRow_IsNoLanding()
    {
        // The row states that the boundary refuses -1: that is its point.
        var diagnostics = Analyze("""
            type Small: WireId
              check value.Value <= 10 rejects TooBig("small")
              verify "the base refuses first" { (-1) rejects WireId.OutOfRange }
              verify "the alias refuses" { (11) rejects Small.TooBig }
              verify "a valid one" { (5) == 5 }
            """);

        Assert.Empty(Sure(diagnostics));
    }

    [Fact]
    public void ARowsExpectation_IsNoLanding()
    {
        // The emitted row guards each conversion in its expectation and
        // reports the row Failed where one refuses (probes 961, 989, 1092).
        var diagnostics = Analyze("""
            shape Ticket {
              Wire: WireId
            }

            pure Cheapest(): Ticket
              verify "a false claim, reported by the row" {
                () == Ticket { Wire: -1 }
              }
            {
              return Ticket { Wire: 1 };
            }
            """);

        Assert.Empty(Sure(diagnostics));
    }

    [Fact]
    public void AStringConstantThatFailsItsCheck_IsJudgedByTheBuild_OnAPathNoRowReaches()
    {
        // Only a `(false)` row runs, so no row reaches the landing; the build
        // evaluates `value.length() == 3` on the constant itself.
        var diagnostics = Analyze("""
            type Code: String
              check value.length() == 3 rejects BadCode("a code has three letters")

            pure G(b: Boolean): Integer
              verify "g" {
                (false) == 0
              }
            {
              if (b) {
                let c: Code = "toolong";
                return c.Value.length();
              }
              return 0;
            }
            """);

        var error = Assert.Single(Sure(diagnostics));
        Assert.Equal((17, 19), (error.Location.Line, error.Location.Column));
        Assert.Equal(
            "\"toolong\" is not a valid Code: it fails `value.length() == 3` (Code.BadCode). "
            + "The value fails on every path, so a declared rejection does not make it valid.",
            error.Message);
    }

    [Theory]
    [InlineData("value.length == 3", "\"abc\"")]
    [InlineData("value.contains(\"@\")", "\"a@b\"")]
    [InlineData("value.startsWith(\"x\") && value.endsWith(\"z\")", "\"xyz\"")]
    [InlineData("value != \"\"", "\"x\"")]
    public void AStringConstantThatPasses_IsNoError(string check, string constant)
    {
        var diagnostics = Analyze($$"""
            type Code: String
              check {{check}} rejects BadCode("a code")

            pure G(): Code
              verify "g" { () == {{constant}} }
            {
              return {{constant}};
            }
            """);

        Assert.Empty(Sure(diagnostics));
    }

    [Theory]
    [InlineData("value.contains(\"@\")", "\"ab\"")]
    [InlineData("value.startsWith(\"x\") && value.endsWith(\"z\")", "\"xya\"")]
    [InlineData("value != \"\"", "\"\"")]
    public void AStringConstantThatFails_IsAnError(string check, string constant)
    {
        var diagnostics = Analyze($$"""
            type Code: String
              check {{check}} rejects BadCode("a code")

            pure G(): Code
              verify "g" { () rejects Code.BadCode }
            {
              return {{constant}};
            }
            """);

        Assert.StartsWith($"{constant} is not a valid Code", Assert.Single(Sure(diagnostics)).Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AStringTheHostCountsDifferently_IsLeftToTheGate()
    {
        // A surrogate pair is one code point to `length` and two UTF-16 units
        // to the host string; the build does not guess, so the landing is the
        // proof gate's, not a sure failure here.
        var diagnostics = Analyze("""
            type Code: String
              check value.length() == 3 rejects BadCode("a code has three letters")

            pure G(): Code
              verify "g" { () rejects Code.BadCode }
            {
              return "a👍";
            }
            """);

        Assert.Empty(Sure(diagnostics));
    }

    [Theory]
    [InlineData("TRULIC3020")]
    [InlineData("TRULIC3021")]
    public void TheLandingGateCodes_CannotBeLowered(string code) =>
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(3, code));

    /// <summary>
    /// A pattern binds and builds no value, so a literal pattern over an
    /// alias subject is no landing, in a <c>match</c> arm or a <c>table</c>
    /// row (probe r3). The host compares the subject with the literal and
    /// builds no alias from it.
    /// </summary>
    [Theory]
    [InlineData("""
        return match w {
          -1 => 5
          _ => w.Value
        };
        """)]
    [InlineData("""
        return table (w) {
          (-1) => 5
          (_) => w.Value
        };
        """)]
    public void ALiteralPatternOverAnAliasSubject_IsNoLanding(string body)
    {
        var diagnostics = Analyze($$"""
            pure Pick(w: WireId): Integer
              verify "rows" {
                (1) == 1
                (0) == 0
              }
            {
              {{body}}
            }
            """);

        Assert.Empty(Sure(diagnostics));
    }

    /// <summary>
    /// Each result of a value lands on its own through the shared result-flow
    /// walk, an arm body included, which the tree stores as a statement
    /// (probe r1). A constant result is judged; one that fails is the error,
    /// at the constant.
    /// </summary>
    [Theory]
    [InlineData("WireId(match i { _ => -1 })", 13, 33)]
    [InlineData("WireId(match i { 1 => 1, _ => -1 })", 13, 41)]
    [InlineData("WireId(if (i > 0) { 1 } else { -1 })", 13, 42)]
    public void AConstantResultOfAWrappedBranch_IsJudged(string value, int line, int column)
    {
        var diagnostics = Analyze($$"""
            pure Make(i: Integer): Integer
              verify "rows" {
                (1) == 1
              }
            {
              let w = {{value}};
              return w.Value;
            }
            """);

        var error = Assert.Single(Sure(diagnostics));
        Assert.Equal((line, column), (error.Location.Line, error.Location.Column));
        Assert.StartsWith("-1 is not a valid WireId", error.Message, System.StringComparison.Ordinal);
    }
}
