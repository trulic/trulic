using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// #946 — a field projection of refined-alias type carries the alias chain's
/// inherited <c>check</c> clauses into a proof, as a <c>forall</c> binding of
/// that type does (#458). Without them the field ranged over the whole base
/// sort and Z3 returned a counter-example the type excludes.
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

type Capped: Money
  check value <= 1000.0 rejects InvalidMoney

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

    [Fact]
    public void Proof_AssumesAliasCheckOnFieldProjection_Verifies()
    {
        // `Money` excludes a negative total, so no `Order` falsifies the claim.
        // Before #946 the projection ranged over all of ℝ and the engine
        // reported Failed with `Field_Total = -1/2`.
        var r = Discharge(AmountDueOver("Money"));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Proof_AssumesInheritedAliasChecksOnFieldProjection_Verifies()
    {
        // `Capped` refines `Money`, so the projection carries both bounds.
        var r = Discharge(AmountDueOver("Capped"));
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

    /// <summary>
    /// A FIELD's alias <c>check</c> states the field's domain, the third
    /// position the antecedent rule reaches (language reference §6.9.3) — the
    /// other two being a <c>where</c> clause and a binding's own alias checks.
    /// Its own arithmetic is therefore assumed in range rather than proved: no
    /// <c>Box</c> a run can build holds a value the check cannot be evaluated
    /// on, so proving it refuses a claim over values that do not exist.
    ///
    /// <para>The claim here is a tautology, so only the check's arithmetic can
    /// produce a verdict. The CONTROL beside it is a body that names a product
    /// the check does not: that obligation stands, and the claim is refused.
    /// </para>
    ///
    /// <para>This position is PROOF-TIER ONLY, and the last assertion measures
    /// why rather than asserting it in prose: a conjecture cannot bind a shape
    /// — the sampler has no generator for one and declines the claim — so a
    /// sample never reaches a field projection and there is no twin to
    /// disagree with. That is the asymmetry language reference §6.9.3 states
    /// beside the rule.</para>
    /// </summary>
    [Fact]
    public void AFieldsAliasCheckArithmetic_IsAssumed_NotProved()
    {
        const string source = @"
module T

error BigError {
  OutOfRange
}

type Big: Decimal
  check value * value >= 0.0 rejects BigError.OutOfRange

entity Box {
  Id: Uuid
  Value: Big
}

pure Unwrap(box: Box): Decimal
  proof ""the value is the value"" forall (box) {
    (box) == box.Value
  }
{
  return box.Value;
}
";
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, Discharge(source).Outcome);

        const string control = @"
module T

error BigError {
  OutOfRange
}

type Big: Decimal
  check value * value >= 0.0 rejects BigError.OutOfRange

entity Box {
  Id: Uuid
  Value: Big
}

pure Fourth(box: Box): Decimal
  proof ""a fourth power is never negative"" forall (box) {
    (box) >= 0.0
  }
{
  return box.Value * box.Value * box.Value * box.Value;
}
";
        var declined = Discharge(control);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, declined.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, declined.Reason);

        // The sampler has no generator for a shape, so a conjecture over the
        // same binding is declined before a sample is drawn. Measured, because
        // "proof-tier only" is a claim about reachability rather than a
        // statement about this test.
        const string sampled = @"
module T

error BigError {
  OutOfRange
}

type Big: Decimal
  check value * value >= 0.0 rejects BigError.OutOfRange

entity Box {
  Id: Uuid
  Value: Big
}

pure Unwrap(box: Box): Decimal
  verify ""concrete"" { (Box { Id: ""00000000-0000-0000-0000-000000000000"", Value: 2.0 }) == 2.0 }
  conjecture ""the value is the value"" forall (box) {
    (box) == box.Value
  }
{
  return box.Value;
}
";
        var module = TrulicParser.Parse(sampled);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ConjectureBlocks.Count > 0);
        var run = ConjectureSampler.Sample(
            fn.ConjectureBlocks[0], fn, module, seed: 0xC0FFEE, caseCount: 20);
        Assert.Equal(ConjectureSampler.Outcome.Refused, run.Outcome);
        // `Refused` alone cannot say WHICH refusal: the sampler answers it for
        // a filter that rejected every drawn sample too, and that is a state in
        // which samples DO reach the projection. The claim here is that none
        // was drawn at all, so the observable is the case count and the reason.
        Assert.Equal(0, run.CasesRun);
        Assert.Contains("no generator exists", run.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// A stored field's alias invariant holds on EVERY path, not only the one
    /// that read the field first. The axiom is recorded once — the encoder
    /// dedupes per term — so a guard captured from the first read would leave
    /// the same product unproved in every other branch and refuse a claim over
    /// values no <c>Box</c> can hold.
    ///
    /// <para>Both branch orders are asserted, because the defect is
    /// order-dependent by construction: whichever branch the encoder walks
    /// first is the one whose guard would be captured.</para>
    /// </summary>
    [Theory]
    [InlineData("if (flag) { box.Value * box.Value } else { box.Value * box.Value }")]
    [InlineData("if (!flag) { box.Value * box.Value } else { box.Value * box.Value }")]
    public void AFieldsAliasInvariant_HoldsOnEveryPath(string body)
    {
        var source = $@"
module T

error BigError {{
  OutOfRange
}}

type Big: Decimal
  check value * value >= 0.0 rejects BigError.OutOfRange

entity Box {{
  Id: Uuid
  Value: Big
}}

pure Square(box: Box, flag: Boolean): Decimal
  proof ""a square is never negative"" forall (box, flag) {{
    (box, flag) >= 0.0
  }}
{{
  return {body};
}}
";
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, Discharge(source).Outcome);
    }
}
