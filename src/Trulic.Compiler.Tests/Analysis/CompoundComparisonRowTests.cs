using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class CompoundComparisonRowTests
{
    [Fact]
    public void RowOperatorLeavesTheFullDisjunctionInTheComparand()
    {
        var function = Function("""
            module Test.CompoundRow

            pure Whole(n: Integer): Integer
              proof "shape" forall (n) {
                (n) >= 0 || (n) <= 0
              }
            { return n; }
            """);
        var assertion = Assert.Single(Assert.Single(function.ProofBlocks).Assertions);

        Assert.Equal(">=", assertion.Expected.ComparisonOp);
        Assert.Equal("n", Assert.IsType<IdentifierExpr>(Assert.Single(assertion.Inputs)).Name);
        var disjunction = Assert.IsType<BinaryExpr>(assertion.Expected.EqualityValue);
        Assert.Equal("||", disjunction.Operator);
        Assert.Equal("0", Assert.IsType<LiteralExpr>(disjunction.Left).RawValue);
        var innerComparison = Assert.IsType<BinaryExpr>(disjunction.Right);
        Assert.Equal("<=", innerComparison.Operator);
        Assert.Equal("n", Assert.IsType<IdentifierExpr>(innerComparison.Left).Name);
        Assert.Equal("0", Assert.IsType<LiteralExpr>(innerComparison.Right).RawValue);
    }

    [Fact]
    public void CompoundNumericComparandsReportTheirCompleteTypeDiagnostics()
    {
        var diagnostics = Analyze("""
            module Test.CompoundDiagnostics

            pure Whole(n: Integer): Integer
              proof "ordering" forall (n) {
                (n) >= 0 || (n) <= 0
              }
            { return n; }

            pure Fraction(n: Decimal): Decimal
              proof "equality" forall (n) {
                (1.0) == 1.0 || (1.0) == 2.0
              }
            { return n; }
            """)
            .Where(d => d.Code is DiagnosticCodes.UndefinedScalarArithmetic
                or DiagnosticCodes.MismatchedScalarEquality)
            .ToArray();

        Assert.Collection(
            diagnostics,
            ordering => AssertDiagnostic(
                ordering,
                DiagnosticCodes.UndefinedScalarArithmetic,
                "`Integer >= Boolean` is not an operation this language defines. A `Boolean` is not a quantity, so it does not combine with an `Integer`. A `Boolean` compares with `==` and `!=` and nothing else.",
                5, 5),
            equality => AssertDiagnostic(
                equality,
                DiagnosticCodes.MismatchedScalarEquality,
                "`Decimal == Boolean` is not an equality this language defines. A `Decimal` is not a `Boolean`, and this language defines no conversion between them.",
                11, 5));
    }

    [Fact]
    public void BooleanComparandMayContainConjunctionAndDisjunction()
    {
        var diagnostics = Analyze("""
            module Test.BooleanComparand

            pure InRange(n: Integer): Boolean
              proof "Boolean comparand" forall (n) {
                (n) == (n >= 0 && n <= 10) || n == -1
              }
            { return n >= 0; }
            """);

        Assert.DoesNotContain(
            diagnostics,
            d => d.Code is DiagnosticCodes.UndefinedScalarArithmetic
                or DiagnosticCodes.MismatchedScalarEquality);
    }

    private static FunctionDecl Function(string source) =>
        TrulicParser.Parse(source).Declarations.OfType<FunctionDecl>().Single();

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
