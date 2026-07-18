using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// ADR-0010: rejection completeness discharges witness-first, then symbolically,
/// never by a bare syntactic match. A construction behind an unsatisfiable guard
/// is a dead contract member (Failed); a satisfiable one is Verified (symbolic);
/// a witnessed one is Verified without the solver. These pin the issue's exact
/// over-claim scenario (#459) red-first.
/// </summary>
public class RejectionProducibilityTests
{
    private static VerificationResult SingleRejectVc(string source, IReadOnlySet<string>? witnesses = null)
    {
        var module = TrulicParser.Parse(source);
        var output = ModuleVcGenerator.Run(
            new[] { module }, new[] { "test.trulic" }, witnessedVariants: witnesses);
        return output.Results.Single(r => r.Claim == ModuleVcClaim.RejectionCompleteness);
    }

    // ----------------------------------------------------------------------
    // The headline: a construction behind a never-true guard is unproducible,
    // so the VC is Failed (dead contract member), not the old syntactic Verified.
    // ----------------------------------------------------------------------

    [Fact]
    public void RejectUnderUnsatisfiableGuard_IsFailed_NotVerified()
    {
        var vc = SingleRejectVc(@"
module Test.Rej

error E { Bad }

pure F(x: Integer): Integer
  rejects E
{
  if (x > x) {
    reject E.Bad;
  }
  return x;
}
");
        Assert.Equal(VerificationState.Failed, vc.State);
        Assert.Equal(VerificationFailureReason.RejectionVariantDead, vc.Reason);
        Assert.Contains("Bad", vc.Message);
        Assert.Contains("dead contract member", vc.Message);
        Assert.Equal(VcTier.Fast, vc.Tier);
    }

    [Fact]
    public void AlwaysTrueCheck_NeverFires_IsFailed()
    {
        // `check v == v rejects E.Bad` fires only when `v == v` is false — never.
        // The negation `v != v` is UNSAT, so E.Bad is a dead contract member.
        var vc = SingleRejectVc(@"
module Test.Rej

error E { Bad }

pure F(v: Integer): Integer
  rejects E
  check v == v rejects E.Bad
{
  return v;
}
");
        Assert.Equal(VerificationState.Failed, vc.State);
        Assert.Equal(VerificationFailureReason.RejectionVariantDead, vc.Reason);
    }

    // ----------------------------------------------------------------------
    // A satisfiable guard is producible — Verified, but via the symbolic tier
    // (reason distinguishes it from a syntactic guess).
    // ----------------------------------------------------------------------

    [Fact]
    public void SatisfiableCheckGuard_IsVerifiedSymbolic()
    {
        var vc = SingleRejectVc(@"
module Test.Rej

error E { ZeroDivisor }

pure SafeDiv(a: Integer, b: Integer): Integer
  rejects E
  check b != 0 rejects E.ZeroDivisor
{
  return a;
}
");
        Assert.Equal(VerificationState.Verified, vc.State);
        Assert.Null(vc.Reason);
        Assert.Contains("symbolic", vc.Message);
        Assert.Equal(VcTier.Fast, vc.Tier);
    }

    [Fact]
    public void ReachableRejectUnderSatisfiableGuard_IsVerified()
    {
        var vc = SingleRejectVc(@"
module Test.Rej

error E { Bad }

pure F(x: Integer): Integer
  rejects E
{
  if (x < 0) {
    reject E.Bad;
  }
  return x;
}
");
        Assert.Equal(VerificationState.Verified, vc.State);
        Assert.Contains("symbolic", vc.Message);
    }

    // ----------------------------------------------------------------------
    // A guard the encoder cannot translate, with no satisfiable sibling site,
    // is Refused (undecided) — never silently Verified.
    // ----------------------------------------------------------------------

    [Fact]
    public void UnencodableGuard_IsRefused()
    {
        // `v / 2 == 0` uses Decimal division the expression encoder declines, so
        // producibility is undecided → Refused with the recorded reason.
        var vc = SingleRejectVc(@"
module Test.Rej

error E { Bad }

pure F(v: Integer): Integer
  rejects E
  check v / 2 == 0 rejects E.Bad
{
  return v;
}
");
        Assert.Equal(VerificationState.Refused, vc.State);
        Assert.Equal(VerificationFailureReason.RejectionProducibilityUnknown, vc.Reason);
    }

    // ----------------------------------------------------------------------
    // Witness-first: a passing verify row that executes the kind short-circuits
    // to Verified without the solver (reason `witness`).
    // ----------------------------------------------------------------------

    [Fact]
    public void WitnessedVariant_IsVerifiedByWitness_NoSolver()
    {
        var witnesses = new HashSet<string> { "Test.Rej.F::E.Bad" };
        var vc = SingleRejectVc(@"
module Test.Rej

error E { Bad }

pure F(v: Integer): Integer
  rejects E
  check v > 0 rejects E.Bad
{
  return v;
}
", witnesses);
        Assert.Equal(VerificationState.Verified, vc.State);
        Assert.Contains("witness", vc.Message);
        Assert.Equal(VcTier.Instant, vc.Tier);
    }

    [Fact]
    public void NoConstructionSite_StaysFailed_ViaSyntacticPrePass()
    {
        // The always-sound Failed direction: a variant never constructed is dead
        // without touching the solver (Instant tier). Two variants here: Bad
        // (symbolic-live) and Unused (dead, no site).
        var module = TrulicParser.Parse(@"
module Test.Rej

error E { Bad, Unused }

pure F(b: Integer): Integer
  rejects E
  check b != 0 rejects E.Bad
{
  return b;
}
");
        var all = ModuleVcGenerator.Run(new[] { module }, new[] { "t.trulic" })
            .Results.Where(r => r.Claim == ModuleVcClaim.RejectionCompleteness).ToList();
        var unused = all.Single(r => r.EntryName.Contains("Unused", System.StringComparison.Ordinal));
        Assert.Equal(VerificationState.Failed, unused.State);
        Assert.Equal(VcTier.Instant, unused.Tier);
        Assert.Contains("no construction site", unused.Message);
    }
}
