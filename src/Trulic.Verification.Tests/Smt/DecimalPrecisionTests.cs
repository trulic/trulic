using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A <c>Decimal</c> holds a 96-bit mantissa at a scale of at most 28 places,
/// so a value needs both few enough places and few enough digits: 28 places
/// and 30 significant digits is not one. The host rounds a sum, a difference
/// or a product whose exact value it cannot hold, and the solver states the
/// exact real, so a claim over such a result is refused unless the solver
/// proves it exact, or proves it from how near the host keeps the rounded
/// value (#751, R2.11). The places alone were the bound before, and
/// <c>x + 0.0000000000000000000000000001 &gt; x</c> at <c>x = 10.0</c> was
/// proved although the host computes <c>false</c>.
/// </summary>
public class DecimalPrecisionTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        // A claim is only worth discharging over a program a build admits.
        // The fixture states the claim under test and no example row, so the
        // missing happy-path row (TRULIC3001) is the one error it may carry.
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
    // 10.0000000000000000000000000001 has 28 places and 30 digits: the host
    // rounds it to 10.0, so `> x` is false at run time.
    [InlineData("x + 0.0000000000000000000000000001", "where x == 10.0")]
    [InlineData("x - -0.0000000000000000000000000001", "where x == 10.0")]
    public void AResultPastTheMantissa_IsRefused(string sum, string where)
    {
        var r = Discharge(Growing(sum, where));
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.RefusedOperator, r.Reason);
        Assert.Contains("more digits than a Decimal holds", r.Detail, System.StringComparison.Ordinal);
    }

    [Theory]
    // An input with 28 places doubles past the mantissa, and the host rounds
    // it. It moves `2x` by at most `2x·10^-28` (HostRoundingBoundTests), so
    // the result stays above `x`, and the claim proves.
    [InlineData("x + x", "where x > 0.0 && x < 10.0")]
    // 9.9000000000000000000000000011 has 28 places, which the scale bound
    // admits, and 29 digits past the mantissa. The host rounds it by far less
    // than its distance from `x`.
    [InlineData("x * 1.1", "where x == 9.000000000000000000000000001")]
    public void AResultTheHostRoundsByLessThanTheMargin_Discharges(string sum, string where)
    {
        var r = Discharge(Growing(sum, where));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Theory]
    // The same sums where the host holds the result exactly.
    [InlineData("x + 0.5", "where x == 10.0")]
    [InlineData("x + 0.0000000000000000000000000001", "where x == 1.0")]
    [InlineData("x - -0.5", "where x == 10.0")]
    // A sum with zero is the operand, at any input.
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

pure Negate(a: Decimal): Decimal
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
        // An Integer has 19 whole digits and no places, so `n * 2.5` needs 21
        // digits at most, which every Decimal holds.
        var r = Discharge(@"
module T

pure Scale(n: Integer): Decimal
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
