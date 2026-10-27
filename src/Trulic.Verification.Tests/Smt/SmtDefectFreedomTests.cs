using System;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// ADR-0009 defect-freedom: a <c>Verified</c> quantified claim asserts the claim
/// holds AND no defect (arithmetic overflow) is reachable over the quantified
/// domain. An unbounded integer <c>+ - *</c> can overflow its runtime width, so
/// the claim is Refused (TRULIC3016) with a bound-the-input hint rather than
/// falsely Verified. These are the issue's exact failure scenarios pinned
/// red-first, plus adversarial cases probing per-row precondition scoping.
/// </summary>
public class SmtDefectFreedomTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
    }

    // ----------------------------------------------------------------------
    // The headline: an unbounded `Square(n) >= 0` holds over ℤ but the runtime
    // `n * n` overflows the 64-bit Integer range — so it must Refuse, not Verify (#457).
    // ----------------------------------------------------------------------

    /// <summary>The refusal names the defect from the one vocabulary
    /// (ADR-0009), so a rename of the label reaches this tier rather than
    /// leaving it printing the old phrase.</summary>
    [Fact]
    public void TheRefusalNamesTheDefect_FromTheSharedVocabulary()
    {
        var r = Discharge(@"
module T

pure Square(n: Integer): Integer
  verify ""a square is never negative"" forall (n) {
    (n) >= 0
  }
{
  return n * n;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Contains(DefectKind.ArithmeticOverflow.Label(), r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void UnboundedSquare_IsRefused_ForReachableOverflow()
    {
        var r = Discharge(@"
module T

pure Square(n: Integer): Integer
  verify ""a square is never negative"" forall (n) {
    (n) >= 0
  }
{
  return n * n;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        Assert.Contains("overflow", r.Detail);
        Assert.Contains("Integer", r.Detail);
        // The refusal must be actionable — it points at bounding the input.
        Assert.Contains("where", r.Detail);
    }

    [Fact]
    public void UnboundedSuccessor_IsRefused_EvenThoughTrueOverIntegers()
    {
        // `n + 1 > n` is true over ℤ, but `n + 1` throws at n = long.MaxValue.
        var r = Discharge(@"
module T

pure Bump(n: Integer): Integer
  verify ""successor is greater"" forall (n) {
    (n) > n
  }
{
  return n + 1;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    [Fact]
    public void BoundedSquare_Verifies()
    {
        // Bounding the domain proves both the claim and defect-freedom. The
        // bound is kept modest because `n * n` is nonlinear — a wide bound is
        // still sound but leans on Z3's slower nonlinear reasoning.
        var r = Discharge(@"
module T

pure Square(n: Integer): Integer
  verify ""a square is never negative"" forall (n) where n >= -1000 && n <= 1000 {
    (n) >= 0
  }
{
  return n * n;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // No false refusals: a claim whose only "arithmetic" reads a parameter back
    // cannot overflow relative to it — the input-width assumption keeps it
    // Verified (a bare `long` is already in range).
    // ----------------------------------------------------------------------

    [Fact]
    public void IdentityWithNoArithmetic_Verifies()
    {
        var r = Discharge(@"
module T

pure Id(n: Integer): Integer
  verify ""identity"" forall (n) {
    (n) == n
  }
{
  return n;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void SubtractZero_Verifies_NotSpuriouslyRefused()
    {
        // `n - 0` equals `n`, which is in range by construction; the defect
        // discharge must assume the input is a valid long, not an unbounded ℤ.
        var r = Discharge(@"
module T

pure Same(n: Integer): Integer
  verify ""minus zero is identity"" forall (n) {
    (n) == n - 0
  }
{
  return n - 0;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void CheckBoundedArithmetic_Verifies_AssumingPreconditions()
    {
        // A symmetric `check` precondition bounds `n + 1` on both sides, so the
        // defect discharge assumes it (per-row) and the claim Verifies. This is
        // the "assume the precondition" direction of ADR-0009.
        var r = Discharge(@"
module T

pure Inc(n: Integer): Integer
  check n >= -100 rejects E.Small
  check n <= 100 rejects E.Big
  verify ""successor is greater"" forall (n) {
    (n) > n
  }
{
  return n + 1;
}

error E { Small, Big }
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Adversarial: per-row obligation scoping. A clean row must NOT rescue an
    // overflowing sibling row (no cross-row leakage), and a per-row obligation
    // is checked under exactly that row's context.
    // ----------------------------------------------------------------------

    [Fact]
    public void OneCleanRow_DoesNotMaskAnOverflowingSiblingRow()
    {
        // Row 1 (`n == n`) is defect-free; row 2's RHS `n * n` overflows. The
        // per-row obligation slicing means the whole proof must Refuse — a clean
        // sibling row cannot excuse the overflow. (`n <= n * n` holds over ℤ for
        // every integer, so the claim itself is true — only overflow refuses it.)
        var r = Discharge(@"
module T

pure Id(n: Integer): Integer
  verify ""mixed rows"" forall (n) {
    (n) == n
    (n) <= n * n
  }
{
  return n;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    [Fact]
    public void CleanRowAlone_Verifies_ConfirmingTheRefusalWasTheSiblingRow()
    {
        var r = Discharge(@"
module T

pure Id(n: Integer): Integer
  verify ""clean row only"" forall (n) {
    (n) == n
  }
{
  return n;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void FalseClaim_StillFails_NotMaskedByDefectCheck()
    {
        // A genuinely false claim reports Failed (a counter-example), not
        // Refused — defect-freedom is only consulted once the claim holds.
        var r = Discharge(@"
module T

pure Id(n: Integer): Integer
  verify ""false"" forall (n) where n >= 0 && n <= 10 {
    (n) == 5
  }
{
  return n;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // A `check`'s own condition is an evaluated runtime expression: `check
    // n + 1 < n` computes `n + 1`, which overflows at long.MaxValue. That
    // obligation must be discharged under the checks that PRECEDE it, not under
    // its own (unsatisfiable) precondition — otherwise the overflow is
    // vacuously hidden and the proof falsely Verifies.
    // ----------------------------------------------------------------------

    // ----------------------------------------------------------------------
    // An overflow in an UNREACHABLE `if` branch must not refuse a valid proof:
    // the branch's arithmetic never runs at runtime, so its obligation is
    // discharged under the (unsatisfiable) branch guard (ADR-0009).
    // ----------------------------------------------------------------------

    [Fact]
    public void UnreachableBranchOverflow_DoesNotRefuse()
    {
        var r = Discharge(@"
module T

pure Safe(n: Integer): Integer
  verify ""identity"" forall (n) {
    (n) == n
  }
{
  return if (true) { n } else { n + 1 };
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void ReachableBranchOverflow_StillRefuses()
    {
        // The guard must not over-hide: a reachable branch's overflow is still
        // caught (`n + 1` under `n > 0` overflows at long.MaxValue).
        var r = Discharge(@"
module T

pure Grow(n: Integer): Integer
  verify ""grows"" forall (n) where n > 0 {
    (n) >= 0
  }
{
  return if (n > 0) { n + 1 } else { 0 };
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        Assert.Contains("overflow", r.Detail);
    }

    // ----------------------------------------------------------------------
    // The same vacuous-excuse guard, one level down: an inlined callee's body
    // arithmetic is discharged under the callee's checks, but the callee CHECK
    // condition's own arithmetic is not — so `check n + 1 < 100` cannot excuse
    // the `n + 1` overflow the check itself evaluates.
    // ----------------------------------------------------------------------

    [Fact]
    public void CalleeCheckConditionOverflow_IsNotExcusedByItsOwnCheck()
    {
        var r = Discharge(@"
module T

error E { Bad }

pure Guarded(n: Integer): Integer
  rejects E
  check n + 1 < 100 rejects E.Bad
{
  return n;
}

pure Outer(n: Integer): Integer
  verify ""delegates"" forall (n) {
    (n) == n
  }
{
  return Guarded(n);
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        Assert.Contains("overflow", r.Detail);
    }

    [Fact]
    public void CheckConditionOverflow_IsNotVacuouslyHidden()
    {
        var r = Discharge(@"
module T

error E { Bad }

pure F(n: Integer): Integer
  rejects E
  check n + 1 < n rejects E.Bad
  verify ""p"" forall (n) {
    (n) == n
  }
{
  return n;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        Assert.Contains("overflow", r.Detail);
    }

    // ----------------------------------------------------------------------
    // The `Real` half (#910). A `Decimal` is `±c × 10⁻ˢ` with `c < 2⁹⁶`, and an
    // operation whose exact result leaves that range throws, exactly as an
    // integer one does. The encoding is Z3 `Real`, which is unbounded, so the
    // bound has to be stated or the tier blesses a body the runtime cannot
    // evaluate.
    // ----------------------------------------------------------------------

    [Fact]
    public void UnboundedDecimalProduct_IsRefused_ForReachableOverflow()
    {
        var r = Discharge(@"
module T

pure Double(a: Decimal): Decimal
  verify ""a double is never negative"" forall (a) where a >= 0.0 {
    (a) >= 0.0
  }
{
  return a * 2;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        Assert.Contains("overflow", r.Detail, StringComparison.Ordinal);
        Assert.Contains("Decimal", r.Detail, StringComparison.Ordinal);
        Assert.Contains("where", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void BoundedDecimalProduct_ReachesNoDefect()
    {
        // The differential for the refusal above: bounding the input proves
        // defect-freedom, so the bound is what the range obligation was
        // missing. The claim is still refused, for a reason that is no
        // defect: a 28-digit input doubles past what a Decimal holds, and the
        // host rounds it (#751).
        var r = Discharge(@"
module T

pure Double(a: Decimal): Decimal
  verify ""a double is never negative"" forall (a) where a >= 0.0 && a <= 1000.0 {
    (a) >= 0.0
  }
{
  return a * 2;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.RefusedOperator, r.Reason);
        Assert.Contains("more digits than a Decimal holds", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void UnboundedDecimalSum_IsRefused_EvenThoughTrueOverTheReals()
    {
        // `a + b >= a` is true over ℝ for `b >= 0`, and the sum still throws
        // near the top of the range — the `Integer` case one sort over.
        var r = Discharge(@"
module T

pure Add(a: Decimal, b: Decimal): Decimal
  verify ""adding a non-negative does not decrease"" forall (a, b) where b >= 0.0 {
    (a, b) >= a
  }
{
  return a + b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        Assert.Contains("Decimal", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void DecimalInput_IsAssumedRepresentable_SoAStepDownIsNotRefused()
    {
        // No `Decimal` a host can build lies outside the range, so a parameter
        // carries the bound the way a timeline input does (ADR-0029). Without
        // that assumption `a - 1.0` reads as an unbounded real and this refuses,
        // although a step down from a non-negative cannot leave a range the
        // input is already inside. (Halving was the fixture once: `a * 0.5`
        // can need a 29th place, and that product is now refused for scale.)
        var r = Discharge(@"
module T

pure StepDown(a: Decimal): Decimal
  verify ""a step down from a non-negative stays above minus one"" forall (a) where a >= 0.0 {
    (a) >= -1.0
  }
{
  return a - 1.0;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void MoneyBackedAlias_TakesTheSameBound()
    {
        // The obligation is keyed on the encoded sort, so an alias that
        // collapses to `Decimal` carries the same bound as the primitive.
        var r = Discharge(@"
module T

type Money: Decimal

pure Total(m: Money): Money
  verify ""a total is never negative"" forall (m) where m >= 0.0 {
    (m) >= 0.0
  }
{
  return m * 2;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        Assert.Contains("Decimal", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void IntegerOperandMixedWithDecimal_TakesTheDecimalBound()
    {
        // `n * 2.0` is decimal arithmetic at run time whatever `n` is declared,
        // so the bound follows the RESULT's sort and not the operands'.
        var r = Discharge(@"
module T

pure Scale(n: Integer): Decimal
  verify ""scaling a non-negative stays non-negative"" forall (n) where n >= 0 {
    (n) >= 0.0
  }
{
  return n * 2.0;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void DecimalOverflow_UnderAShortCircuitGuard_IsDischargedUnderIt()
    {
        // The ADR-0009 short-circuit narrowing reads the same on the Real side:
        // the product runs only when the left operand lets it through, so the
        // bound beside it answers the range obligation. Range obligations are
        // judged first, so the refusal that remains is the product's
        // precision (#751), not a defect.
        var r = Discharge(@"
module T

pure Small(a: Decimal): Boolean
  verify ""a bounded double stays under the cap"" forall (a) where a >= 0.0 {
    (a) == a < 1000.0 && a * 2 < 2000.0
  }
{
  return a < 1000.0 && a * 2 < 2000.0;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.RefusedOperator, r.Reason);
    }

    /// <summary>Constant arithmetic runs as its folded value, so an
    /// intermediate past the 64-bit range is no defect site, and nor is a value
    /// past it at a <c>Decimal</c> slot; arithmetic over an input beside the
    /// folded value keeps its own obligation.</summary>
    [Theory]
    [InlineData("Integer", "(9223372036854775807 + 1) - 1", "(n) == 9223372036854775807", ProofDischargeEngine.Outcome.Verified)]
    [InlineData("Integer", "-(0 - 9223372036854775807 - 1) - 1", "(n) == 9223372036854775807", ProofDischargeEngine.Outcome.Verified)]
    [InlineData("Decimal", "9223372036854775807 + 1", "(n) == 9223372036854775808", ProofDischargeEngine.Outcome.Verified)]
    [InlineData("Integer", "n + ((9223372036854775807 + 1) - 1)", "(n) >= n", ProofDischargeEngine.Outcome.Refused)]
    public void ConstantArithmetic_IsItsFoldedValue(
        string result, string body, string claim, ProofDischargeEngine.Outcome outcome)
    {
        var r = Discharge($@"
module T

pure Folded(n: Integer): {result}
  verify ""folded"" forall (n) {{
    {claim}
  }}
{{
  return {body};
}}
");
        Assert.Equal(outcome, r.Outcome);
        if (outcome == ProofDischargeEngine.Outcome.Refused)
            Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    // ----------------------------------------------------------------------
    // A `with` update is computed, not given: the field it sets holds the
    // update only when the update fits the field's range. Assuming that range
    // for the result constrained the update to it, so the reachable overflow
    // of `s.Count + 1` at long.MaxValue dropped out of the search (#744).
    // ----------------------------------------------------------------------

    private const string CounterShape = @"
module T

shape Counter {
  Count: Integer
}
";

    [Fact]
    public void AWithUpdateThatCanOverflow_IsRefusedRatherThanProven()
    {
        var r = Discharge(CounterShape + @"
pure Bump(s: Counter): Counter
  verify ""bump moves the count"" forall (s) {
    (s) != s
  }
{
  return s with { Count: s.Count + 1 };
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        Assert.Contains("overflow", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void AWithUpdateInABranchNotTaken_DoesNotNarrowTheInput()
    {
        // With `go` false the update is never evaluated, so `s.Count` may be
        // long.MaxValue, where the claim is false. An update whose range
        // was assumed unconditionally hid that witness.
        var r = Discharge(CounterShape + @"
pure Maybe(s: Counter, go: Boolean): Counter
  verify ""the count is never the top"" forall (s, go) where !go {
    (s, go) != s with { Count: 9223372036854775807 }
  }
{
  if (go) {
    return s with { Count: s.Count + 1 };
  }
  return s;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void AWithUpdateUnderAConditional_IsRefusedRatherThanProven()
    {
        // The result is the conditional, not the update, and the claim reads
        // its field: that read must not assume the field fits either.
        var r = Discharge(CounterShape + @"
pure Maybe(s: Counter, go: Boolean): Counter
  verify ""a taken update moves the count"" forall (s, go) where go {
    (s, go) != s
  }
{
  if (go) {
    return s with { Count: s.Count + 1 };
  }
  return s;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    // ----------------------------------------------------------------------
    // The range of a field is assumed only of an INPUT: a parameter, a
    // binding, or a field read off one, however deep. Everything a body
    // computes (a `with`, a conditional, a field of a computed record, a
    // call's result) owes its range instead (#744). Each test below is a
    // route by which a computed value once reached an assumed range.
    // ----------------------------------------------------------------------

    private const string OuterShape = @"
module T

shape Counter {
  Count: Integer
}

shape Outer {
  Inner: Counter
}
";

    [Fact]
    public void ANestedWithUpdate_IsRefusedRatherThanProven()
    {
        // The claim's equality reads Count off the outer record's Inner,
        // a record the body computed.
        var r = Discharge(OuterShape + @"
pure Bump(s: Outer): Outer
  verify ""bump moves the count"" forall (s) {
    (s) != s
  }
{
  return s with { Inner: s.Inner with { Count: s.Inner.Count + 1 } };
}
");
        Assert.True(r.Outcome == ProofDischargeEngine.Outcome.Refused, $"{r.Outcome}: {r.Detail}");
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    [Fact]
    public void ANestedWithUpdate_ReadThroughACall_IsRefusedRatherThanProven()
    {
        // The callee reads the computed Inner off its argument; its result
        // is a field of a computed record, inlined.
        var r = Discharge(OuterShape + @"
pure InnerOf(o: Outer): Counter {
  return o.Inner;
}

pure Bump(s: Outer): Counter
  verify ""bump moves the count"" forall (s) {
    (s) != s.Inner
  }
{
  return InnerOf(s with { Inner: s.Inner with { Count: s.Inner.Count + 1 } });
}
");
        Assert.True(r.Outcome == ProofDischargeEngine.Outcome.Refused, $"{r.Outcome}: {r.Detail}");
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    [Fact]
    public void ANestedWithUpdate_UnderAConditional_IsRefusedRatherThanProven()
    {
        // Count is read off the conditional's Inner: a conditional of a
        // computed field and an input's field.
        var r = Discharge(OuterShape + @"
pure Maybe(s: Outer, go: Boolean): Outer
  verify ""a taken bump moves the count"" forall (s, go) where go {
    (s, go) != s
  }
{
  if (go) {
    return s with { Inner: s.Inner with { Count: s.Inner.Count + 1 } };
  }
  return s;
}
");
        Assert.True(r.Outcome == ProofDischargeEngine.Outcome.Refused, $"{r.Outcome}: {r.Detail}");
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    [Fact]
    public void ABoundedNestedWithUpdate_IsStillProven()
    {
        // An input's nested field keeps its range: only the computed value
        // owes one, and the `where` bounds it.
        var r = Discharge(OuterShape + @"
pure Bump(s: Outer): Outer
  verify ""bump moves the count"" forall (s) where s.Inner.Count < 1000 {
    (s) != s
  }
{
  return s with { Inner: s.Inner with { Count: s.Inner.Count + 1 } };
}
");
        Assert.True(r.Outcome == ProofDischargeEngine.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
    }

    [Fact]
    public void AnInputsNestedField_KeepsItsRange()
    {
        // No computed value: the nested read of an input is an input, and
        // its range is assumed, so a claim only the range makes true holds.
        var r = Discharge(OuterShape + @"
pure Top(s: Outer): Integer
  verify ""the count is at most the top"" forall (s) {
    (s) <= 9223372036854775807
  }
{
  return s.Inner.Count;
}
");
        Assert.True(r.Outcome == ProofDischargeEngine.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
    }

    [Fact]
    public void ABoundedWithUpdate_IsStillProven()
    {
        var r = Discharge(CounterShape + @"
pure Bump(s: Counter): Counter
  verify ""bump moves the count"" forall (s) where s.Count < 1000 {
    (s) != s
  }
{
  return s with { Count: s.Count + 1 };
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }
}
