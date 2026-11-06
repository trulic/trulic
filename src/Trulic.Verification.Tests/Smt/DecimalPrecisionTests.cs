using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>Supplied Decimal values participate in exact Rational arithmetic.</summary>
public class DecimalPrecisionTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
                    Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
    }

    private static string Growing(string sum, string where) => $@"
module T

pure Grows(x: Decimal): Boolean
  verify ""grows"" forall (x) {where} {{
    (x) == true
  }}
{{
  return {sum} > x;
}}
";

    [Theory]
    [InlineData("x + 0.0000000000000000000000000001", "where x == 10.0")]
    [InlineData("x - -0.0000000000000000000000000001", "where x == 10.0")]
    public void AResultPastTheDecimalMantissa_RemainsExact(string sum, string where)
    {
        var r = Discharge(Growing(sum, where));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Theory]
    [InlineData("x + x", "where x > 0.0 && x < 10.0")]
    [InlineData("x * 1.1", "where x == 9.000000000000000000000000001")]
    public void AResultTheHostRoundsByLessThanTheMargin_Discharges(string sum, string where)
    {
        var r = Discharge(Growing(sum, where));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Theory]
    [InlineData("x + 0.5", "where x == 10.0")]
    [InlineData("x + 0.0000000000000000000000000001", "where x == 1.0")]
    [InlineData("x - -0.5", "where x == 10.0")]
    [InlineData("x + 0.0 + 1.0", "where x == 2.5")]
    public void AResultTheHostHoldsExactly_Discharges(string sum, string where)
    {
        var r = Discharge(Growing(sum, where));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void ASumWithZero_AndADifferenceFromZero_NeedNoProof()
    {
        var r = Discharge(@"
module T

pure Negate(a: Decimal): Rational
  verify ""a negated non-positive is non-negative"" forall (a) where a <= 0.0 {
    (a) >= a + 0.0
  }
{
  return 0.0 - a;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void AnIntegerScaledByADecimal_NeedsNoProof()
    {
                var r = Discharge(@"
module T

pure Scale(n: Integer): Rational
  verify ""scaling a non-negative stays non-negative"" forall (n) where n >= 0 {
    (n) >= 0.0
  }
{
  return n * 2.5;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }
}
