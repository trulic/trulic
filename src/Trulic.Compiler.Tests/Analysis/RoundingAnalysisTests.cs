using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Analysis of a standalone <c>rounded</c> term: Rational results, a
/// non-numeric operand (TRULIC2117, TRULIC2107), and a bounded slot (TRULIC2115). Each case runs the
/// whole analyzer, so a silence case proves no rule fires; the fixture has no
/// <c>verify</c> rows, so the coverage rule (TRULIC3001) is set aside.
/// </summary>
public class RoundingAnalysisTests
{
    private static List<Diagnostic> Errors(string body, string parameters, string returnType) =>
        ErrorsIn($$"""
            module Test.Rounding

            type Quantity: Integer

            enum Color { Red, Green }

            pure F({{parameters}}): {{returnType}}
            {
              return {{body}};
            }
            """);

    private static List<Diagnostic> ErrorsIn(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    [Theory]
    [InlineData("n rounded Floor to 0", "n: Integer")]
    [InlineData("n rounded HalfUp to 2", "n: Integer")]
    [InlineData("n rounded HalfUp by 0.05", "n: Integer")]
    [InlineData("n rounded HalfUp by 1", "n: Integer")]
    [InlineData("q rounded Floor to 0", "q: Quantity")]
    [InlineData("(a + b) rounded Floor to 0", "a: Integer, b: Integer")]
    [InlineData("(n rounded HalfUp by 10) rounded HalfUp to 2", "n: Integer")]
    [InlineData("(d rounded Floor to 0) rounded HalfUp by 0.5", "d: Decimal")]
    public void ARoundingAtAnExistingPoint_RetainsRational(string body, string parameters)
    {
        Assert.Empty(Errors(body, parameters, "Rational"));
    }

    [Theory]
    [InlineData("n rounded HalfUp by 10", "n: Integer", "Rational")]
    [InlineData("q rounded Floor by 5", "q: Quantity", "Rational")]
    [InlineData("n rounded HalfUp by 0.3", "n: Integer", "Rational")]
    [InlineData("n / 3 rounded Floor to 0", "n: Integer", "Rational")]
    [InlineData("n / 3 rounded HalfUp to 2", "n: Integer", "Rational")]
    [InlineData("n * 2 / 3 rounded HalfUp by 0.05", "n: Integer", "Rational")]
    [InlineData("done / 3 * 100 rounded HalfUp to 1", "done: Integer", "Rational")]
    [InlineData("x / 2 * 1 rounded HalfUp to 2", "x: Decimal", "Rational")]
    [InlineData("(n rounded HalfUp by 10) rounded HalfUp by 100", "n: Integer", "Rational")]
    [InlineData("(d rounded HalfUp to 0) rounded HalfUp by 10", "d: Decimal", "Rational")]
    [InlineData("n * k rounded HalfUp by 10", "n: Integer, k: Quantity", "Rational")]
    [InlineData("n + (d rounded HalfUp to 2)", "n: Integer, d: Decimal", "Rational")]
    [InlineData("n + (d rounded HalfUp to 0)", "n: Integer, d: Decimal", "Rational")]
    [InlineData("d rounded HalfEven to 2", "d: Decimal", "Rational")]
    [InlineData("d rounded Floor to 0", "d: Decimal", "Rational")]
    [InlineData("(d rounded Floor to 0).toIntegerExact()", "d: Decimal", "Quantity")]
    [InlineData("d * 100.0 rounded HalfEven to 1", "d: Decimal", "Rational")]
    [InlineData("(d + e) rounded HalfUp by 0.05", "d: Decimal, e: Decimal", "Rational")]
    [InlineData("d + (e rounded HalfUp to 2)", "d: Decimal, e: Decimal", "Rational")]
    [InlineData("-d rounded Truncate to 2", "d: Decimal", "Rational")]
    public void ARoundingThatCanChangeTheValue_IsAccepted(string body, string parameters, string returnType)
    {
        Assert.Empty(Errors(body, parameters, returnType));
    }

    public static IEnumerable<object[]> RoundedNarrowingCells =>
        from expression in new[]
        {
            ("d rounded HalfUp to 2", "d: Decimal"),
            ("a / 4 rounded HalfUp to 2", "a: Decimal"),
            ("n rounded HalfUp by 0.3", "n: Integer"),
            ("d rounded HalfUp by 10", "d: Decimal"),
            ("x / 2 * 10 rounded HalfUp by 10", "x: Decimal"),
            ("n / 3 rounded Floor by 10", "n: Integer"),
        }
        from destination in new[] { "Integer", "Decimal" }
        select new object[] { expression.Item1, expression.Item2, destination };

    [Theory]
    [MemberData(nameof(RoundedNarrowingCells))]
    public void ARoundedRational_AtABoundedSlot_RequiresExactConversion(string body, string parameters, string returnType)
    {
        var error = Assert.Single(Errors(body, parameters, returnType));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.Equal($"a `Rational` cannot fill the `{returnType}` slot required here: Use an explicit exact representation conversion after rounding.", error.Message);
    }

    [Theory]
    [InlineData("n + (d rounded HalfUp to 2)", "Integer", "Rational")]
    [InlineData("n * (d rounded HalfUp by 0.5)", "Integer", "Rational")]
    public void ARoundedOperand_TypesTheSumAroundIt(string body, string returnType, string declared)
    {
        var error = Assert.Single(Errors(body, "n: Integer, d: Decimal", returnType));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.StartsWith($"a `{declared}` cannot fill the `{returnType}` slot", error.Message);
    }

    [Theory]
    [InlineData("if (n > 0) { n } else { k }")]
    [InlineData("match o { Some(j) => j, None => n }")]
    public void ABranchOfWholeNumbers_IsAWholeOperand(string branch)
    {
        const string parameters = "n: Integer, k: Quantity, o: Option<Quantity>";
        Assert.Empty(Errors($"({branch}) rounded HalfUp by 10", parameters, "Rational"));
        Assert.Empty(Errors($"({branch}) rounded HalfUp to 2", parameters, "Rational"));
    }

    private static List<Diagnostic> LetErrors(string value, string result, string parameters, string returnType) =>
        ErrorsIn($$"""
            module Test.Rounding

            pure F({{parameters}}): {{returnType}}
            {
              let m = {{value}};
              return {{result}};
            }
            """);

    [Theory]
    [InlineData("x rounded HalfUp to 0", "m rounded HalfUp by 10", "x: Decimal", "Rational")]
    [InlineData("n rounded HalfUp by 10", "m rounded HalfUp by 100", "n: Integer", "Rational")]
    [InlineData("x rounded HalfUp to 0", "m", "x: Decimal", "Rational")]
    [InlineData("x rounded HalfUp to 2", "m", "x: Decimal", "Rational")]
    [InlineData("n / 2", "m", "n: Integer", "Rational")]
    [InlineData("n / 2 rounded Floor to 0", "m", "n: Integer", "Rational")]
    [InlineData("n + (x rounded HalfUp to 0)", "m", "n: Integer, x: Decimal", "Rational")]
    [InlineData("n / 2", "m == x", "n: Integer, x: Decimal", "Boolean")]
    [InlineData("x rounded HalfUp to 0", "m == n", "n: Integer, x: Decimal", "Boolean")]
    [InlineData("if (n > 0) { x rounded HalfUp to 0 } else { x rounded Floor to 0 }", "m", "n: Integer, x: Decimal", "Rational")]
    [InlineData("if (n > 0) { n } else { x rounded HalfUp to 0 }", "m rounded HalfUp by 10", "n: Integer, x: Decimal", "Rational")]
    [InlineData("if (n > 0) { n } else { x rounded HalfUp to 2 }", "m", "n: Integer, x: Decimal", "Rational")]
    [InlineData("match o { Some(j) => j, None => x rounded HalfUp to 0 }", "m rounded HalfUp by 10", "o: Option<Integer>, x: Decimal", "Rational")]
    [InlineData("match o { Some(j) => j / 2, None => x }", "m", "o: Option<Integer>, x: Decimal", "Rational")]
    public void ALetOverARoundedOrDividedValue_HasTheHostsType(
        string value, string result, string parameters, string returnType)
    {
        Assert.Empty(LetErrors(value, result, parameters, returnType));
    }

    [Theory]
    [InlineData("n / 2", "n: Integer", "Integer", "Rational")]
    [InlineData("n + (x rounded HalfUp to 2)", "n: Integer, x: Decimal", "Integer", "Rational")]
    [InlineData("if (n > 0) { x rounded HalfUp to 2 } else { x rounded Floor to 0 }", "n: Integer, x: Decimal", "Integer", "Rational")]
    public void ALetOverARoundedOrDividedValue_AtAnIntegerSlot_IsRefused(
        string value, string parameters, string returnType, string declared)
    {
        var error = Assert.Single(LetErrors(value, "m", parameters, returnType));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.StartsWith($"a `{declared}` cannot fill the `{returnType}` slot", error.Message);
        Assert.Equal(6, error.Location.Line);
    }

    [Fact]
    public void ALetOverARoundedValue_TakesAnAnnotation()
    {
        Assert.Empty(ErrorsIn("""
            module Test.Rounding

            pure F(x: Decimal): Integer
            {
              let m: Integer = (x rounded HalfUp to 0).toIntegerExact();
              return m;
            }
            """));
    }

    [Fact]
    public void ARoundingOverALet_RetainsRational()
    {
        Assert.Empty(LetErrors("n rounded HalfUp by 10", "m rounded HalfUp to 2", "n: Integer", "Rational"));
    }

    [Theory]
    [InlineData("d == x rounded HalfUp to 0", "d: Decimal, x: Decimal")]
    [InlineData("k == n / 2 rounded Floor to 0", "k: Integer, n: Integer")]
    [InlineData("n == n / 2", "n: Integer")]
    [InlineData("d != n rounded HalfUp by 10", "d: Decimal, n: Integer")]
    [InlineData("n + (d rounded HalfUp to 2) == n", "n: Integer, d: Decimal")]
    public void ANumber_ComparedWithARoundedValueOrAQuotient_IsAccepted(string body, string parameters)
    {
        Assert.Empty(Errors(body, parameters, "Boolean"));
    }

    [Theory]
    [InlineData("[d rounded HalfUp to 0]", "List<Rational>")]
    [InlineData("Some(d rounded HalfUp to 2)", "Option<Rational>")]
    [InlineData("[1].map(z => n / 4)", "List<Rational>")]
    [InlineData("[d rounded HalfUp to 0].map(x => x rounded HalfUp by 10)", "List<Rational>")]
    [InlineData("[d rounded HalfUp to 0].Head", "Option<Rational>")]
    public void AValueBuiltFromARoundedValueOrAQuotient_HasItsType(string body, string returnType)
    {
        Assert.Empty(Errors(body, "d: Decimal, n: Integer", returnType));
    }

    [Theory]
    [InlineData("[1].fold(0, acc => z => acc + n / 4)", "Integer", "Rational")]
    [InlineData("[d rounded HalfUp to 2].sum(x => x)", "Integer", "Rational")]
    public void AValueBuiltFromARoundedValueOrAQuotient_AtAnIntegerSlot_IsRefused(
        string body, string returnType, string declared)
    {
        var error = Assert.Single(Errors(body, "d: Decimal, n: Integer", returnType));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.Contains($"`{declared}` cannot fill the `{returnType}` slot", error.Message);
    }

    [Theory]
    [InlineData("n / 4")]
    [InlineData("n + d / 2")]
    public void AQuotient_AtAnIntegerSlot_IsRefusedOnce(string body)
    {
        var error = Assert.Single(Errors(body, "d: Decimal, n: Integer", "Integer"));
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExactConversion, error.Code);
    }

    [Theory]
    [InlineData("s rounded HalfUp to 2", "s: String",
        "`rounded HalfUp to 2` over a `String` is not an operation this language defines. A `String` is not a quantity, so it has no value to round.")]
    [InlineData("flag rounded Floor to 0", "flag: Boolean",
        "`rounded Floor to 0` over a `Boolean` is not an operation this language defines. A `Boolean` is not a quantity, so it has no value to round.")]
    [InlineData("c rounded HalfUp to 2", "c: Color",
        "`rounded HalfUp to 2` over a value of type `Color` is not an operation this language defines. A value of type `Color` is not a quantity, so it has no value to round.")]
    public void ARoundingOverANonNumber_IsRefused(string body, string parameters, string message)
    {
        var error = Assert.Single(Errors(body, parameters, "Rational"));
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
