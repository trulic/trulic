using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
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

    private static VerificationResult RejectVc(string source, string variantName)
    {
        var module = TrulicParser.Parse(source);
        var output = ModuleVcGenerator.Run(new[] { module }, new[] { "test.trulic" });
        return output.Results.Single(r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.EntryName.Contains(variantName, System.StringComparison.Ordinal));
    }

    [Fact]
    public void RejectConstructedInDecisionTable_IsNotFalselyDead()
    {
        // A rejection variant selected inside a decision-table result must not be
        // flagged a dead contract member just because the symbolic walk cannot
        // encode the table's path condition (ADR-0010: unanalysable → Refused /
        // or Verified by witness, never a false Failed).
        var vc = RejectVc(@"
module Test.Rej

error E { Bad, Other }

pure F(n: Integer): Integer
  rejects E
{
  reject table (n) {
    (0) => E.Bad
    (_) => E.Other
  };
}
", "Bad");
        Assert.NotEqual(VerificationState.Failed, vc.State);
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

    [Fact]
    public void UnconditionalBodyReject_IsProducible()
    {
        // A `reject` with no enclosing guard is trivially producible (empty path
        // condition) — Verified without invoking the solver on a guard.
        var vc = SingleRejectVc(@"
module Test.Rej

error E { Bad }

pure F(x: Integer): Integer
  rejects E
{
  reject E.Bad;
}
");
        Assert.Equal(VerificationState.Verified, vc.State);
    }

    [Fact]
    public void CheckOnRefinedAliasParam_AssumesAliasConstraint()
    {
        // The alias constraint `value > 0` is assumed, so producibility of the
        // check-rejected variant is decided over legal inputs: `¬(q > 5)` with
        // `q > 0` is `0 < q <= 5`, which is SAT → Verified.
        var vc = SingleRejectVc(@"
module Test.Rej

type Pos: Integer check value > 0 rejects Inv(Integer)

error E { Bad }

pure F(q: Pos): Integer
  rejects E
  check q > 5 rejects E.Bad
{
  return q;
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
    public void SolverUnknown_Refuses_NeverFalselyDead()
    {
        // A producibility check the solver cannot decide (forced deterministically
        // via a tiny resource limit on a nonlinear guard) must be Unknown, never
        // Dead — ADR-0010: an undecided site is Refused, not a dead contract
        // member. Regression guard: a naive `Check() == SATISFIABLE` collapses
        // UNKNOWN to false and would falsely report Dead here.
        var module = TrulicParser.Parse(@"
module Test.Rej

error E { Bad }

pure F(a: Integer, b: Integer): Integer
  rejects E
  check a * b != 5 rejects E.Bad
{
  return a;
}
");
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var variant = module.Declarations.OfType<ErrorDecl>().Single()
            .Variants.Single(v => v.Name == "Bad");
        var analysis = ModuleAnalysis.Build(module);

        var verdict = RejectionProducibility.Check(
            module, fn, "E", variant, analysis, rlimitForTests: 1);

        Assert.Equal(RejectionProducibility.Verdict.Unknown, verdict);
    }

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

    // ----------------------------------------------------------------------
    // A leading `check false rejects E.Other` fires on every input, so control
    // never reaches the body `reject E.Bad`: Bad is a dead contract member. The
    // body-reject producibility must conjoin the preceding check conditions, or
    // an unconditional body site is falsely reported producible.
    // ----------------------------------------------------------------------

    [Fact]
    public void LeadingCheckMasksBodyReject_IsFailed_NotFalselyProducible()
    {
        var vc = RejectVc(@"
module Test.Rej

error E { Bad, Other }

pure F(x: Integer): Integer
  rejects E
  check false rejects E.Other
{
  reject E.Bad;
}
", "Bad");
        Assert.Equal(VerificationState.Failed, vc.State);
        Assert.Contains("never produced", vc.Message);
    }

    [Fact]
    public void LeadingCheckThatCannotBeEncoded_RefusesRatherThanFalselyProducible()
    {
        // A body `reject E.Bad` is reachable only when the leading check passed.
        // When that check cannot be encoded, reachability is undecidable — the
        // honest verdict is Refused, never a Verified that omits the gate (which
        // would call a possibly-dead member live).
        var vc = RejectVc(@"
module Test.Rej

error E { Bad, Other }

pure F(name: String): Integer
  rejects E
  check name == ""ok"" rejects E.Other
{
  reject E.Bad;
}
", "Bad");
        Assert.NotEqual(VerificationState.Verified, vc.State);
        Assert.NotEqual(VerificationState.Failed, vc.State);
    }

    [Fact]
    public void LeadingSatisfiableCheck_LeavesBodyRejectProducible()
    {
        // Control fidelity in the other direction: when the preceding check CAN
        // pass (x != 0 is satisfiable), the body `reject E.Bad` stays reachable
        // and Bad remains producible (Verified) — the gating must not overshoot
        // into a false Dead.
        var vc = RejectVc(@"
module Test.Rej

error E { Bad, Other }

pure F(x: Integer): Integer
  rejects E
  check x != 0 rejects E.Other
{
  reject E.Bad;
}
", "Bad");
        Assert.Equal(VerificationState.Verified, vc.State);
    }
}
