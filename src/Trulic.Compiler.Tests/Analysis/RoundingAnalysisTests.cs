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
    [InlineData("n rounded Floor to 0", "n: Integer", "`rounded Floor to 0` over an `Integer` changes nothing: a whole number has no fraction to round")]
    [InlineData("n rounded HalfUp to 2", "n: Integer", "`rounded HalfUp to 2` over an `Integer` changes nothing: a whole number has no fraction to round")]
    [InlineData("n rounded HalfUp by 0.05", "n: Integer", "`rounded HalfUp by 0.05` over an `Integer` changes nothing: every whole number is already a multiple of 0.05")]
    [InlineData("n rounded HalfUp by 1", "n: Integer", "`rounded HalfUp by 1` over an `Integer` changes nothing: every whole number is already a multiple of 1")]
    [InlineData("n rounded Ceiling by 0.5", "n: Int32", "`rounded Ceiling by 0.5` over an `Int32` changes nothing: every whole number is already a multiple of 0.5")]
    [InlineData("q rounded Floor to 0", "q: Quantity", "`rounded Floor to 0` over an `Integer` changes nothing: a whole number has no fraction to round")]
    [InlineData("b rounded HalfUp to 2", "b: Byte", "`rounded HalfUp to 2` over a `Byte` changes nothing: a whole number has no fraction to round")]
    [InlineData("(a + b) rounded Floor to 0", "a: Integer, b: Integer", "`rounded Floor to 0` over an `Integer` changes nothing: a whole number has no fraction to round")]
    // A rounded whole number is an `Integer`, whatever its operand's type.
    [InlineData("(n rounded HalfUp by 10) rounded HalfUp to 2", "n: Integer", "`rounded HalfUp to 2` over an `Integer` changes nothing: a whole number has no fraction to round")]
    [InlineData("(d rounded Floor to 0) rounded HalfUp by 0.5", "d: Decimal", "`rounded HalfUp by 0.5` over an `Integer` changes nothing: every whole number is already a multiple of 0.5")]
    public void ARoundingThatChangesNothing_OverAWholeNumber_IsRefused(string body, string parameters, string message)
    {
        var error = Assert.Single(Errors(body, parameters, "Decimal"));
        Assert.Equal(DiagnosticCodes.RoundedWholeNumberNoOp, error.Code);
        Assert.Equal(message, error.Message);
        Assert.Equal("remove the rounding, or round to a whole grid such as `rounded HalfUp by 10`", error.Help);
        Assert.Equal(9, error.Location.Line);
        Assert.Equal(10, error.Location.Column);
    }

    [Theory]
    // A whole grid over a whole number stays whole, so it fills an Integer slot.
    [InlineData("n rounded HalfUp by 10", "n: Integer", "Integer")]
    [InlineData("n rounded HalfUp by 10", "n: Int32", "Int32")]
    [InlineData("q rounded Floor by 5", "q: Quantity", "Integer")]
    [InlineData("b rounded HalfUp by 10", "b: Byte", "Integer")]
    // A grid whose step does not divide 1 moves a whole number, to a Decimal.
    [InlineData("n rounded HalfUp by 0.3", "n: Integer", "Decimal")]
    // A rounded division is over the quotient, which is a Decimal.
    [InlineData("n / 3 rounded Floor to 0", "n: Integer", "Integer")]
    [InlineData("n / 3 rounded HalfUp to 2", "n: Integer", "Decimal")]
    [InlineData("n * 2 / 3 rounded HalfUp by 0.05", "n: Integer", "Decimal")]
    // A `/` anywhere in the chain makes a Decimal, though the binder types
    // no division: the name-keyed reading guessed `Integer` for these.
    [InlineData("done / 3 * 100 rounded HalfUp to 1", "done: Integer", "Decimal")]
    [InlineData("x / 2 * 1 rounded HalfUp to 2", "x: Decimal", "Decimal")]
    // A whole grid over a rounded whole number stays whole.
    [InlineData("(n rounded HalfUp by 10) rounded HalfUp by 100", "n: Integer", "Integer")]
    [InlineData("(d rounded HalfUp to 0) rounded HalfUp by 10", "d: Decimal", "Integer")]
    [InlineData("n * k rounded HalfUp by 10", "n: Integer, k: Int32", "Int32")]
    // A rounded operand of a sum is what the emitter writes: a Decimal, or a
    // whole number cast to the slot's width.
    [InlineData("n + (d rounded HalfUp to 2)", "n: Integer, d: Decimal", "Decimal")]
    [InlineData("n + (d rounded HalfUp to 0)", "n: Integer, d: Decimal", "Integer")]
    [InlineData("k + (d rounded HalfUp to 0)", "k: Int32, d: Decimal", "Int32")]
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

    private const string ToZero = "Round with `to 0` for a whole number";

    [Theory]
    [InlineData("d rounded HalfUp to 2", "d: Decimal", "Integer", "`rounded HalfUp to 2` gives a `Decimal`. " + ToZero)]
    [InlineData("a / 4 rounded HalfUp to 2", "a: Decimal", "Integer", "`rounded HalfUp to 2` gives a `Decimal`. " + ToZero)]
    [InlineData("n rounded HalfUp by 0.3", "n: Integer", "Int32", "`rounded HalfUp by 0.3` gives a `Decimal`. " + ToZero)]
    // A whole grid over a Decimal is a Decimal on that grid. `to 0` alone
    // would drop the grid the author asked for.
    [InlineData("d rounded HalfUp by 10", "d: Decimal", "Integer",
        "`rounded HalfUp by 10` over a `Decimal` gives a `Decimal`. Round to a whole number first: `(… rounded HalfUp to 0) rounded HalfUp by 10`")]
    [InlineData("x / 2 * 10 rounded HalfUp by 10", "x: Decimal", "Integer",
        "`rounded HalfUp by 10` over a `Decimal` gives a `Decimal`. Round to a whole number first: `(… rounded HalfUp to 0) rounded HalfUp by 10`")]
    [InlineData("n / 3 rounded Floor by 10", "n: Integer", "Integer",
        "`rounded Floor by 10` over a `Decimal` gives a `Decimal`. Round to a whole number first: `(… rounded Floor to 0) rounded Floor by 10`")]
    public void ARoundedDecimal_AtAnIntegerSlot_IsRefused(
        string body, string parameters, string returnType, string remedy)
    {
        var error = Assert.Single(Errors(body, parameters, returnType));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.Equal($"a `Decimal` cannot fill the `{returnType}` slot required here: {remedy}.", error.Message);
    }

    /// <summary>
    /// A rounded operand types the sum around it (#749). A Decimal term makes
    /// a Decimal sum, and a whole term beside an <c>Integer</c> makes an
    /// <c>Integer</c> sum, which an <c>Int32</c> does not hold.
    /// </summary>
    [Theory]
    [InlineData("n + (d rounded HalfUp to 2)", "Integer", "Decimal")]
    [InlineData("n * (d rounded HalfUp by 0.5)", "Integer", "Decimal")]
    [InlineData("n + (d rounded HalfUp to 0)", "Int32", "Integer")]
    public void ARoundedOperand_TypesTheSumAroundIt(string body, string returnType, string declared)
    {
        var error = Assert.Single(Errors(body, "n: Integer, d: Decimal", returnType));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.StartsWith($"{(declared == "Integer" ? "an" : "a")} `{declared}` cannot fill the `{returnType}` slot", error.Message);
    }

    /// <summary>
    /// An <c>if</c>, <c>match</c> or <c>table</c> is a whole number when
    /// every result is, whatever their widths: the host joins an
    /// <c>Int32</c> and an <c>Integer</c> result at a <c>long</c>. A name a
    /// <c>match</c> arm binds is read in that arm. So a whole grid over one
    /// fills an integer slot, and a rounding that changes nothing over one is
    /// refused.
    /// </summary>
    [Theory]
    [InlineData("if (n > 0) { n } else { k }")]
    [InlineData("match o { Some(j) => j, None => n }")]
    public void ABranchOfWholeNumbers_IsAWholeOperand(string branch)
    {
        const string parameters = "n: Integer, k: Int32, o: Option<Int32>";
        Assert.Empty(Errors($"({branch}) rounded HalfUp by 10", parameters, "Integer"));
        var error = Assert.Single(Errors($"({branch}) rounded HalfUp to 2", parameters, "Decimal"));
        Assert.Equal(DiagnosticCodes.RoundedWholeNumberNoOp, error.Code);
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

    /// <summary>
    /// An unannotated <c>let</c> over a rounded term or a <c>/</c> has the
    /// type the host gives its value (#749): a whole rounded result is an
    /// <c>Integer</c>, and another rounded result or a quotient is a
    /// <c>Decimal</c>. The rules that read a type read the <c>let</c>'s.
    /// </summary>
    [Theory]
    [InlineData("x rounded HalfUp to 0", "m rounded HalfUp by 10", "x: Decimal", "Integer")]
    [InlineData("n rounded HalfUp by 10", "m rounded HalfUp by 100", "n: Integer", "Integer")]
    [InlineData("x rounded HalfUp to 0", "m", "x: Decimal", "Integer")]
    [InlineData("x rounded HalfUp to 2", "m", "x: Decimal", "Decimal")]
    [InlineData("n / 2", "m", "n: Integer", "Decimal")]
    [InlineData("n / 2 rounded Floor to 0", "m", "n: Integer", "Integer")]
    [InlineData("n + (x rounded HalfUp to 0)", "m", "n: Integer, x: Decimal", "Integer")]
    [InlineData("n / 2", "m == x", "n: Integer, x: Decimal", "Boolean")]
    [InlineData("x rounded HalfUp to 0", "m == n", "n: Integer, x: Decimal", "Boolean")]
    [InlineData("b rounded HalfUp by 10", "m", "b: Byte", "Integer")]
    // The branches agree on an Integer.
    [InlineData("if (n > 0) { x rounded HalfUp to 0 } else { x rounded Floor to 0 }", "m", "n: Integer, x: Decimal", "Integer")]
    [InlineData("if (n > 0) { n } else { x rounded HalfUp to 0 }", "m rounded HalfUp by 10", "n: Integer, x: Decimal", "Integer")]
    // Results of other widths join as the host joins them: an Int32 beside an
    // Integer at an Integer, and beside a Decimal at a Decimal.
    [InlineData("if (n > 0) { k } else { x rounded HalfUp to 0 }", "m rounded HalfUp by 10", "n: Integer, k: Int32, x: Decimal", "Integer")]
    [InlineData("if (n > 0) { k } else { x rounded HalfUp to 2 }", "m", "n: Integer, k: Int32, x: Decimal", "Decimal")]
    // A name a match arm binds is read in that arm, as its payload's type.
    [InlineData("match o { Some(j) => j, None => x rounded HalfUp to 0 }", "m rounded HalfUp by 10", "o: Option<Int32>, x: Decimal", "Integer")]
    [InlineData("match o { Some(j) => j / 2, None => x }", "m", "o: Option<Int32>, x: Decimal", "Decimal")]
    public void ALetOverARoundedOrDividedValue_HasTheHostsType(
        string value, string result, string parameters, string returnType)
    {
        Assert.Empty(LetErrors(value, result, parameters, returnType));
    }

    /// <summary>
    /// The host refuses each of these narrowings, so the checker does too.
    /// Before #749 the binder gave these <c>let</c>s no type, and the C#
    /// compiler refused <c>let s = n / 2; return s;</c> at an
    /// <c>Integer</c> return.
    /// </summary>
    [Theory]
    [InlineData("x rounded HalfUp to 0", "x: Decimal", "Int32", "Integer")]
    [InlineData("n rounded HalfUp by 10", "n: Int32", "Int32", "Integer")]
    [InlineData("n / 2", "n: Integer", "Integer", "Decimal")]
    [InlineData("n + (x rounded HalfUp to 2)", "n: Integer, x: Decimal", "Integer", "Decimal")]
    [InlineData("k + (x rounded HalfUp to 0)", "k: Int32, x: Decimal", "Int32", "Integer")]
    [InlineData("if (k > 0) { x rounded HalfUp to 0 } else { x rounded Floor to 0 }", "k: Int32, x: Decimal", "Int32", "Integer")]
    // An Int32 beside a whole rounded result joins at an Integer.
    [InlineData("if (k > 0) { k } else { x rounded HalfUp to 0 }", "k: Int32, x: Decimal", "Int32", "Integer")]
    public void ALetOverARoundedOrDividedValue_AtANarrowerSlot_IsRefused(
        string value, string parameters, string returnType, string declared)
    {
        var error = Assert.Single(LetErrors(value, "m", parameters, returnType));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.StartsWith($"{(declared == "Integer" ? "an" : "a")} `{declared}` cannot fill the `{returnType}` slot", error.Message);
        Assert.Equal(6, error.Location.Line);
    }

    [Fact]
    public void ALetOverARoundedValue_TakesAnAnnotation()
    {
        Assert.Empty(ErrorsIn("""
            module Test.Rounding

            pure F(x: Decimal): Int32
            {
              let m: Int32 = x rounded HalfUp to 0;
              return m;
            }
            """));
    }

    [Fact]
    public void ARoundingThatChangesNothing_OverALetOfAWholeNumber_IsRefused()
    {
        var error = Assert.Single(LetErrors("n rounded HalfUp by 10", "m rounded HalfUp to 2", "n: Integer", "Decimal"));
        Assert.Equal(DiagnosticCodes.RoundedWholeNumberNoOp, error.Code);
        Assert.Equal(
            "`rounded HalfUp to 2` over an `Integer` changes nothing: a whole number has no fraction to round",
            error.Message);
    }

    /// <summary>A quotient <c>let</c> is a <c>Decimal</c>, so it compares
    /// with a <c>Decimal</c> and not with an <c>Integer</c>, as any
    /// <c>Decimal</c> <c>let</c> does.</summary>
    [Fact]
    public void AQuotientLet_ComparedWithAnInteger_IsRefused()
    {
        var error = Assert.Single(LetErrors("n / 2", "m == n", "n: Integer", "Boolean"));
        Assert.Equal(DiagnosticCodes.MismatchedScalarEquality, error.Code);
    }

    /// <summary>
    /// A number compared with a rounded value or a quotient is compared as a
    /// number, as it was before the binder typed both terms where they stand
    /// (#749). The host compares a <c>long</c> or a <c>decimal</c> with any
    /// number.
    /// </summary>
    [Theory]
    [InlineData("d == x rounded HalfUp to 0", "d: Decimal, x: Decimal")]
    [InlineData("k == n / 2 rounded Floor to 0", "k: Int32, n: Integer")]
    [InlineData("n == n / 2", "n: Integer")]
    [InlineData("d != n rounded HalfUp by 10", "d: Decimal, n: Integer")]
    [InlineData("n + (d rounded HalfUp to 2) == n", "n: Integer, d: Decimal")]
    public void ANumber_ComparedWithARoundedValueOrAQuotient_IsAccepted(string body, string parameters)
    {
        Assert.Empty(Errors(body, parameters, "Boolean"));
    }

    /// <summary>A value that is no number, and a list or an option built from
    /// a rounded value, compare by their types.</summary>
    [Theory]
    [InlineData("s == d rounded HalfUp to 0", "s: String, d: Decimal")]
    [InlineData("xs == [d rounded HalfUp to 0]", "xs: List<Decimal>, d: Decimal")]
    [InlineData("o == Some(n rounded HalfUp by 10)", "o: Option<Decimal>, n: Integer")]
    public void AComparisonThatIsNotOfTwoNumbers_ComparesTypes(string body, string parameters)
    {
        var error = Assert.Single(Errors(body, parameters, "Boolean"));
        Assert.Equal(DiagnosticCodes.MismatchedScalarEquality, error.Code);
    }

    /// <summary>
    /// A list, an option, a callback result and an accumulator built from a
    /// rounded value or a quotient take their type from it (#749).
    /// </summary>
    [Theory]
    [InlineData("[d rounded HalfUp to 0]", "List<Integer>")]
    [InlineData("Some(d rounded HalfUp to 2)", "Option<Decimal>")]
    [InlineData("[1].map(z => n / 4)", "List<Decimal>")]
    [InlineData("[d rounded HalfUp to 0].map(x => x rounded HalfUp by 10)", "List<Integer>")]
    [InlineData("[d rounded HalfUp to 0].head", "Option<Integer>")]
    public void AValueBuiltFromARoundedValueOrAQuotient_HasItsType(string body, string returnType)
    {
        Assert.Empty(Errors(body, "d: Decimal, n: Integer", returnType));
    }

    [Theory]
    [InlineData("[d rounded HalfUp to 0].sum(x => x)", "Int32", "Integer")]
    [InlineData("[1].fold(0, acc => z => acc + n / 4)", "Integer", "Decimal")]
    public void AValueBuiltFromARoundedValueOrAQuotient_AtANarrowerSlot_IsRefused(
        string body, string returnType, string declared)
    {
        var error = Assert.Single(Errors(body, "d: Decimal, n: Integer", returnType));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.Contains($"`{declared}` cannot fill the `{returnType}` slot", error.Message);
    }

    /// <summary>A quotient at an integer slot is a <c>Decimal</c> to the slot
    /// rule too; the division rule alone reports it, with its remedy.</summary>
    [Theory]
    [InlineData("n / 4")]
    [InlineData("n + d / 2")]
    public void AQuotient_AtAnIntegerSlot_IsRefusedOnce(string body)
    {
        var error = Assert.Single(Errors(body, "d: Decimal, n: Integer", "Integer"));
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, error.Code);
    }

    /// <summary>The emitter has no cast to a <c>Byte</c>, so a whole result
    /// at a <c>Byte</c> slot is refused before the host sees it.</summary>
    [Theory]
    [InlineData("n rounded HalfUp by 10", "n: Integer", "`rounded HalfUp by 10`")]
    [InlineData("d rounded HalfUp to 0", "d: Decimal", "`rounded HalfUp to 0`")]
    [InlineData("n / 3 rounded Floor to 0", "n: Integer", "`rounded Floor to 0`")]
    public void AWholeRoundedResult_AtAByteSlot_IsRefused(string body, string parameters, string suffix)
    {
        var error = Assert.Single(Errors(body, parameters, "Byte"));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.Equal(
            $"an `Integer` cannot fill the `Byte` slot required here: {suffix} gives an `Integer`, which a `Byte` does not hold.",
            error.Message);
    }

    [Theory]
    [InlineData("s rounded HalfUp to 2", "s: String",
        "`rounded HalfUp to 2` over a `String` is not an operation this language defines. A `String` is not a quantity, so it has no value to round.")]
    [InlineData("flag rounded Floor to 0", "flag: Boolean",
        "`rounded Floor to 0` over a `Boolean` is not an operation this language defines. A `Boolean` is not a quantity, so it has no value to round.")]
    // The host would round an enum's ordinal.
    [InlineData("c rounded HalfUp to 2", "c: Color",
        "`rounded HalfUp to 2` over a value of type `Color` is not an operation this language defines. A value of type `Color` is not a quantity, so it has no value to round.")]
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
