using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Analysis of a standalone <c>rounded</c> term (#749): the whole-number
/// no-ops (TRULIC2155), a non-numeric operand (TRULIC2117, TRULIC2107), and a
/// rounded <c>Decimal</c> at an integer slot (TRULIC2115). Each case runs the
/// whole analyzer, so a silence case proves no rule fires; the fixture has no
/// <c>verify</c> rows, so the coverage rule (TRULIC3001) is set aside.
/// </summary>
public class RoundingAnalysisTests
{
    private static List<Diagnostic> Errors(string body, string parameters, string returnType) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.Rounding

            type Quantity: Integer

            pure F({{parameters}}): {{returnType}}
            {
              return {{body}};
            }
            """)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    [Theory]
    [InlineData("n rounded Floor to 0", "n: Integer", "`rounded Floor to 0` over an `Integer` changes nothing: a whole number has no fraction to round")]
    [InlineData("n rounded HalfUp to 2", "n: Integer", "`rounded HalfUp to 2` over an `Integer` changes nothing: a whole number has no fraction to round")]
    [InlineData("n rounded HalfUp by 0.05", "n: Integer", "`rounded HalfUp by 0.05` over an `Integer` changes nothing: every whole number is already a multiple of 0.05")]
    [InlineData("n rounded HalfUp by 1", "n: Integer", "`rounded HalfUp by 1` over an `Integer` changes nothing: every whole number is already a multiple of 1")]
    [InlineData("n rounded Ceiling by 0.5", "n: Int32", "`rounded Ceiling by 0.5` over an `Int32` changes nothing: every whole number is already a multiple of 0.5")]
    [InlineData("q rounded Floor to 0", "q: Quantity", "`rounded Floor to 0` over an `Integer` changes nothing: a whole number has no fraction to round")]
    [InlineData("(a + b) rounded Floor to 0", "a: Integer, b: Integer", "`rounded Floor to 0` over an `Integer` changes nothing: a whole number has no fraction to round")]
    public void ARoundingThatChangesNothing_OverAWholeNumber_IsRefused(string body, string parameters, string message)
    {
        var error = Assert.Single(Errors(body, parameters, "Decimal"));
        Assert.Equal(DiagnosticCodes.RoundedWholeNumberNoOp, error.Code);
        Assert.Equal(message, error.Message);
        Assert.Equal("remove the rounding, or round to a whole grid such as `rounded HalfUp by 10`", error.Help);
        Assert.Equal(7, error.Location.Line);
        Assert.Equal(10, error.Location.Column);
    }

    [Theory]
    // A whole grid over a whole number stays whole, so it fills an Integer slot.
    [InlineData("n rounded HalfUp by 10", "n: Integer", "Integer")]
    [InlineData("n rounded HalfUp by 10", "n: Int32", "Int32")]
    [InlineData("q rounded Floor by 5", "q: Quantity", "Integer")]
    // A grid whose step does not divide 1 moves a whole number, to a Decimal.
    [InlineData("n rounded HalfUp by 0.3", "n: Integer", "Decimal")]
    // A rounded division is over the quotient, which is a Decimal.
    [InlineData("n / 3 rounded Floor to 0", "n: Integer", "Integer")]
    [InlineData("n / 3 rounded HalfUp to 2", "n: Integer", "Decimal")]
    [InlineData("n * 2 / 3 rounded HalfUp by 0.05", "n: Integer", "Decimal")]
    // A Decimal value rounds to every target.
    [InlineData("d rounded HalfEven to 2", "d: Decimal", "Decimal")]
    [InlineData("d rounded Floor to 0", "d: Decimal", "Integer")]
    [InlineData("d rounded Floor to 0", "d: Decimal", "Int32")]
    [InlineData("d * 100.0 rounded HalfEven to 1", "d: Decimal", "Decimal")]
    [InlineData("(d + e) rounded HalfUp by 0.05", "d: Decimal, e: Decimal", "Decimal")]
    [InlineData("d + (e rounded HalfUp to 2)", "d: Decimal, e: Decimal", "Decimal")]
    [InlineData("-d rounded Truncate to 2", "d: Decimal", "Decimal")]
    public void ARoundingThatCanChangeTheValue_IsAccepted(string body, string parameters, string returnType)
    {
        Assert.Empty(Errors(body, parameters, returnType));
    }

    [Theory]
    [InlineData("d rounded HalfUp to 2", "d: Decimal", "Integer", "`rounded HalfUp to 2`")]
    [InlineData("a / 4 rounded HalfUp to 2", "a: Decimal", "Integer", "`rounded HalfUp to 2`")]
    [InlineData("d rounded HalfUp by 10", "d: Decimal", "Integer", "`rounded HalfUp by 10`")]
    [InlineData("n rounded HalfUp by 0.3", "n: Integer", "Int32", "`rounded HalfUp by 0.3`")]
    public void ARoundedDecimal_AtAnIntegerSlot_IsRefused(
        string body, string parameters, string returnType, string suffix)
    {
        var error = Assert.Single(Errors(body, parameters, returnType));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.Equal(
            $"a `Decimal` cannot fill the `{returnType}` slot required here: {suffix} gives a `Decimal`. "
            + "Round with `to 0` for a whole number.",
            error.Message);
    }

    [Theory]
    [InlineData("s rounded HalfUp to 2", "s: String",
        "`rounded HalfUp to 2` over a `String` is not an operation this language defines. A `String` is not a quantity, so it has no value to round.")]
    [InlineData("flag rounded Floor to 0", "flag: Boolean",
        "`rounded Floor to 0` over a `Boolean` is not an operation this language defines. A `Boolean` is not a quantity, so it has no value to round.")]
    public void ARoundingOverANonNumber_IsRefused(string body, string parameters, string message)
    {
        var error = Assert.Single(Errors(body, parameters, "Decimal"));
        Assert.Equal(DiagnosticCodes.UndefinedScalarArithmetic, error.Code);
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void ARoundingOverATemporalValue_IsRefused()
    {
        var error = Assert.Single(Errors("w rounded HalfUp to 2", "w: Duration", "Decimal"));
        Assert.Equal(DiagnosticCodes.UndefinedTemporalArithmetic, error.Code);
        Assert.Equal(
            "`rounded HalfUp to 2` over a `Duration` is not an operation this language defines. "
            + "A `Duration` is not a number, so it has no decimal places to round.",
            error.Message);
    }
}
