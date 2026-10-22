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
    // `n * n` overflows Int64 — so it must Refuse, not Verify (#457).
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
        Assert.Contains("Int64", r.Detail);
        // The refusal must be actionable — it points at bounding the input.
        Assert.Contains("where", r.Detail);
    }

    [Fact]
    public void UnboundedSuccessor_IsRefused_EvenThoughTrueOverIntegers()
    {
        // `n + 1 > n` is true over ℤ, but `n + 1` throws at n = Int64.MaxValue.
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

    [Fact]
    public void Int32Multiply_Refused_Unbounded_Verified_WhenBoundedToInt32Safe()
    {
        // The narrower Int32 bound must be applied: `n * 2` over Int32 overflows
        // near int.MaxValue even though it is nowhere near Int64's range.
        var unbounded = Discharge(@"
module T

pure Double(n: Int32): Int32
  verify ""double is plus self"" forall (n) {
    (n) == n + n
  }
{
  return n * 2;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, unbounded.Outcome);
        Assert.Contains("Int32", unbounded.Detail);

        var bounded = Discharge(@"
module T

pure Double(n: Int32): Int32
  verify ""double is plus self"" forall (n) where n >= -1000000 && n <= 1000000 {
    (n) == n + n
  }
{
  return n * 2;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, bounded.Outcome);
    }

    [Fact]
    public void AnInt32BesideALongConstant_IsJudgedAtInt64()
    {
        // The binder types `k + 3000000000` as an Integer (the constant is
        // spelled as a long), and the host computes it in `long`; judging it
        // at Int32 width refused a sum that never overflows.
        var r = Discharge(@"
module T

pure Lift(k: Int32): Integer
  verify ""the sum is exact"" forall (k) {
    (k) == k + 3000000000
  }
{
  return k + 3000000000;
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
    // Per-node width: an `if` result carries the width of its branches, so an
    // Int32 flowing through one branch keeps the ITE result 32-bit and its
    // downstream `* 2` overflows Int32. A single conjecture-wide width would
    // widen the ITE to Int64 and miss the narrow overflow (false Verified).
    // ----------------------------------------------------------------------

    [Fact]
    public void IteResult_KeepsBranchWidth_RefusingNarrowOverflow()
    {
        var r = Discharge(@"
module T

pure F(n: Int32): Int32
  verify ""p"" forall (n) {
    (n) >= 0
  }
{
  return (if (n > 0) { n } else { 0 }) * 2;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        Assert.Contains("overflow", r.Detail);
        Assert.Contains("Int32", r.Detail);
    }

    // ----------------------------------------------------------------------
    // A `check`'s own condition is an evaluated runtime expression: `check
    // n + 1 < n` computes `n + 1`, which overflows at Int64.MaxValue. That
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
        // caught (`n + 1` under `n > 0` overflows at Int64.MaxValue).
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
    // A concrete row input to an Int32 parameter must be checked at Int32: the
    // body computes with the parameter as its declared type, so `n + 1` at the
    // Int32 boundary overflows the generated `checked int` even though the
    // literal row value carries no width of its own.
    // ----------------------------------------------------------------------

    [Fact]
    public void Int32ParameterRowInput_IsCheckedAtInt32Width()
    {
        var r = Discharge(@"
module T

pure Bump(n: Int32): Int32
  verify ""bump grows"" forall (n) {
    (2147483647) > 2147483647
  }
{
  return n + 1;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        Assert.Contains("overflow", r.Detail);
        Assert.Contains("Int32", r.Detail);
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

pure Square(a: Decimal): Decimal
  verify ""a square is never negative"" forall (a) where a >= 0.0 {
    (a) >= 0.0
  }
{
  return a * a;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        Assert.Contains("overflow", r.Detail, StringComparison.Ordinal);
        Assert.Contains("Decimal", r.Detail, StringComparison.Ordinal);
        Assert.Contains("where", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void BoundedDecimalProduct_Verifies()
    {
        // The differential for the refusal above: bounding the input proves the
        // claim AND defect-freedom, so the bound is what the tier is missing
        // rather than the Real sort itself.
        var r = Discharge(@"
module T

pure Square(a: Decimal): Decimal
  verify ""a square is never negative"" forall (a) where a >= 0.0 && a <= 1000.0 {
    (a) >= 0.0
  }
{
  return a * a;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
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
    public void DecimalInput_IsAssumedRepresentable_SoHalvingIsNotRefused()
    {
        // No `Decimal` a host can build lies outside the range, so a parameter
        // carries the bound the way a timeline input does (ADR-0029). Without
        // that assumption `a * 0.5` reads as an unbounded real and this refuses,
        // although halving cannot leave a range the input is already inside.
        var r = Discharge(@"
module T

pure Half(a: Decimal): Decimal
  verify ""half of a non-negative is non-negative"" forall (a) where a >= 0.0 {
    (a) >= 0.0
  }
{
  return a * 0.5;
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
  return m * m;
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
        // bound beside it answers the obligation.
        var r = Discharge(@"
module T

pure Small(a: Decimal): Boolean
  verify ""a bounded square stays under the cap"" forall (a) where a >= 0.0 {
    (a) == a < 1000.0 && a * a < 1000000.0
  }
{
  return a < 1000.0 && a * a < 1000000.0;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    /// <summary>Constant arithmetic runs as its folded value, so an
    /// intermediate past <c>Int64</c> is no defect site, and nor is a value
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
}
