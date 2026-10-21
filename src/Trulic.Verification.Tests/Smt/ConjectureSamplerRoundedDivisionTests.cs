using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>Concrete execution coverage for decorated division in conjectures.</summary>
public class ConjectureSamplerRoundedDivisionTests
{
    private static ConjectureSampler.Result Sample(
        string source,
        bool requireClean = true,
        int caseCount = 2)
    {
        var module = TrulicParser.Parse(source);
        if (requireClean)
        {
            var analysis = SemanticAnalyzer.Analyze([module]);
            Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        }

        var function = module.Declarations.OfType<FunctionDecl>()
            .Single(f => f.ConjectureBlocks.Count > 0);
        return ConjectureSampler.Sample(
            function.ConjectureBlocks[0], function, module, seed: 0xC0FFEE, caseCount);
    }

    public static TheoryData<string, string> RoundingModes() => new()
    {
        { "HalfUp", "2.01" },
        { "HalfEven", "2.00" },
        { "HalfDown", "2.00" },
        { "Truncate", "2.00" },
        { "Floor", "2.00" },
        { "Ceiling", "2.01" },
        { "Away", "2.01" },
    };

    public static TheoryData<string, string> IncrementRoundingModes() => new()
    {
        { "HalfUp", "2.05" },
        { "HalfEven", "2.00" },
        { "HalfDown", "2.00" },
        { "Truncate", "2.00" },
        { "Floor", "2.00" },
        { "Ceiling", "2.05" },
        { "Away", "2.05" },
    };

    [Theory]
    [MemberData(nameof(RoundingModes))]
    public void ToPlaces_EvaluatesEveryRoundingMode(string mode, string expected)
    {
        var result = Sample($$"""
            module Test.RoundedDivision
            pure Rounded(flag: Boolean): Decimal
              verify "known result" { (true) == {{expected}} }
              conjecture "mode" forall (flag) { (flag) == {{expected}} }
            { return 2.005 rounded {{mode}} to 2; }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, result.Outcome);
        Assert.Equal(2, result.CasesRun);
    }

    [Theory]
    [InlineData(0, "3.0")]
    [InlineData(1, "2.6")]
    [InlineData(2, "2.56")]
    [InlineData(28, "2.555")]
    public void ToPlaces_UsesTheRequestedScale(int places, string expected)
    {
        var result = Sample($$"""
            module Test.RoundedDivisionScale
            pure Rounded(flag: Boolean): Decimal
              verify "known result" { (true) == {{expected}} }
              conjecture "scale" forall (flag) { (flag) == {{expected}} }
            { return 2.555 rounded HalfEven to {{places}}; }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, result.Outcome);
        Assert.Equal(2, result.CasesRun);
    }

    [Theory]
    [MemberData(nameof(IncrementRoundingModes))]
    public void ByIncrement_EvaluatesEveryRoundingMode(string mode, string expected)
    {
        var result = Sample($$"""
            module Test.RoundedDivisionIncrement
            pure Rounded(flag: Boolean): Decimal
              verify "known result" { (true) == {{expected}} }
              conjecture "mode" forall (flag) { (flag) == {{expected}} }
            { return 2.025 rounded {{mode}} by 0.05; }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, result.Outcome);
        Assert.Equal(2, result.CasesRun);
    }

    [Fact]
    public void AFalseRoundedClaim_ReportsACounterexample()
    {
        var result = Sample("""
            module Test.RoundedDivisionCounterexample
            pure Rounded(flag: Boolean): Decimal
              verify "known result" { (true) == 2.01 }
              conjecture "wrong result" forall (flag) { (flag) == 2.00 }
            { return 2.005 rounded HalfUp to 2; }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
        Assert.Contains("counter-example", result.Detail, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AZeroDivisor_IsADivisionByZeroDefect()
    {
        var result = Sample("""
            module Test.RoundedDivisionZero
            pure Rounded(a: Decimal, b: Decimal): Decimal
              verify "known result" { (1.0, 1.0) == 1.0 }
              conjecture "defined" forall (a, b) { (a, b) >= 0.0 }
            { return a / b rounded HalfEven to 2; }
            """, requireClean: false, caseCount: 50);

        Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
        Assert.Contains("division by zero", result.Detail, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AnOverflowingQuotient_IsAnArithmeticDefect()
    {
        var result = Sample("""
            module Test.RoundedDivisionOverflow
            pure Rounded(a: Decimal): Decimal
              verify "known result" { (0.0) == 0.0 }
              conjecture "bounded" forall (a) where a >= 1.0 { (a) >= 0.0 }
            { return a / 0.0000000000000000000000000001 rounded HalfEven to 2; }
            """, requireClean: false, caseCount: 50);

        Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
        Assert.Contains("arithmetic overflow", result.Detail, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AnOverflowingIncrementRound_IsAnArithmeticDefect()
    {
        var result = Sample("""
            module Test.RoundedDivisionIncrementOverflow
            pure Rounded(a: Decimal): Decimal
              verify "known result" { (0.0) == 0.0 }
              conjecture "bounded" forall (a) where a >= 0.0 { (a) >= 0.0 }
            { return a rounded Away by 2.0; }
            """, caseCount: 50);

        Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
        Assert.Contains("arithmetic overflow", result.Detail, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AnOutOfRangeWholeNumberResult_IsAnArithmeticDefect()
    {
        var result = Sample("""
            module Test.RoundedDivisionIntegerOverflow
            pure Rounded(a: Decimal): Integer
              verify "known result" { (0.0) == 0 }
              conjecture "bounded" forall (a) where a >= 0.0 { (a) >= 0 }
            { return a rounded Floor to 0; }
            """, caseCount: 50);

        Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
        Assert.Contains("arithmetic overflow", result.Detail, System.StringComparison.Ordinal);
        Assert.Contains("Int64 range", result.Detail, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AnOutOfRangeInt32RoundedResult_IsAnArithmeticDefect()
    {
        var result = Sample("""
            module Test.RoundedDivisionInt32Result
            error RangeError { Outside }
            type AboveInt32: Decimal
              check value >= 2147483648.0 && value <= 2147483648.0 rejects RangeError.Outside
            pure Rounded(a: Decimal): Int32
              verify "known result" { (0.0) == 0 }
              conjecture "bounded" forall (a: AboveInt32) { (a) >= 0 }
            { return a rounded Floor to 0; }
            """, caseCount: 50);

        Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
        Assert.Contains("arithmetic overflow", result.Detail, System.StringComparison.Ordinal);
        Assert.Contains("Int32 range", result.Detail, System.StringComparison.Ordinal);
    }

    [Fact]
    public void NestedInt32ArithmeticInRoundedDivision_UsesItsOperandWidth()
    {
        var result = Sample("""
            module Test.RoundedDivisionInt32Operand
            pure Rounded(n: Int32): Int32
              verify "known result" { (1) == 1 }
              conjecture "non-negative" forall (n) where n >= 0 { (n) >= 0 }
            { return (n + 1) / 2 rounded Floor to 0; }
            """, caseCount: 50);

        Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
        Assert.Contains("arithmetic overflow", result.Detail, System.StringComparison.Ordinal);
        Assert.Contains("Int32 range", result.Detail, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AnAnnotatedInt32Local_SetsTheRoundedResultWidth()
    {
        var result = Sample("""
            module Test.RoundedDivisionInt32Local
            error RangeError { Outside }
            type AboveInt32: Decimal
              check value >= 2147483648.0 && value <= 2147483648.0 rejects RangeError.Outside
            pure Rounded(a: Decimal): Integer
              verify "known result" { (0.0) == 0 }
              conjecture "bounded" forall (a: AboveInt32) { (a) >= 0 }
            {
              let whole: Int32 = a rounded Floor to 0;
              return whole;
            }
            """, caseCount: 50);

        Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
        Assert.Contains("arithmetic overflow", result.Detail, System.StringComparison.Ordinal);
        Assert.Contains("Int32 range", result.Detail, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AWholeGridOverAWholeNumber_EvaluatesToAWholeNumber()
    {
        var result = Sample("""
            module Test.RoundedWholeGrid
            pure Banded(flag: Boolean): Integer
              verify "known result" { (true) == 120 }
              conjecture "nearest ten" forall (flag) { (flag) == 120 }
            { return 123 rounded HalfUp by 10; }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, result.Outcome);
        Assert.Equal(2, result.CasesRun);
    }

    /// <summary>
    /// A whole grid over an <c>Int32</c> is an <c>Int32</c> result (#749), so a
    /// value the grid rounds past the width is the overflow the emitted cast
    /// throws on.
    /// </summary>
    [Fact]
    public void AWholeGridPastTheInt32Range_IsAnArithmeticDefect()
    {
        var result = Sample("""
            module Test.RoundedWholeGridOverflow
            pure Banded(n: Int32): Int32
              verify "known result" { (123) == 120 }
              conjecture "non-negative" forall (n) where n >= 2147483640 { (n) >= 0 }
            { return n rounded HalfUp by 10; }
            """, caseCount: 50);

        Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
        Assert.Contains("arithmetic overflow", result.Detail, System.StringComparison.Ordinal);
        Assert.Contains("Int32 range", result.Detail, System.StringComparison.Ordinal);
    }

    [Fact]
    public void TheIssueReproducer_IsSampled()
    {
        var result = Sample("""
            module S.C
            error MathError { DivideByZero }
            pure F(a: Decimal, b: Decimal): Decimal
              rejects MathError
              check b != 0.0 rejects MathError.DivideByZero
              verify "v" { (10.0, 4.0) == 2.5 }
              verify "zero" { (10.0, 0.0) rejects MathError.DivideByZero }
              conjecture "non-negative" forall (a,b) where a >= 0.0 && b >= 1.0 {
                (a,b) >= 0.0
              }
            { return a / b rounded HalfEven to 2; }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, result.Outcome);
        Assert.Equal(1, result.CasesRun);
    }
}
