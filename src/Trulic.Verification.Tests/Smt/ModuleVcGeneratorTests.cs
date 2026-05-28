using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// End-to-end corpus for the whole-module VC generator (ADR-0003).
///
/// <para>The skeleton generator is wired but each family's encoding logic
/// lands in a follow-up slice; tests for unimplemented families are
/// marked <c>[Fact(Skip = "Requires #201 slice: …")]</c> per the project
/// convention in <c>.claude/CLAUDE.md</c> ("Tests blocked on an
/// unimplemented feature are marked …").</para>
///
/// <para>The first group of tests exercises the dispatcher itself — every
/// claim family flows through one entry point and produces zero results
/// on an empty / unrelated module.</para>
/// </summary>
public class ModuleVcGeneratorTests
{
    private static ModuleVcGenerator.Output Run(string source)
    {
        var module = TrulicParser.Parse(source);
        return ModuleVcGenerator.Run(new[] { module }, new[] { "test.trulic" });
    }

    // ------------------------------------------------------------------
    // Dispatcher contract — always available, regardless of family-slice
    // implementation status.
    // ------------------------------------------------------------------

    [Fact]
    public void Empty_Module_ProducesNoResults_AndNoDiagnostics()
    {
        var output = Run(@"module Test.Empty");
        Assert.Empty(output.Results);
        Assert.Empty(output.Diagnostics);
    }

    [Fact]
    public void Module_WithoutCheckableConstructs_ProducesNoResults()
    {
        var output = Run(@"
module Test.NoChecks

pure Identity(n: Integer): Integer { return n; }
");
        Assert.Empty(output.Results);
        Assert.Empty(output.Diagnostics);
    }

    // ------------------------------------------------------------------
    // Claim family: check satisfiability
    // ------------------------------------------------------------------

    [Fact]
    public void CheckSatisfiability_InhabitedTypeAlias_Verifies()
    {
        var output = Run(@"
module Test.CheckSat

type PositiveInt: Integer check value > 0 rejects InvalidValue(Integer)
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Verified, checkVc.State);
        Assert.Equal(VcTier.Fast, checkVc.Tier);
    }

    [Fact]
    public void CheckSatisfiability_UninhabitedTypeAlias_Fails()
    {
        var output = Run(@"
module Test.CheckSat

type Impossible: Integer check value > 0 && value < 0 rejects InvalidValue(Integer)
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Failed, checkVc.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, checkVc.Reason);
        Assert.Null(checkVc.Witness); // UNSAT-failure renders no witness.
    }

    [Fact]
    public void CheckSatisfiability_AliasWithoutChecks_ProducesNoResult()
    {
        var output = Run(@"
module Test.CheckSat

type PlainInt: Integer
");
        Assert.DoesNotContain(output.Results, r => r.Claim == ModuleVcClaim.CheckSatisfiability);
    }

    [Fact]
    public void CheckSatisfiability_ShapeWithCheck_Verifies()
    {
        // Exercises the shape branch (vs the type-alias branch). The
        // check references a field, and the shape is inhabited (any
        // non-negative Quantity satisfies it).
        var output = Run(@"
module Test.CheckSat

shape Bag {
  Quantity: Integer

  check Quantity >= 0 rejects InvalidBag(""quantity"")
}
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Verified, checkVc.State);
    }

    [Fact]
    public void CheckSatisfiability_EntityWithCheck_Verifies()
    {
        // Exercises the entity branch.
        var output = Run(@"
module Test.CheckSat

entity Account {
  Balance: Integer

  check Balance >= 0 rejects InvalidAccount(""negative"")
}
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Verified, checkVc.State);
    }

    [Fact]
    public void CheckSatisfiability_RefusedExpression_RoutesToRefused()
    {
        // A check the SmtExprEncoder doesn't understand (here, indexing
        // into a list) routes to Refused with reason RefusedOperator.
        var output = Run(@"
module Test.CheckSat

type Constrained: Integer check value / 2 == 0 rejects Bad(""odd"")
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Refused, checkVc.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, checkVc.Reason);
    }

    // ------------------------------------------------------------------
    // Claim family: rejection completeness
    // ------------------------------------------------------------------

    [Fact]
    public void RejectionCompleteness_ReachableVariant_Verifies()
    {
        var output = Run(@"
module Test.Rejection

error DivError {
  ZeroDivisor
}

pure SafeDiv(a: Integer, b: Integer): Integer
  rejects DivError
  check b != 0 rejects DivError.ZeroDivisor
{
  return a / b;
}
");
        var rcVcs = output.Results.Where(r => r.Claim == ModuleVcClaim.RejectionCompleteness).ToList();
        Assert.Single(rcVcs);
        Assert.Equal(VerificationState.Verified, rcVcs[0].State);
        Assert.Equal(VcTier.Instant, rcVcs[0].Tier);
    }

    [Fact]
    public void RejectionCompleteness_DeadVariant_Fails()
    {
        var output = Run(@"
module Test.Rejection

error DivError {
  ZeroDivisor
  Overflow
}

pure SafeDiv(a: Integer, b: Integer): Integer
  rejects DivError
  check b != 0 rejects DivError.ZeroDivisor
{
  return a / b;
}
");
        var deadVariantVcs = output.Results.Where(r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.Reason == VerificationFailureReason.RejectionVariantDead).ToList();
        Assert.Single(deadVariantVcs);
        Assert.Contains("Overflow", deadVariantVcs[0].Message);
    }

    [Fact]
    public void RejectionCompleteness_FunctionWithoutRejects_ProducesNoResult()
    {
        var output = Run(@"
module Test.Rejection

pure Identity(n: Integer): Integer { return n; }
");
        Assert.DoesNotContain(output.Results, r => r.Claim == ModuleVcClaim.RejectionCompleteness);
    }

    // ------------------------------------------------------------------
    // Claim family: match exhaustiveness under guards
    // ------------------------------------------------------------------

    [Fact]
    public void MatchExhaustiveness_FullyCoveredGuards_Verifies()
    {
        // Every arm has a guard; the disjunction `> 0 || < 0 || == 0`
        // covers every integer, so the VC closes Verified.
        var output = Run(@"
module Test.Match

pure Sign(n: Integer): Integer {
  return match n {
    n when n > 0 => 1,
    n when n < 0 => -1,
    n when n == 0 => 0,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Verified, matchVc.State);
        Assert.Equal(VcTier.Fast, matchVc.Tier);
    }

    [Fact]
    public void MatchExhaustiveness_UncoveredGuards_Fails()
    {
        // `> 0 || < 0` leaves n == 0 uncovered.
        var output = Run(@"
module Test.Match

pure NonZeroSign(n: Integer): Integer {
  return match n {
    n when n > 0 => 1,
    n when n < 0 => -1,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    [Fact]
    public void MatchExhaustiveness_WildcardArm_SkipsClaim()
    {
        // An unguarded identifier arm trivially covers everything;
        // the structural pass owns this and no module VC fires.
        var output = Run(@"
module Test.Match

pure Always(n: Integer): Integer {
  return match n {
    n when n > 0 => 1,
    n => 0,
  };
}
");
        Assert.DoesNotContain(output.Results, r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
    }

    // ------------------------------------------------------------------
    // Claim family: invariant preservation
    // ------------------------------------------------------------------

    [Fact]
    public void InvariantPreservation_StructuralShortCircuit_ProducesInstantTier()
    {
        // The shape's check references `Balance`. The Activate transformer
        // assigns `Status` only — disjoint from `Balance`, so the
        // structural short-circuit fires: Verified at tier Instant.
        var output = Run(@"
module Test.Invariant

union AccountStatus {
  Pending
  Active
}

shape Account {
  Balance: Integer
  Status: AccountStatus

  transitions on Status {
    Activate() {
      Pending => Active
    }
  }

  check Balance >= 0 rejects InvalidBalance(""negative"")
}
");
        var instant = output.Results.Where(r =>
            r.Claim == ModuleVcClaim.InvariantPreservation
            && r.Tier == VcTier.Instant
            && r.State == VerificationState.Verified).ToList();
        Assert.NotEmpty(instant);
    }

    [Fact]
    public void InvariantPreservation_FieldOverlap_StaysUnverified()
    {
        // The Deposit transformer assigns Balance; the shape's check
        // references Balance. Non-disjoint → SMT-discharge path; day-1
        // emits Unverified honestly rather than silently Verified.
        var output = Run(@"
module Test.Invariant

union AccountStatus {
  Pending
  Active
}

shape Account {
  Balance: Integer
  Status: AccountStatus

  transitions on Status {
    Deposit(amount: Integer) {
      Active => Active
        with { Balance: Balance + amount }
    }
  }

  check Balance >= 0 rejects InvalidBalance(""negative"")
}
");
        var overlap = output.Results.Where(r =>
            r.Claim == ModuleVcClaim.InvariantPreservation
            && r.State == VerificationState.Unverified).ToList();
        Assert.NotEmpty(overlap);
        Assert.All(overlap, vc => Assert.Equal(VcTier.Background, vc.Tier));
    }
}
