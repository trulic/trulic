using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>Decimal input products remain exact Rational values at every scale.</summary>
public class DecimalProductScaleTests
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
    public void AProductPastTheDecimalScale_RemainsExact()
    {
                    var r = Discharge(Scaling("x * 0.6666666666666666666666666667", "true"));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Theory]
    [InlineData("x * 0.5")]
    [InlineData("x * (1.0 - x)")]
    [InlineData("(x + 0.25) * 0.5")]
    public void AProductOfAnUnboundedScale_StatedAsTheHostComputesIt_Proves(string product)
    {
                        var r = Discharge(Scaling(product, product + " > 1.0", where: "where x > 0.0 && x < 2.0"));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Theory]
    [InlineData("x * 0.5")]
    [InlineData("x * (1.0 - x)")]
    [InlineData("(x + 0.25) * 0.5")]
    public void AProductTheSolverProvesExact_Discharges(string product)
    {
                var r = Discharge(Scaling(product, "false"));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void ExactProductInTheWhereClause_CanDisproveTheClaim()
    {
                var r = Discharge(Scaling("x * 2", "true", where: "where x * 0.5 > 0.0 && x < 1.0"));
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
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
