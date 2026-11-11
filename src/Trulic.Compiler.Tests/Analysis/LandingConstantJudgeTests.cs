using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The constant judge (#751) evaluates an alias's checks on a constant as the
/// host does, and says "no answer" for any form it does not read, so the
/// landing goes to the proof gate. <see cref="LandingSureFailureTests"/> holds
/// the build's sure failures; this class pins the judge's answer per form, and
/// the constant a quick fix writes for an alias
/// (<see cref="LandingConstantJudge.AcceptedConstant"/>).
/// </summary>
public class LandingConstantJudgeTests
{
    [Theory]
    [InlineData("0.0000000000000000000000000001 * 0.5", "0.00000000000000000000000000005")]
    [InlineData("79228162514264337593543950335.0 + 0.1", "79228162514264337593543950335.1")]
    [InlineData("0.1234567890123456789012345678901", "0.1234567890123456789012345678901")]
    public void FractionalConstants_RetainTheirExactArithmeticAndDigits(string expression, string expected)
    {
        Assert.Equal(Trulic.Runtime.Rational.ParseExact(expected), LandingConstantJudge.ConstantOf(Constant(expression), isDecimal: false));
        foreach (var accepted in new[] { true, false })
        {
            var alias = Alias("Rational", "value " + (accepted ? "== " : "!= ") + expected);
            Assert.Equal(accepted, LandingConstantJudge.Passes(Constant(expression), alias, isDecimal: false));
        }
    }

    private const string SureFailure = "TRULIC2173";

    private static TypeAliasDecl Alias(string baseType, string check)
    {
        var module = TrulicParser.Parse($$"""
            module Judge.Test

            type Subject: {{baseType}}
              check {{check}} rejects Bad("bad")
            """);
        return module.Declarations.OfType<TypeAliasDecl>().Single();
    }

    private static AstNode Constant(string text)
    {
        var module = TrulicParser.Parse($$"""
            module Judge.Constant

            pure C(): Integer
            {
              return {{text}};
            }
            """);
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        return function.Body!.TrailingExpr ?? ((ReturnStatement)function.Body.Statements.Single()).Value;
    }

    /// <summary>
    /// The first candidate each base gives that every check accepts: the base's
    /// zero, one and minus one, then each number a check names and its
    /// neighbours, then for a <c>String</c> each text a check names and a run
    /// of letters as long as each number a check names.
    /// </summary>
    [Theory]
    [InlineData("Integer", "value > 0", "1")]
    [InlineData("Integer", "value >= 10 && value <= 20", "10")]
    [InlineData("Integer", "value > 10", "11")]
    [InlineData("Integer", "value < -5", "-6")]
    [InlineData("Integer", "value >= 1_000", "1000")]
    [InlineData("Integer", "value != 0 && value != 1 && value != -1", "2")]
    [InlineData("Decimal", "value >= 0.5 && value <= 0.75", "0.5")]
    [InlineData("Decimal", "value > 2.0", "2.01")]
    [InlineData("Decimal", "value > 2", "2.01")]
    [InlineData("Decimal", "value < -1.5", "-1.51")]
    [InlineData("Boolean", "value", "true")]
    [InlineData("Boolean", "!value", "false")]
    [InlineData("Boolean", "value == true || value != true", "false")]
    [InlineData("String", "value.Length >= 3", "\"aaa\"")]
    [InlineData("String", "value.Length == 2 || value.Length == 5", "\"aa\"")]
    [InlineData("String", "value.startsWith(\"ab\")", "\"ab\"")]
    [InlineData("String", "value.endsWith(\"z\")", "\"z\"")]
    [InlineData("String", "value.contains(\"@\")", "\"@\"")]
    [InlineData("String", "value == \"draft\"", "\"draft\"")]
    // A text with an escape is not copied; the run of letters is.
    [InlineData("String", "value.startsWith(\"x\\ty\") || value.Length == 1", "\"a\"")]
    [InlineData("String", "value != \"\" && value.Length <= 3", "\"aaa\"")]
    public void AnAcceptedConstant_IsTheFirstCandidateEveryCheckAccepts(string baseType, string check, string expected)
    {
        Assert.Equal(expected, LandingConstantJudge.AcceptedConstant(Alias(baseType, check), baseType));
    }

    [Theory]
    // The judge does not read `/`: no candidate is known to pass.
    [InlineData("Integer", "value / 2 == 1")]
    [InlineData("Decimal", "value / 2.0 > 100.0")]
    // A length over 64 is no run the fix writes.
    [InlineData("String", "value.Length > 100")]
    // A member the judge does not read, with and without an argument.
    [InlineData("String", "value.toUpper() == \"A\"")]
    [InlineData("String", "value.indexOf(\"a\") == 0")]
    // A base with no candidates.
    [InlineData("Date", "value > value")]
    // A number too large for the host: no candidate comes from it.
    [InlineData("Integer", "value > 99999999999999999999")]
    [InlineData("Decimal", "value > 99999999999999999999999999999999.0")]
    // A length that is no whole number gives no run.
    [InlineData("String", "value.Length == 2.5")]
    public void NoAcceptedConstant_WhereTheJudgeFindsNone(string baseType, string check) =>
        Assert.Null(LandingConstantJudge.AcceptedConstant(Alias(baseType, check), baseType));

    /// <summary>
    /// The judge's three answers on one constant: it passes (true), it fails
    /// (false), or the judge does not read it (null). <c>Judges</c> is true for
    /// the first two, and so tells the gate it owes no proof.
    /// </summary>
    [Theory]
    [InlineData("Integer", "value >= 0", "5", true)]
    [InlineData("Integer", "value >= 0", "-5", false)]
    [InlineData("Integer", "value >= 0", "2 * -3", false)]
    [InlineData("Integer", "value >= 0", "1 - 5", false)]
    [InlineData("Integer", "value >= 0", "1 + 5", true)]
    [InlineData("Integer", "value >= 0 && value <= 10", "11", false)]
    [InlineData("Integer", "value < 0 || value > 10", "5", false)]
    [InlineData("Integer", "value < 0 || value > 10", "-1", true)]
    [InlineData("Integer", "!(value < 0)", "-1", false)]
    [InlineData("Integer", "(value > 0) == true", "1", true)]
    [InlineData("Integer", "(value > 0) != true", "1", false)]
    [InlineData("Integer", "value == 3", "3", true)]
    [InlineData("Integer", "value != 3", "3", false)]
    [InlineData("Integer", "value < 3", "3", false)]
    [InlineData("Integer", "value <= 3", "3", true)]
    [InlineData("Integer", "value > 3", "3", false)]
    [InlineData("Integer", "value < 1.5", "1", true)]
    [InlineData("Decimal", "value >= 0.0 && value <= 1.0", "0.5 + 0.75", false)]
    [InlineData("Decimal", "value >= 0.0 && value <= 1.0", "0.5 * 2", true)]
    [InlineData("Decimal", "value >= 0.0 && value <= 1.0", "0.5 - 1", false)]
    [InlineData("Decimal", "value >= 0.0", "-0.5", false)]
    [InlineData("Decimal", "value <= 1.0", "2", false)]
    [InlineData("Decimal", "value + 1 == 2.0", "1", true)]
    [InlineData("String", "value == \"x\"", "\"x\"", true)]
    [InlineData("String", "value.contains(\"@\")", "\"ab\"", false)]
    public void AConstantTheJudgeReads_PassesOrFails(string baseType, string check, string constant, bool passes)
    {
        var alias = Alias(baseType, check);
        var isDecimal = baseType == "Decimal";

        Assert.Equal(passes, LandingConstantJudge.Passes(Constant(constant), alias, isDecimal));
        Assert.True(LandingConstantJudge.Judges(Constant(constant), alias, isDecimal));
    }

    [Theory]
    // An overflow the host would throw on is no constant.
    [InlineData("Integer", "value >= 0", "9223372036854775807 + 1")]
    [InlineData("Integer", "value >= 0", "-(0 - 9223372036854775807 - 1)")]
    // A call over constants is the gate's.
    [InlineData("Integer", "value >= 0", "Minus(5)")]
    // A Boolean is no constant this judge lands.
    [InlineData("Boolean", "value", "true")]
    // A check the judge does not read leaves the landing to the gate.
    [InlineData("Integer", "value / 2 == 0", "4")]
    [InlineData("Integer", "!(value / 2 == 0)", "4")]
    [InlineData("Integer", "value / 2 == 0 && value > 0", "4")]
    [InlineData("Integer", "value / 2 == 0 || value > 0", "4")]
    [InlineData("String", "value.Length == 2", "\"a👍\"")]
    [InlineData("String", "value.toUpper() == \"A\"", "\"a\"")]
    [InlineData("String", "value.startsWith(value.toUpper())", "\"a\"")]
    [InlineData("String", "value == 1", "\"a\"")]
    [InlineData("String", "-value == 1", "\"a\"")]
    [InlineData("Integer", "value.contains(\"a\")", "1")]
    [InlineData("Integer", "(value > 0) < true", "1")]
    public void AConstantTheJudgeDoesNotRead_IsLeftToTheGate(string baseType, string check, string constant)
    {
        var alias = Alias(baseType, check);
        var isDecimal = baseType == "Decimal";

        Assert.Null(LandingConstantJudge.Passes(Constant(constant), alias, isDecimal));
        Assert.False(LandingConstantJudge.Judges(Constant(constant), alias, isDecimal));
    }

    [Fact]
    public void ADeclaredRejection_IsSpelledByItsOwner()
    {
        // A check that names a declared error member is spelled `Owner.Member`
        // in the message and in the remedy, not under the alias's name.
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Judge.Owner

            error MoneyError {
              Negative
            }

            type Money: Decimal
              check value >= 0.0 rejects MoneyError.Negative

            pure Refund(): Decimal
              verify "rows" { () rejects MoneyError.Negative }
            {
              let m: Money = -2.50;
              return m.Value;
            }
            """)]).Diagnostics;

        var error = Assert.Single(diagnostics, d => d.Code == SureFailure);
        Assert.Equal(
            "-2.5 is not a valid Money: it fails `value >= 0.0` (MoneyError.Negative). "
            + "The value fails on every path, so a declared rejection does not make it valid.",
            error.Message);
        Assert.Equal(
            "write `reject MoneyError.Negative` where the code means to reject, or land a value the check accepts.",
            error.Help);
    }

    [Fact]
    public void AWholeConstantAtADecimalAlias_IsJudgedAsTheHostsDecimal()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Judge.Widen

            type Rate: Decimal
              check value <= 1.0 rejects OutOfRange("a rate is a share")

            pure Whole(): Decimal
              verify "rows" { () rejects Rate.OutOfRange }
            {
              let r: Rate = 2;
              return r.Value;
            }
            """)]).Diagnostics;

        var error = Assert.Single(diagnostics, d => d.Code == SureFailure);
        Assert.StartsWith("2 is not a valid Rate: it fails `value <= 1.0` (Rate.OutOfRange).", error.Message, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[1000]")]
    [InlineData("List.Repeat(1000, 2)")]
    public void AListElementTheComparisonConverts_IsNoLanding(string list)
    {
        // As for `Some(1000)` (LandingSureFailureTests): the element takes the
        // other operand's type, and the conversion is not judged again here.
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Judge.Lists

            type Small: Integer
              check value <= 10 rejects TooBig("small")

            pure Same(n: List<Small>): Boolean
              verify "rows" { ([]) == false }
            {
              return n == {{list}};
            }
            """)]).Diagnostics;

        Assert.DoesNotContain(diagnostics, d => d.Code == SureFailure);
    }

    [Fact]
    public void AConstantInALambda_IsJudged()
    {
        // A lambda's body runs on every element: a constant that fails there
        // fails on every run.
        IReadOnlyList<Diagnostic> diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Judge.Lambda

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Wires(xs: List<Integer>): List<WireId>
              verify "rows" { ([]) == [] }
            {
              return xs.map(x => WireId(-3));
            }
            """)]).Diagnostics;

        Assert.StartsWith("-3 is not a valid WireId", Assert.Single(diagnostics, d => d.Code == SureFailure).Message,
            System.StringComparison.Ordinal);
    }
}
