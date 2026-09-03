using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// #946 — a field projection of refined-alias type must carry the alias's
/// inherited <c>check</c> clauses into a proof, as a <c>forall</c> binding of
/// that type does (#458). Without it the field ranges over the whole base
/// sort and Z3 returns a counter-example the type excludes.
/// </summary>
public class FieldAliasCheckAssumptionTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ProofBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ProofBlocks[0], fn, module);
    }

    private static string AmountDueOver(string totalType) => $@"
module T

type Money: Decimal
  check value >= 0.0 rejects InvalidMoney

error MoneyError {{
  InvalidMoney
}}

entity Order {{
  Id: Uuid
  Total: {totalType}
}}

pure AmountDue(order: Order, discount: Decimal): Decimal
  proof ""a discount never raises the amount due"" forall (order, discount) where discount >= 0.0 && discount <= 1.0 {{
    (order, discount) <= order.Total
  }}
{{
  return order.Total * (1.0 - discount);
}}
";

    [Fact(Skip = "Requires #946: a refined-alias field's check is not assumed by the proof tier")]
    public void Proof_AssumesAliasCheckOnFieldProjection_Verifies()
    {
        // `Money` excludes a negative total, so no `Order` falsifies the claim.
        // Today the projection ranges over all of ℝ and the engine reports
        // Failed with `Field_Total = -1/2`.
        var r = Discharge(AmountDueOver("Money"));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Proof_OverUnconstrainedDecimalField_StillFails()
    {
        // Control: with a plain `Decimal` field a negative total is a real
        // counter-example, so the fix must assume the alias check rather
        // than blanket-pass field projections.
        var r = Discharge(AmountDueOver("Decimal"));
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }
}
