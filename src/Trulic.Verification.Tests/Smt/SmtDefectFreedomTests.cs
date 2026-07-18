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
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ProofBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ProofBlocks[0], fn, module);
    }

    // ----------------------------------------------------------------------
    // The headline: an unbounded `Square(n) >= 0` holds over ℤ but the runtime
    // `n * n` overflows Int64 — so it must Refuse, not Verify (#457).
    // ----------------------------------------------------------------------

    [Fact]
    public void UnboundedSquare_IsRefused_ForReachableOverflow()
    {
        var r = Discharge(@"
module T

pure Square(n: Integer): Integer
  proof ""a square is never negative"" forall (n) {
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
  proof ""successor is greater"" forall (n) {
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
  proof ""a square is never negative"" forall (n) where n >= -1000 && n <= 1000 {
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
  proof ""double is plus self"" forall (n) {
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
  proof ""double is plus self"" forall (n) where n >= -1000000 && n <= 1000000 {
    (n) == n + n
  }
{
  return n * 2;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, bounded.Outcome);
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
  proof ""identity"" forall (n) {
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
  proof ""minus zero is identity"" forall (n) {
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
  proof ""successor is greater"" forall (n) {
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
  proof ""mixed rows"" forall (n) {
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
  proof ""clean row only"" forall (n) {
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
  proof ""false"" forall (n) where n >= 0 && n <= 10 {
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
  proof ""p"" forall (n) {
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
  proof ""identity"" forall (n) {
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
  proof ""grows"" forall (n) where n > 0 {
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
  proof ""bump grows"" forall (n) {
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
  proof ""delegates"" forall (n) {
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
  proof ""p"" forall (n) {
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
}
