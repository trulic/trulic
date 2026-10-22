using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// #458(b) — refined-alias <c>check</c> constraints must be asserted as
/// antecedents wherever a value of the alias type is universally quantified:
/// proof forall bindings and match-exhaustiveness subjects. Without them,
/// <c>forall q: Quantity</c> (where <c>type Quantity: Integer check value &gt; 0</c>)
/// quantifies over all of ℤ and Z3 returns impossible counter-examples like
/// <c>q = -1</c> — a false <c>Failed</c> that is cached.
/// </summary>
public class RefinedAliasConstraintTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
    }

    // ----------------------------------------------------------------------
    // Proof bindings over refined aliases.
    // ----------------------------------------------------------------------

    [Fact]
    public void Proof_OverRefinedAliasBinding_AssumesAliasCheck()
    {
        // `Quantity` excludes non-positive integers, so `q + 1 >= 2` holds for
        // every legal Quantity. Without the constraint the encoder reports
        // Failed with the impossible counter-example q = -1 (or lower).
        var r = Discharge(@"
module T

type Quantity: Integer check value > 0 rejects Inv(Integer)

pure Bump(q: Quantity): Integer
  verify ""bumped quantity is at least two"" forall (q) where q <= 1000000000 {
    (q) >= 2
  }
{
  return q + 1;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Proof_OverUnrefinedAlias_StillFails()
    {
        // Control: a plain alias carries no constraint, so the same claim
        // genuinely fails at n = 0.
        var r = Discharge(@"
module T

type Amount: Integer

pure Bump(q: Amount): Integer
  verify ""bumped amount is at least two"" forall (q) {
    (q) >= 2
  }
{
  return q + 1;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void Proof_OverAliasChain_AssumesInheritedChecks()
    {
        // `Big` refines `Positive` — both constraints apply: value > 0 (base)
        // and value >= 10 (leaf). The claim needs both to close.
        var r = Discharge(@"
module T

type Positive: Integer check value > 0 rejects Inv(Integer)
type Big: Positive check value >= 10 rejects Inv2(Integer)

pure Shrink(b: Big): Integer
  verify ""shrunk stays positive"" forall (b) {
    (b) >= 1
  }
{
  return b - 9;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Proof_OverImportedRefinedAlias_AssumesAliasCheck()
    {
        // The refined alias lives in a sibling module; its constraint must
        // still reach the proof envelope (the cross-module half of #458).
        var lib = TrulicParser.Parse(@"
module Lib

type Quantity: Integer check value > 0 rejects Inv(Integer)
");
        var app = TrulicParser.Parse(@"
module App

import Lib

pure Bump(q: Quantity): Integer
  verify ""bumped quantity is at least two"" forall (q) where q <= 1000000000 {
    (q) >= 2
  }
{
  return q + 1;
}
");
        var output = ProofConjectureDispatcher.Run(
            new[] { lib, app }, new[] { "lib.trulic", "app.trulic" });
        var proof = output.Results.Single(r =>
            r.EntryName.StartsWith("forall_", System.StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, proof.State);
    }

    // ----------------------------------------------------------------------
    // Conjecture sampler — the same constraint hole in the sampling envelope.
    // ----------------------------------------------------------------------

    [Fact]
    public void Sampler_OverRefinedAliasBinding_SkipsExcludedValues()
    {
        // The sampler draws from the base sort (Integer), so without the
        // alias constraint the boundary values 0 and -1 produce impossible
        // counter-examples the type excludes.
        var module = TrulicParser.Parse(@"
module T

type Quantity: Integer check value > 0 rejects Inv(Integer)

pure Bump(q: Quantity): Integer
  verify ""bumped quantity is at least two"" forall (q) where q <= 1000000000 {
    (q) >= 2
  }
{
  return q + 1;
}
");
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        var r = ConjectureSampler.Sample(fn.ForallBlocks[0], fn, module, seed: 0xC0FFEE, caseCount: 50);
        Assert.NotEqual(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Sampler_OverUnrefinedAlias_StillFindsCounterExample()
    {
        // Control: an unconstrained alias must keep failing at q = 0 — the
        // constraint filter must not blanket-verify.
        var module = TrulicParser.Parse(@"
module T

type Amount: Integer

pure Bump(q: Amount): Integer
  verify ""bumped amount is at least two"" forall (q) {
    (q) >= 2
  }
{
  return q + 1;
}
");
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        var r = ConjectureSampler.Sample(fn.ForallBlocks[0], fn, module, seed: 0xC0FFEE, caseCount: 50);
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Match-exhaustiveness subjects typed by refined aliases.
    // ----------------------------------------------------------------------

    [Fact]
    public void MatchExhaustiveness_RefinedSubject_ExcludedInputsNotUncovered()
    {
        // Guards cover every positive integer; the "uncovered" n <= 0 inputs
        // are excluded by the subject's type. Reporting them as uncovered is
        // the false-Failed half of #458(b).
        var output = ModuleVcGenerator.Run(new[] { TrulicParser.Parse(@"
module Test.Match

type PositiveInt: Integer check value > 0 rejects Inv(Integer)

pure Size(n: PositiveInt): Integer {
  return match n {
    _ when n == 1 => 0,
    _ when n > 1 => 1,
  };
}
") }, new[] { "test.trulic" });
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Verified, matchVc.State);
    }

    [Fact]
    public void MatchExhaustiveness_RefinedSubject_GenuineGapStillFails()
    {
        // Control: n == 5 is a legal PositiveInt no guard covers — the VC
        // must still fail, proving the constraint didn't blanket-verify.
        var output = ModuleVcGenerator.Run(new[] { TrulicParser.Parse(@"
module Test.Match

type PositiveInt: Integer check value > 0 rejects Inv(Integer)

pure Size(n: PositiveInt): Integer {
  return match n {
    _ when n < 5 => 0,
    _ when n > 5 => 1,
  };
}
") }, new[] { "test.trulic" });
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    // ----------------------------------------------------------------------
    // #458(a) regression pins — cross-module context for module VCs. The
    // machinery landed with the dispatcher-cache fix; these pin the exact
    // scenario from the issue so it cannot regress.
    // ----------------------------------------------------------------------

    [Fact]
    public void CheckSatisfiability_ImportedUninhabitableAliasField_Fails()
    {
        // Module A's `Impossible` admits no value; module B's shape embeds it,
        // so no valid S exists — vc.check.S must be Failed, not Verified.
        var libA = TrulicParser.Parse(@"
module A

type Impossible: Integer check value > 0 && value < 0 rejects Inv(Integer)
");
        var libB = TrulicParser.Parse(@"
module B

import A

shape S {
  X: Impossible
  Qty: Integer

  check Qty > 0 rejects BadS(""qty"")
}
");
        var output = ModuleVcGenerator.Run(
            new[] { libA, libB }, new[] { "a.trulic", "b.trulic" });
        var checkVc = output.Results.Single(r =>
            r.Claim == ModuleVcClaim.CheckSatisfiability && r.TargetFunction == "B.S");
        Assert.Equal(VerificationState.Failed, checkVc.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, checkVc.Reason);
    }

    [Fact]
    public void CheckSatisfiability_ImportedSatisfiableAliasField_Verifies_NotRefused()
    {
        // The satisfiable converse: an imported refined alias must resolve to
        // its base sort instead of degrading to an uninterpreted sort and
        // spuriously refusing.
        var lib = TrulicParser.Parse(@"
module Lib

type PositiveInt: Integer check value > 0 rejects Inv(Integer)
");
        var app = TrulicParser.Parse(@"
module App

import Lib

shape Basket {
  Quantity: PositiveInt

  check Quantity < 100 rejects TooBig(""qty"")
}
");
        var output = ModuleVcGenerator.Run(
            new[] { lib, app }, new[] { "lib.trulic", "app.trulic" });
        var checkVc = output.Results.Single(r =>
            r.Claim == ModuleVcClaim.CheckSatisfiability && r.TargetFunction == "App.Basket");
        Assert.Equal(VerificationState.Verified, checkVc.State);
    }

    // ----------------------------------------------------------------------
    // #1246 (ADR-0038): a narrower range is a `check` clause on an `Integer`
    // alias, and the proof reads it. `WireId` is the reference's example.
    // ----------------------------------------------------------------------

    private const string WireId = @"
module T

type WireId: Integer
  check value >= 0 && value <= 2147483647 rejects WireIdOutOfRange(""a wire id is 32 bits"")
";

    [Theory]
    [InlineData("2147483647", ProofDischargeEngine.Outcome.Verified)]
    [InlineData("2147483646", ProofDischargeEngine.Outcome.Failed)]
    public void AWireIdsBound_IsTheCheckClause_AndTheProofReadsIt(
        string ceiling, ProofDischargeEngine.Outcome expected)
    {
        var r = Discharge(WireId + $@"
pure Echo(id: WireId): Integer
  verify ""a wire id fits 32 bits"" forall (id) {{
    (id) <= {ceiling}
  }}
{{
  return id;
}}
");
        Assert.Equal(expected, r.Outcome);
    }

    [Fact]
    public void ASuccessorOfAWireId_IsDefectFree_BecauseTheCheckBoundsIt()
    {
        // Over a bare `Integer` the same `id + 1` is Refused for a reachable
        // overflow (SmtDefectFreedomTests); the alias's bound closes it.
        var r = Discharge(WireId + @"
pure Next(id: WireId): Integer
  verify ""the next id is positive"" forall (id) {
    (id) >= 1
  }
{
  return id + 1;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }
}
