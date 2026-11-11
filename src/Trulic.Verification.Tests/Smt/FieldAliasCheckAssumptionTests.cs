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
/// <para>The fixtures read a <c>Decimal</c> field without arithmetic, and the
/// alias checks that do arithmetic are over <c>Integer</c>: a <c>Decimal</c>
/// sum or product can need more digits than the host holds, and that claim is
/// refused before any obligation here is stated (#751).</para>
/// </summary>
public class FieldAliasCheckAssumptionTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
    }

    private static string AmountDueOver(string totalType, string idType = "Integer") => $@"
module T

type Money: Decimal
  check value >= 0.0 rejects InvalidMoney

type Capped: Money
  check value <= 1000.0 rejects InvalidMoney

error MoneyError {{
  InvalidMoney
}}

entity Order {{
  Id: {idType}
  Total: {totalType}
}}

pure AmountDue(order: Order, waived: Boolean): Decimal
  verify ""a waiver never raises the amount due"" forall (order, waived) {{
    (order, waived) <= order.Total
  }}
{{
  if (waived) {{
    return 0.0;
  }}
  return order.Total;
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

    [Theory]
    [InlineData("Integer", ProofDischargeEngine.Outcome.Failed)]
    [InlineData("Uuid", ProofDischargeEngine.Outcome.Unverified)]
    public void Proof_OverUnconstrainedDecimalField_RequiresCompleteWitnessReplay(string idType, ProofDischargeEngine.Outcome expected)
    {
        // Control: with a plain `Decimal` field a negative total is a real
        // counter-example, so the fix must assume the alias check rather
        // than blanket-pass field projections.
        var r = Discharge(AmountDueOver("Decimal", idType));
        Assert.Equal(expected, r.Outcome);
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
    /// produce a verdict. The CONTROL beside it is a body that names a sum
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

type Big: Integer
  check value + value >= value rejects BigError.OutOfRange

entity Box {
  Id: Uuid
  Value: Big
}

pure Unwrap(box: Box): Integer
  verify ""the value is the value"" forall (box) {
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

type Big: Integer
  check value + value >= value rejects BigError.OutOfRange

entity Box {
  Id: Uuid
  Value: Big
}

pure Fourth(box: Box): Integer
  verify ""four of a value are never negative"" forall (box) {
    (box) >= 0
  }
{
  return box.Value + box.Value + box.Value + box.Value;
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

type Big: Integer
  check value + value >= value rejects BigError.OutOfRange

entity Box {
  Id: Uuid
  Value: Big
}

pure Unwrap(box: Box): Integer
  verify ""concrete"" { (Box { Id: ""00000000-0000-0000-0000-000000000000"", Value: 2 }) == 2 }
  verify ""the value is the value"" forall (box) {
    (box) == box.Value
  }
{
  return box.Value;
}
";
        var module = TrulicParser.Parse(sampled);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        var run = ConjectureSampler.Sample(
            fn.ForallBlocks[0], fn, module, seed: 0xC0FFEE, caseCount: 20);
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
    /// the same sum unproved in every other branch and refuse a claim over
    /// values no <c>Box</c> can hold.
    ///
    /// <para>Both branch orders are asserted, because the defect is
    /// order-dependent by construction: whichever branch the encoder walks
    /// first is the one whose guard would be captured.</para>
    ///
    /// <para>The check here guards NOTHING of its own, which is what makes the
    /// invariant hold on every path. A check that short-circuits past its own
    /// arithmetic is the opposite case, and it is asserted below: dropping the
    /// guard there would assume a fact the check does not establish.</para>
    /// </summary>
    [Theory]
    [InlineData("if (flag) { box.Value + box.Value } else { box.Value + box.Value }")]
    [InlineData("if (!flag) { box.Value + box.Value } else { box.Value + box.Value }")]
    public void AFieldsAliasInvariant_HoldsOnEveryPath(string body)
    {
        var source = $@"
module T

error BigError {{
  OutOfRange
}}

type Big: Integer
  check value + value >= value rejects BigError.OutOfRange

entity Box {{
  Id: Uuid
  Value: Big
}}

pure Square(box: Box, flag: Boolean): Integer
  verify ""a double is never negative"" forall (box, flag) {{
    (box, flag) >= 0
  }}
{{
  return {body};
}}
";
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, Discharge(source).Outcome);
    }

    /// <summary>
    /// A check that SHORT-CIRCUITS past its own arithmetic establishes that
    /// arithmetic only for the values it evaluates it on, and the assumption
    /// carries the guard that says which — exactly as a <c>where</c> clause's
    /// and a binding's do.
    ///
    /// <para>`check value &gt; 100 || value + value &gt;= 0` admits the
    /// maximum through its LEFT operand, so a `Box` holding it is
    /// constructible and the row that names it runs. Its double is not
    /// representable, so a body that doubles the field reaches a defect the
    /// run really has: the proof must refuse and the row must report the
    /// host's throw. Assuming `value + value` in range unconditionally would
    /// answer <c>Verified</c> over a value the alias admits — the wrong
    /// direction, over a program a user can write.</para>
    ///
    /// <para>The `&amp;&amp;` twin is the control. There the check evaluates
    /// the double for every value it admits, so the guarded assumption covers
    /// the whole domain and the same body is <c>Verified</c>. Without it this
    /// fixture would pass on a change that simply stopped assuming the
    /// invariant at all.</para>
    ///
    /// <para>The axis crossed here and by the theory above is the guard's
    /// SOURCE, not the branch order: a guard the BODY's branch pushed says
    /// nothing about which values the check evaluated its arithmetic for, so it
    /// is suspended; a guard the CHECK's own short-circuit pushed says exactly
    /// that, so it rides the assumption. One stack carries both, so neither
    /// half can be read off the guard alone.</para>
    /// </summary>
    [Theory]
    // The maximum reaches the body through the check's LEFT operand.
    [InlineData("value > 100 || value + value >= 0", "value > 100 && value + value >= 0")]
    // A large NEGATIVE value reaches it the same way, and doubles past the
    // range just as far — the guard is what excludes it, not the sign.
    [InlineData("value < 0 || value + value < 100", "value < 0 && value + value < 100")]
    public void ACheckThatShortCircuitsPastItsArithmetic_AssumesItOnlyWhereItEvaluatesIt(
        string shortCircuiting, string guarded)
    {
        var shortCircuit = $@"
module T

error BigError {{
  OutOfRange
}}

type Big: Integer
  check {shortCircuiting} rejects BigError.OutOfRange

entity Box {{
  Id: Uuid
  Value: Big
}}

pure Cancel(box: Box): Integer
  verify ""a value doubled and taken away twice is zero"" forall (box) {{
    (box) == 0
  }}
{{
  return box.Value + box.Value - box.Value - box.Value;
}}
";
        var refused = Discharge(shortCircuit);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, refused.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, refused.Reason);

        // The control: the same body under a check that evaluates the double
        // for every value it admits.
        var whole = Discharge(shortCircuit.Replace(
            shortCircuiting, guarded, StringComparison.Ordinal));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, whole.Outcome);
    }
}
