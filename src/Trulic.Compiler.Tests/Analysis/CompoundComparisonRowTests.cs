using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class CompoundComparisonRowTests
{
    [Fact]
    public void CompoundNumericComparandsReportTheirCompleteTypeDiagnostics()
    {
        var diagnostics = Analyze("""
            module Test.CompoundDiagnostics

            pure Whole(n: Integer): Integer
              verify "zero" { (0) == 0 }
              verify "ordering" forall (n) {
                (n) >= 0 || (n) <= 0
              }
            { return n; }

            pure Fraction(n: Decimal): Decimal
              verify "one" { (1.0) == 1.0 }
              verify "equality" forall (n) {
                (1.0) == 1.0 || (1.0) == 2.0
              }
            { return n; }
            """)
            .OrderBy(d => d.Location.Line)
            .ThenBy(d => d.Location.Column)
            .ToArray();

        Assert.Collection(
            diagnostics,
            ordering => AssertDiagnostic(
                ordering,
                DiagnosticCodes.UndefinedScalarArithmetic,
                "`Integer >= Boolean` is not an operation this language defines. A `Boolean` is not a quantity, so it does not combine with an `Integer`. A `Boolean` compares with `==` and `!=` and nothing else.",
                6, 5),
            // The row reads `(n) >= (0 || (n) <= 0)`, so `0` is also an
            // operand of `||` that is no `Boolean` (#744).
            orderingOperand => AssertDiagnostic(
                orderingOperand,
                DiagnosticCodes.TypeMismatch,
                "An operand of `||` must be a `Boolean`, but `0` has the type `Integer`",
                6, 12),
            equality => AssertDiagnostic(
                equality,
                DiagnosticCodes.MismatchedScalarEquality,
                "`Decimal == Boolean` is not an equality this language defines. A `Decimal` is not a `Boolean`, and this language defines no conversion between them.",
                13, 5),
            equalityOperand => AssertDiagnostic(
                equalityOperand,
                DiagnosticCodes.TypeMismatch,
                "An operand of `||` must be a `Boolean`, but `1.0` has the type `Rational`",
                13, 14));
    }

    [Fact]
    public void BooleanComparandMayContainConjunctionAndDisjunction()
    {
        var diagnostics = Analyze("""
            module Test.BooleanComparand

            pure InRange(n: Integer): Boolean
              verify "zero" { (0) == true }
              verify "Boolean comparand" forall (n) {
                (n) == (n >= 0 && n <= 10) || n == -1
              }
            { return n >= 0; }
            """);

        Assert.Empty(diagnostics);
    }

    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        return SemanticAnalyzer.Analyze([module]).Diagnostics;
    }

    private static void AssertDiagnostic(
        Diagnostic diagnostic,
        string code,
        string message,
        int line,
        int column)
    {
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal((line, column), (diagnostic.Location.Line, diagnostic.Location.Column));
    }
}
