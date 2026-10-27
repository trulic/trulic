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
/// The solver states a <c>Decimal</c> as an exact real, and the host rounds a
/// product whose exact value needs more than 28 decimal places. A product whose
/// operands do not bound its places must be proved exact, and a claim over one
/// the solver cannot prove exact is refused rather than decided over a value
/// the host never computes. The same rule reaches a sum and a difference
/// that can need more digits than the 96-bit mantissa holds
/// (<c>DecimalPrecisionTests</c>).
/// </summary>
public class DecimalProductScaleTests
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

    private static string Scaling(string product, string claim, string where = "where x == 1.5") => $@"
module T

pure Scale(x: Decimal): Boolean
  verify ""scaled"" forall (x) {where} {{
    (x) == {claim}
  }}
{{
  return {product} > 1.0;
}}
";

    [Fact]
    public void AProductPastTheHostScale_IsRefused()
    {
        // 1.5 × 0.666…7 is 1.00000000000000000000000000005 exactly, which the
        // host rounds to 1.0, so `> 1.0` is false at run time. The exact real
        // is above 1.0, so the solver held the opposite claim.
        var r = Discharge(Scaling("x * 0.6666666666666666666666666667", "true"));
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.RefusedOperator, r.Reason);
        Assert.Contains("more digits than a Decimal holds", r.Detail);
    }

    [Theory]
    [InlineData("x * 0.5")]
    [InlineData("x * (1.0 - x)")]
    [InlineData("(x + 0.25) * 0.5")]
    public void AProductOfAnUnboundedScale_StatedAsTheHostComputesIt_Proves(string product)
    {
        // `x` may hold 28 places, so any factor with places of its own can
        // need more than the host holds. The claim states the same product,
        // and the solver reads both as the host's rounding of one exact value
        // (R2.11, #751), so they agree on every input.
        var r = Discharge(Scaling(product, product + " > 1.0", where: "where x > 0.0 && x < 2.0"));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Theory]
    [InlineData("x * 0.5")]
    [InlineData("x * (1.0 - x)")]
    [InlineData("(x + 0.25) * 0.5")]
    public void AProductTheSolverProvesExact_Discharges(string product)
    {
        // The same products over `x == 1.5` need three places at most, so the
        // host holds them exactly and the claim is decided over real values.
        var r = Discharge(Scaling(product, "false"));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void AnInexactProductInTheWhereClause_IsRefused()
    {
        // The claim's domain is read with the host's rounding, so the proof
        // cannot assume the product exact there.
        var r = Discharge(Scaling("x * 2", "true", where: "where x * 0.5 > 0.0 && x < 1.0"));
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Contains("more digits than a Decimal holds", r.Detail);
    }

    [Theory]
    [InlineData("x * 2", "true")]
    [InlineData("x * 2.00", "true")]
    [InlineData("x * 2.0 - x", "true")]
    [InlineData("0.25 * 0.5 + x", "true")]
    public void AProductTheHostHoldsExactly_StillDischarges(string product, string claim)
    {
        var r = Discharge(Scaling(product, claim));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }
}
