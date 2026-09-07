using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// #499 — proof/conjecture discharge must assume the enclosing function's
/// (and any inlined callee's) <c>check … rejects</c> preconditions. Ignoring
/// a precondition enlarges the quantified domain to inputs the function
/// rejects, producing a spurious <c>Failed</c> with an impossible
/// counter-example — which is then cached as a stable verdict.
///
/// <para>#979 is the other direction of the same rule: a callee's `check` is a
/// fact about the arguments the callee accepts, so a call reached only under a
/// branch carries it only there. The tier assumes <c>guard ⇒ check</c>, where
/// the guard is the condition that reaches the call.</para>
/// </summary>
public class FunctionCheckAssumptionTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ProofBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ProofBlocks[0], fn, module);
    }

    /// <summary>
    /// <see cref="Discharge"/> with the semantic analyser run first, asserting
    /// the fixture is a program `compile check` accepts. A parse-only helper
    /// will happily discharge a proof the pipeline never reaches, and an
    /// assertion over such a fixture pins nothing production can produce
    /// (AGENTS.md). Every fixture this suite adds goes through here.
    /// </summary>
    private static ProofDischargeEngine.Result DischargeAnalysed(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze(new[] { module });
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ProofBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ProofBlocks[0], fn, module);
    }

    private static ConjectureSampler.Result Sample(string source, ulong seed = 0xC0FFEE)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ConjectureBlocks.Count > 0);
        return ConjectureSampler.Sample(fn.ConjectureBlocks[0], fn, module, seed, caseCount: 50);
    }

    // ----------------------------------------------------------------------
    // Proof tier — the exact #499 `Decrement` scenario.
    // ----------------------------------------------------------------------

    [Fact]
    public void Proof_AssumesEnclosingFunctionCheck_Decrement_Verifies()
    {
        // `Decrement` only returns for `n >= 10`, so `Decrement(n) >= 5` holds
        // for every value the function actually produces. Without assuming the
        // check, the encoder quantifies over all ℤ and reports Failed with the
        // impossible counter-example n = 0.
        var r = Discharge(@"
module T

error RangeError { TooSmall }

pure Decrement(n: Integer): Integer
  rejects RangeError
  check n >= 10 rejects RangeError.TooSmall
  proof ""stays at or above five"" forall (n) {
    (n) >= 5
  }
{
  return n - 5;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Proof_WithoutEnclosingCheck_StillFails()
    {
        // Control: the same body without the precondition genuinely fails at
        // n = 0. Confirms the fix assumes the check rather than blanket-passing.
        var r = Discharge(@"
module T

pure Decrement(n: Integer): Integer
  proof ""stays at or above five"" forall (n) {
    (n) >= 5
  }
{
  return n - 5;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void Proof_CheckAppliesToTupleInputs_NotBindings()
    {
        // The assertion invokes Decrement with the transformed input `n + 10`,
        // so the precondition constrains `n + 10 >= 10` (i.e. n >= 0) — NOT
        // the binding `n >= 10`. Decrement(n + 10) = n + 5, and n = 0 is an
        // accepted input yielding 5 < 15: a genuine counter-example. Assuming
        // the check over the raw binding would shrink the domain to n >= 10
        // and falsely verify the claim.
        var r = Discharge(@"
module T

error RangeError { TooSmall }

pure Decrement(n: Integer): Integer
  rejects RangeError
  check n >= 10 rejects RangeError.TooSmall
  proof ""shifted domain"" forall (n) where n >= 0 {
    (n + 10) >= 15
  }
{
  return n - 5;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void Proof_AssumesInlinedCalleeCheck()
    {
        // `Outer` has no precondition of its own, but its body delegates to
        // `Guarded`, whose `check n >= 10` bounds the input. Inlining the
        // callee must carry its check, or `Outer(n) >= 5` fails at n = 0.
        var r = Discharge(@"
module T

error RangeError { TooSmall }

pure Guarded(n: Integer): Integer
  rejects RangeError
  check n >= 10 rejects RangeError.TooSmall
{
  return n - 5;
}

pure Outer(n: Integer): Integer
  proof ""delegates and stays above five"" forall (n) {
    (n) >= 5
  }
{
  return Guarded(n);
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Proof_FunctionCheckWithRefusedOperator_Refuses()
    {
        // The precondition itself uses a non-exact Decimal `/`, which the
        // encoder cannot assume soundly. The refusal predicate must now walk
        // the check clause and refuse the proof rather than dispatch it with
        // the precondition silently dropped.
        var module = TrulicParser.Parse(@"
module T

error RangeError { Bad }

pure Halved(x: Decimal): Decimal
  rejects RangeError
  check x / 2.0 > 1.0 rejects RangeError.Bad
  proof ""bounded"" forall (x) {
    (x) > 0.0
  }
{
  return x;
}
");
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ProofBlocks.Count > 0);
        var r = ProofDischargeEngine.Discharge(fn.ProofBlocks[0], fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
    }

    [Fact]
    public void Proof_CalleeCheckFromOneRow_DoesNotMaskAnotherRow()
    {
        // Row 1 invokes the body with `n` (callee accepts n >= 10); row 2
        // invokes it with `n + 100` (callee accepts n >= -90). Row 2 is
        // genuinely false at n = 0 — an input its own invocation accepts.
        // A row's callee precondition must scope to that row: assuming row 1's
        // `n >= 10` globally would exclude n = 0 and falsely verify row 2.
        var r = Discharge(@"
module T

error RangeError { TooSmall }

pure Guarded(n: Integer): Integer
  rejects RangeError
  check n >= 10 rejects RangeError.TooSmall
{
  return n;
}

pure F(n: Integer): Integer
  proof ""rows are independent"" forall (n) {
    (n) >= 10
    (n + 100) >= 110
  }
{
  return Guarded(n);
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void Proof_BranchedRowCall_IsAssumedUnderItsGuard_AndStillFails()
    {
        // The ROW, not the body, holds the branch here: `Guarded` is called on
        // one side of the row's `if`, so what holds is `n >= 10 ⇒ n >= 10` — a
        // tautology, which excludes nothing. Assuming the bare `n >= 10` as the
        // row's antecedent excluded every input that takes the other side, and
        // the row states 42 there while `F(0)` is -5. The claim is false, and
        // the encoder must say so.
        var r = DischargeAnalysed(@"
module T

error RangeError { TooSmall }

pure Guarded(n: Integer): Integer
  rejects RangeError
  check n >= 10 rejects RangeError.TooSmall
  verify ""ok"" { (10) == 5 }
  verify ""rej"" { (0) rejects RangeError.TooSmall }
{
  return n - 5;
}

pure F(n: Integer): Integer
  verify ""ok"" { (1) == -4 }
  proof ""false below ten"" forall (n) where n > -1000 && n < 1000 {
    (n) == if (n >= 10) { Guarded(n) } else { 42 }
  }
{
  return n - 5;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void Proof_BranchingRow_DoesNotDisturbItsSiblingRow()
    {
        // Row 1 needs `Guarded`'s `n >= 10`, which the BODY's call carries:
        // without it n = -999 gives -1004 < 5. Row 2 branches and is true
        // either way. A row's antecedent is its own (#499), so whatever row 2's
        // branch does to row 2, row 1 still discharges.
        //
        // `F` propagates `Guarded`'s rejection, so it declares the channel and
        // owes the two rows.
        var r = DischargeAnalysed(@"
module T

error RangeError { TooSmall }

pure Guarded(n: Integer): Integer
  rejects RangeError
  check n >= 10 rejects RangeError.TooSmall
  verify ""ok"" { (10) == 5 }
  verify ""rej"" { (0) rejects RangeError.TooSmall }
{
  return n - 5;
}

pure F(n: Integer): Integer
  rejects RangeError
  verify ""ok"" { (10) == 5 }
  verify ""rej"" { (0) rejects RangeError.TooSmall }
  proof ""rows keep their own assumptions"" forall (n) where n > -1000 && n < 1000 {
    (n) >= 5
    (n) == if (n >= 0) { n - 5 } else { n - 5 }
  }
{
  return Guarded(n);
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Conjecture sampler — same precondition hole.
    // ----------------------------------------------------------------------

    [Fact]
    public void Sampler_AssumesEnclosingFunctionCheck_Decrement_NoCounterExample()
    {
        // The sampler must skip sampled inputs the precondition rejects. Before
        // the fix it reported a counter-example at n = 0 (or any n < 10).
        var r = Sample(@"
module T

error RangeError { TooSmall }

pure Decrement(n: Integer): Integer
  rejects RangeError
  check n >= 10 rejects RangeError.TooSmall
  conjecture ""stays at or above five"" forall (n) {
    (n) >= 5
  }
{
  return n - 5;
}
");
        Assert.NotEqual(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Sampler_AssumesInlinedCalleeCheck()
    {
        var r = Sample(@"
module T

error RangeError { TooSmall }

pure Guarded(n: Integer): Integer
  rejects RangeError
  check n >= 10 rejects RangeError.TooSmall
{
  return n - 5;
}

pure Outer(n: Integer): Integer
  conjecture ""delegates and stays above five"" forall (n) {
    (n) >= 5
  }
{
  return Guarded(n);
}
");
        Assert.NotEqual(ConjectureSampler.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void Sampler_RejectedRow_DoesNotMaskAnotherRow()
    {
        // Mirror of the proof-tier row-independence case: at n = 0 row 1's
        // invocation rejects (Guarded rejects 0) but row 2's invocation is
        // accepted (Guarded(100)) and genuinely fails 100 >= 110. Skipping the
        // whole sample on row 1's rejection would hide row 2's counter-example.
        var r = Sample(@"
module T

error RangeError { TooSmall }

pure Guarded(n: Integer): Integer
  rejects RangeError
  check n >= 10 rejects RangeError.TooSmall
{
  return n;
}

pure F(n: Integer): Integer
  conjecture ""rows are independent"" forall (n) {
    (n) >= 10
    (n + 100) >= 110
  }
{
  return Guarded(n);
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Cache correctness — the spurious `Failed` must never be cached, since a
    // corrected verdict is `Verified`.
    // ----------------------------------------------------------------------

    [Fact]
    public void Dispatcher_CheckedFunction_ReportsVerified_NotCachedFailed()
    {
        var module = TrulicParser.Parse(@"
module T

error RangeError { TooSmall }

pure Decrement(n: Integer): Integer
  rejects RangeError
  check n >= 10 rejects RangeError.TooSmall
  proof ""stays at or above five"" forall (n) {
    (n) >= 5
  }
{
  return n - 5;
}
");
        var output = ProofConjectureDispatcher.Run(
            new[] { module }, new[] { "t.trulic" });
        var proof = output.Results.Single(r =>
            r.EntryName.StartsWith("proof_", System.StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, proof.State);
    }
}
