using System;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// ADR-0009 defect-freedom: a <c>Verified</c> quantified claim asserts the claim
/// holds AND no defect (arithmetic overflow) is reachable over the quantified
/// domain. An unbounded integer <c>+ - *</c> can overflow its runtime width, so
/// Z3 finds an input where it does, the run meets the overflow there, and the
/// claim fails with that input rather than being falsely Verified (#1261). A
/// defect the run does not meet at Z3's input is refused (TRULIC3016) with a
/// bound-the-input hint. These are the issue's exact failure scenarios pinned
/// red-first, plus adversarial cases probing per-row precondition scoping.
/// </summary>
public class SmtDefectFreedomTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var hir = EngineModules.Bind(TrulicParser.Parse(source));
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Forall.Length > 0);
        return ProofDischargeEngine.Discharge(fn.Forall[0], fn, hir);
    }

    // ----------------------------------------------------------------------
    // The headline: an unbounded `Square(n) >= 0` holds over ℤ but the runtime
    // `n * n` overflows the 64-bit Integer range — so it must fail, not Verify (#457).
    // ----------------------------------------------------------------------

    /// <summary>The failure names the defect from the one vocabulary
    /// (ADR-0009), so a rename of the label reaches this tier rather than
    /// leaving it printing the old phrase.</summary>
    [Fact]
    public void TheFailureNamesTheDefect_FromTheSharedVocabulary()
    {
        var r = Discharge(@"
module T

pure Square(n: Integer): Integer
{
  return n * n

  verify ""a square is never negative"" forall (n) {
    (n) >= 0
  }
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
    }

    [Fact]
    public void UnboundedSquare_FailsAtAReachableOverflow()
    {
        var r = Discharge(@"
module T

pure Square(n: Integer): Integer
{
  return n * n

  verify ""a square is never negative"" forall (n) {
    (n) >= 0
  }
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
    }

    [Fact]
    public void UnboundedSuccessor_Fails_EvenThoughTrueOverIntegers()
    {
        // `n + 1 > n` is true over ℤ, but `n + 1` throws at n = long.MaxValue.
        var r = Discharge(@"
module T

pure Bump(n: Integer): Integer
{
  return n + 1

  verify ""successor is greater"" forall (n) {
    (n) > n
  }
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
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
{
  return n * n

  verify ""a square is never negative"" forall (n) where n >= -1000 && n <= 1000 {
    (n) >= 0
  }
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
{
  return n

  verify ""identity"" forall (n) {
    (n) == n
  }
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
{
  return n - 0

  verify ""minus zero is identity"" forall (n) {
    (n) == n - 0
  }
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
{
  return n + 1

  verify ""successor is greater"" forall (n) {
    (n) > n
  }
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
        // per-row obligation slicing means the whole proof must fail — a clean
        // sibling row cannot excuse the overflow. (`n <= n * n` holds over ℤ for
        // every integer, so the claim itself is true — only overflow fails it.)
        var r = Discharge(@"
module T

pure Id(n: Integer): Integer
{
  return n

  verify ""mixed rows"" forall (n) {
    (n) == n
    (n) <= n * n
  }
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
    }

    [Fact]
    public void CleanRowAlone_Verifies_ConfirmingTheRefusalWasTheSiblingRow()
    {
        var r = Discharge(@"
module T

pure Id(n: Integer): Integer
{
  return n

  verify ""clean row only"" forall (n) {
    (n) == n
  }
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
{
  return n

  verify ""false"" forall (n) where n >= 0 && n <= 10 {
    (n) == 5
  }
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
{
  return true ? n : n + 1

  verify ""identity"" forall (n) {
    (n) == n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void ReachableBranchOverflow_StillFails()
    {
        // The guard must not over-hide: a reachable branch's overflow is still
        // caught (`n + 1` under `n > 0` overflows at long.MaxValue).
        var r = Discharge(@"
module T

pure Grow(n: Integer): Integer
{
  return n > 0 ? n + 1 : 0

  verify ""grows"" forall (n) where n > 0 {
    (n) >= 0
  }
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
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
  return n
}

pure Outer(n: Integer): Integer
{
  return Guarded(n)

  verify ""delegates"" forall (n) {
    (n) == n
  }
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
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
{
  return n

  verify ""p"" forall (n) {
    (n) == n
  }
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
    }

    // ----------------------------------------------------------------------
    // The `Real` half (#910). A `Decimal` is `±c × 10⁻ˢ` with `c < 2⁹⁶`, and an
    // operation whose exact result leaves that range throws, exactly as an
    // integer one does. The encoding is Z3 `Real`, which is unbounded, so the
    // bound has to be stated or the tier blesses a body the runtime cannot
    // evaluate.
    // ----------------------------------------------------------------------

    [Fact]
    public void UnboundedDecimalProduct_ReportsTheConversionDefect()
    {
        const string source = @"
module T

pure Double(a: Decimal): Decimal
{
  return (a * 2).toDecimalExact()

  verify ""zero"" { (0.0) == 0.0 }
  verify ""a double is never negative"" forall (a) where a >= 0.0 {
    (a) >= 0.0
  }
}
";
        DecimalConversionProofTests.AssertResult(Discharge(source), source);
    }

    [Fact]
    public void BoundedDecimalProduct_ReachesNoDefect()
    {
        // Exact Rational multiplication preserves every supplied Decimal digit.
        var r = Discharge(@"
module T

pure Double(a: Decimal): Rational
{
  return a * 2

  verify ""a double is never negative"" forall (a) where a >= 0.0 && a <= 1000.0 {
    (a) >= 0.0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void UnboundedDecimalSum_Fails_EvenThoughTrueOverTheReals()
    {
        // `a + b >= a` is true over ℝ for `b >= 0`, and the sum still throws
        // near the top of the range — the `Integer` case one sort over.
        var r = Discharge(@"
module T

pure Add(a: Decimal, b: Decimal): Decimal
{
  return (a + b).toDecimalExact()

  verify ""adding a non-negative does not decrease"" forall (a, b) where b >= 0.0 {
    (a, b) >= a
  }
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.NonRepresentableConversion);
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
{
  return a - 1.0

  verify ""a step down from a non-negative stays above minus one"" forall (a) where a >= 0.0 {
    (a) >= -1.0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void MoneyBackedAlias_TakesTheSameBound()
    {
        // The obligation is keyed on the encoded sort, so an alias that
        // collapses to `Decimal` carries the same bound as the primitive.
        const string source = @"
module T

type Money: Decimal

pure Total(m: Money): Money
{
  return (m * 2).toDecimalExact()

  verify ""zero"" { (0.0) == 0.0 }
  verify ""a total is never negative"" forall (m) where m >= 0.0 {
    (m) >= 0.0
  }
}
";
        DecimalConversionProofTests.AssertResult(Discharge(source), source);
    }

    [Fact]
    public void IntegerOperandMixedWithDecimal_TakesTheDecimalBound()
    {
        // `n * 2.0` is decimal arithmetic at run time whatever `n` is declared,
        // so the bound follows the RESULT's sort and not the operands'.
        var r = Discharge(@"
module T

pure Scale(n: Integer): Rational
{
  return n * 2.0

  verify ""scaling a non-negative stays non-negative"" forall (n) where n >= 0 {
    (n) >= 0.0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void DecimalOverflow_UnderAShortCircuitGuard_IsDischargedUnderIt()
    {
        // The ADR-0009 short-circuit narrowing reads the same on the Real side:
        // the product runs only when the left operand lets it through, so the
        // bound beside it answers the range obligation, and the claim restates
        // the body, whose product the solver reads as the host's rounding
        // (R2.11, #751), so it discharges.
        var r = Discharge(@"
module T

pure Small(a: Decimal): Boolean
{
  return a < 1000.0 && a * 2 < 2000.0

  verify ""a bounded double stays under the cap"" forall (a) where a >= 0.0 {
    (a) == a < 1000.0 && a * 2 < 2000.0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    /// <summary>Destination widening preserves checked Integer intermediates.</summary>
    [Theory]
    [InlineData("Integer", "(9223372036854775807 + 1) - 1", "(n) == 9223372036854775807")]
    [InlineData("Integer", "-(0 - 9223372036854775807 - 1) - 1", "(n) == 9223372036854775807")]
    [InlineData("Decimal", "9223372036854775807 + 1", "(n) == 9223372036854775808")]
    [InlineData("Integer", "n + ((9223372036854775807 + 1) - 1)", "(n) >= n")]
    public void ConstantArithmetic_ChecksEveryIntermediate(string result, string body, string claim)
    {
        var r = Discharge($@"
module T

pure Folded(n: Integer): {result}
{{
  return {body};

  verify ""folded"" forall (n) {{
    {claim}
  }}
}}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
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
    public void AWithUpdateThatCanOverflow_FailsRatherThanProven()
    {
        var r = Discharge(CounterShape + @"
pure Bump(s: Counter): Counter
{
  return s with { Count: s.Count + 1 }

  verify ""bump moves the count"" forall (s) {
    (s) != s
  }
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
    }

    [Fact]
    public void AWithUpdateInABranchNotTaken_DoesNotNarrowTheInput()
    {
        // With `go` false the update is never evaluated, so `s.Count` may be
        // long.MaxValue, where the claim is false. An update whose range
        // was assumed unconditionally hid that witness.
        var r = Discharge(CounterShape + @"
pure Maybe(s: Counter, go: Boolean): Counter
{
  if (go) {
    return s with { Count: s.Count + 1 }
  }
  return s

  verify ""the count is never the top"" forall (s, go) where !go {
    (s, go) != s with { Count: 9223372036854775807 }
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void AWithUpdateUnderAConditional_FailsRatherThanProven()
    {
        // The result is the conditional, not the update, and the claim reads
        // its field: that read must not assume the field fits either.
        var r = Discharge(CounterShape + @"
pure Maybe(s: Counter, go: Boolean): Counter
{
  if (go) {
    return s with { Count: s.Count + 1 }
  }
  return s

  verify ""a taken update moves the count"" forall (s, go) where go {
    (s, go) != s
  }
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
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
    public void ANestedWithUpdate_FailsRatherThanProven()
    {
        // The claim's equality reads Count off the outer record's Inner,
        // a record the body computed.
        var r = Discharge(OuterShape + @"
pure Bump(s: Outer): Outer
{
  return s with { Inner: s.Inner with { Count: s.Inner.Count + 1 } }

  verify ""bump moves the count"" forall (s) {
    (s) != s
  }
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
    }

    [Fact]
    public void ANestedWithUpdate_ReadThroughACall_FailsRatherThanProven()
    {
        // The callee reads the computed Inner off its argument; its result
        // is a field of a computed record, inlined.
        var r = Discharge(OuterShape + @"
pure InnerOf(o: Outer): Counter {
  return o.Inner
}

pure Bump(s: Outer): Counter
{
  return InnerOf(s with { Inner: s.Inner with { Count: s.Inner.Count + 1 } })

  verify ""bump moves the count"" forall (s) {
    (s) != s.Inner
  }
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
    }

    [Fact]
    public void ANestedWithUpdate_UnderAConditional_FailsRatherThanProven()
    {
        // Count is read off the conditional's Inner: a conditional of a
        // computed field and an input's field.
        var r = Discharge(OuterShape + @"
pure Maybe(s: Outer, go: Boolean): Outer
{
  if (go) {
    return s with { Inner: s.Inner with { Count: s.Inner.Count + 1 } }
  }
  return s

  verify ""a taken bump moves the count"" forall (s, go) where go {
    (s, go) != s
  }
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
    }

    [Fact]
    public void ABoundedNestedWithUpdate_IsStillProven()
    {
        // An input's nested field keeps its range: only the computed value
        // owes one, and the `where` bounds it.
        var r = Discharge(OuterShape + @"
pure Bump(s: Outer): Outer
{
  return s with { Inner: s.Inner with { Count: s.Inner.Count + 1 } }

  verify ""bump moves the count"" forall (s) where s.Inner.Count < 1000 {
    (s) != s
  }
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
{
  return s.Inner.Count

  verify ""the count is at most the top"" forall (s) {
    (s) <= 9223372036854775807
  }
}
");
        Assert.True(r.Outcome == ProofDischargeEngine.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
    }

    [Fact]
    public void ABoundedWithUpdate_IsStillProven()
    {
        var r = Discharge(CounterShape + @"
pure Bump(s: Counter): Counter
{
  return s with { Count: s.Count + 1 }

  verify ""bump moves the count"" forall (s) where s.Count < 1000 {
    (s) != s
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    /// <summary>The first claim fails only for an <c>a</c> above the largest <c>Integer</c>, so it holds. The second
    /// fails for the largest.</summary>
    [Theory]
    [InlineData("100000000000000.0", ProofDischargeEngine.Outcome.Verified)]
    [InlineData("900000000000.0", ProofDischargeEngine.Outcome.Failed)]
    public void AClaim_IsAskedForEachIntegerAndForNoOtherNumber(string distance, ProofDischargeEngine.Outcome expected)
    {
        var r = Discharge($$"""
            module T

            pure Ratio(a: Integer): Rational {
              return a / 1.0000001

              verify "near" forall (a) where a > 0 { (a) > a - {{distance}} }
            }
            """);

        Assert.True(r.Outcome == expected, $"{r.Outcome}: {r.Detail}");
        Assert.NotEqual(CrossCheckKind.Disputed, r.CrossCheck?.Kind);
    }
}
