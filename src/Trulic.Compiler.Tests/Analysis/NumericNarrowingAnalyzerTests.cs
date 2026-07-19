using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="NumericNarrowingAnalyzer"/> (#531, TRULIC2076): a
/// <c>Decimal</c> division result reaching an integer-typed position — an
/// <c>Integer</c>/<c>Int64</c>/<c>Int32</c> return, an integer-annotated
/// <c>let</c>, or an integer-typed construction field — is refused. Trulic's
/// <c>/</c> never truncates, so the narrowing must be made explicit with
/// decorated division (<c>… rounded Floor to 0</c>). A non-zero literal divisor
/// keeps the divisor-guard analyzer (TRULIC2053) silent so each case isolates
/// the narrowing diagnostic.
/// </summary>
public class NumericNarrowingAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return NumericNarrowingAnalyzer.Analyze(module, symbols).ToList();
    }

    // --- Error path -----------------------------------------------------------

    [Fact]
    public void DivisionReturnedFromIntegerFunction_IsError_NamingRequiredType()
    {
        var diags = Analyze("""
            module Test.Narrow
            pure Div(a: Integer): Integer
            { return a / 2; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("'Integer'", d.Message);
        Assert.Contains("rounded Floor to 0", d.Help ?? "");
        Assert.True(d.Location.Line > 0 && d.Location.Column > 0, "location should be populated");
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("Int64")]
    [InlineData("Int32")]
    public void DivisionReturnedFromAnyIntegerWidth_IsError(string returnType)
    {
        var diags = Analyze($$"""
            module Test.Narrow
            pure Div(a: {{returnType}}): {{returnType}}
            { return a / 2; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains($"'{returnType}'", d.Message);
    }

    [Fact]
    public void DivisionInIntegerAnnotatedLet_IsError()
    {
        var diags = Analyze("""
            module Test.Narrow
            pure F(a: Integer): Decimal
            {
              let half: Integer = a / 2;
              return half + 1;
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Integer'", d.Message);
    }

    [Fact]
    public void DivisionInIntegerConstructionField_IsError()
    {
        var diags = Analyze("""
            module Test.Narrow
            shape Split { Count: Integer, Rate: Decimal }
            pure Make(total: Integer): Split
            { return Split { Count: total / 2, Rate: 0.5 }; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Integer'", d.Message);
    }

    [Fact]
    public void DivisionThroughIntegerAlias_IsError()
    {
        // `type Count: Integer` is an integer-class alias; a division narrowed to
        // it is refused just as a bare Integer is.
        var diags = Analyze("""
            module Test.Narrow
            type Count: Integer
            pure Div(a: Count): Count
            { return a / 2; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Count'", d.Message);
    }

    [Fact]
    public void DivisionInsideArithmeticReachingInteger_IsError()
    {
        // The Decimal taint of `/` propagates through `+`, so `(a / 2) + 1` is
        // still a Decimal narrowed to Integer.
        var diags = Analyze("""
            module Test.Narrow
            pure Div(a: Integer): Integer
            { return (a / 2) + 1; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
    }

    [Fact]
    public void DivisionInIfExpressionBranch_ReturnedAsInteger_IsError()
    {
        var diags = Analyze("""
            module Test.Narrow
            pure Div(a: Integer, flag: Boolean): Integer
            { return if (flag) { a / 2 } else { a }; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
    }

    // --- Happy path -----------------------------------------------------------

    [Fact]
    public void DivisionReturnedAsDecimal_IsAccepted()
    {
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Div(a: Integer): Decimal
            { return a / 2; }
            """));
    }

    [Fact]
    public void DecoratedDivisionToZero_ReturnedAsInteger_IsAccepted()
    {
        // `rounded Floor to 0` is the explicit narrowing — a whole-number result
        // usable where an Integer is required.
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Div(a: Integer): Integer
            { return a / 2 rounded Floor to 0; }
            """));
    }

    [Fact]
    public void DivisionReturnedAsDecimalAlias_IsAccepted()
    {
        // `type Money: Decimal` is decimal-class; a division narrowed to it is
        // not a narrowing at all.
        Assert.Empty(Analyze("""
            module Test.Narrow
            type Money: Decimal
            pure Split(total: Money): Money
            { return total / 2; }
            """));
    }

    [Fact]
    public void IntegerAdditionReturnedAsInteger_IsAccepted()
    {
        // No division: `a + b` stays Integer, so no narrowing.
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Add(a: Integer, b: Integer): Integer
            { return a + b; }
            """));
    }

    [Fact]
    public void DecoratedDivisionToPlaces_ReturnedAsDecimal_IsAccepted()
    {
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Ratio(a: Integer): Decimal
            { return a / 2 rounded HalfUp to 2; }
            """));
    }
}
