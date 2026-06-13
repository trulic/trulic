using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="DivisionGuardAnalyzer"/> (#355, TRULIC2053): a divisor in
/// a function body must be provably non-zero — a non-zero literal, or guarded by
/// a check precondition, an enclosing <c>if</c>, or an early-return guard. The
/// author chooses the rejection error; the analyzer only proves non-zeroness.
/// </summary>
public class DivisionGuardAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source) =>
        DivisionGuardAnalyzer.Analyze(TrulicParser.Parse(source)).ToList();

    // --- Error path -----------------------------------------------------------

    [Fact]
    public void UnguardedDivisor_IsError_NamingTheDivisor()
    {
        var diags = Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Decimal
            { return a / b; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("`b`", d.Message);
        Assert.True(d.Location.Line > 0 && d.Location.Column > 0, "location should be populated");
    }

    [Fact]
    public void EveryUnguardedDivision_IsReported()
    {
        // Two separate divisions (the single-division rule, §4.8.1, forbids two
        // in one expression); both unguarded divisors must be flagged.
        var diags = Analyze("""
            module Test.Div
            pure Two(a: Integer, b: Integer, c: Integer): Decimal
            {
              let half = a / b;
              return half / c;
            }
            """);

        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code));
    }

    [Fact]
    public void RoundedDivision_Unguarded_IsError()
    {
        var diags = Analyze("""
            module Test.Div
            pure Pages(items: Integer, perPage: Integer): Integer
            { return items / perPage rounded Ceiling to 0; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code);
        Assert.Contains("`perPage`", d.Message);
    }

    [Fact]
    public void NonNegativeCheck_DoesNotGuard_BecauseZeroSatisfiesIt()
    {
        // `b >= 0` admits b == 0, so it is not a guard.
        var diags = Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Decimal
              check b >= 0 rejects DivisionError.DivideByZero
            { return a / b; }
            """);

        Assert.Single(diags);
    }

    // --- Happy path: literal --------------------------------------------------

    [Fact]
    public void NonZeroLiteralDivisor_NeedsNoGuard()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            pure Half(a: Integer): Decimal
            { return a / 2; }
            """));
    }

    // --- Happy path: check precondition --------------------------------------

    [Theory]
    [InlineData("b != 0")]
    [InlineData("b > 0")]
    [InlineData("b >= 1")]
    [InlineData("b < 0")]
    [InlineData("b <= -1")]
    [InlineData("0 != b")] // mirrored operand order
    public void CheckPrecondition_GuardsDivisor(string condition)
    {
        Assert.Empty(Analyze($$"""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Decimal
              rejects DivisionError
              check {{condition}} rejects DivisionError.DivideByZero
            { return a / b; }
            """));
    }

    // --- Happy path: early-return guard --------------------------------------

    [Fact]
    public void EarlyReturnGuard_EstablishesNonZero_ForLaterStatements()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Decimal
              rejects DivisionError
            {
              if (b == 0) { reject DivisionError.DivideByZero; }
              return a / b;
            }
            """));
    }

    // --- Happy path: enclosing if branch -------------------------------------

    [Fact]
    public void EnclosingIf_GuardsDivisorInThenBranch()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Decimal
              rejects DivisionError
            {
              if (b != 0) { return a / b; }
              reject DivisionError.DivideByZero;
            }
            """));
    }

    [Fact]
    public void EnclosingIf_DividingInWrongBranch_IsStillError()
    {
        // The division sits in the else-branch, where b == 0 holds.
        var diags = Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Decimal
              rejects DivisionError
            {
              if (b == 0) { return a / b; }
              return a;
            }
            """);

        Assert.Single(diags);
    }
}
