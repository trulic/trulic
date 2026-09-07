using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// A callee's <c>check</c> is a fact about the arguments the callee accepts, so
/// it holds where the call is reached and says nothing about a path the call
/// does not lie on. The encoder read the ENCLOSING function's body to answer
/// that and then applied one answer everywhere, so a call under a proof row's
/// own <c>if</c> put the callee's precondition into the whole row's antecedent
/// and a claim false on the other branch reported <c>Verified</c> (#979).
///
/// <para>The rule this suite pins is <em>guarded assumption</em>: the tier
/// assumes <c>guard ⇒ check</c>, where the guard is the condition that reaches
/// the call — an <c>if</c> condition, its negation on the else side, a
/// <c>&amp;&amp;</c> left operand, a negated <c>||</c> left operand, and their
/// conjunction where they nest. Nothing is dropped, so a true claim is never
/// answered with a counter-example the callee rejects; where the tier cannot
/// state the guard it refuses instead.</para>
///
/// <para>The two tiers answer the same claim, so every fixture here asserts
/// both. The sampler evaluates the branch each sample takes and skips a sample
/// its callee rejects, which is the executable reading of the same rule. Every
/// assertion names the exact state and the exact reason — a row that never ran,
/// or one refused for an unrelated reason, must not read as a pass.</para>
///
/// <para>Both directions are held. Where the guard is a tautology the claim is
/// answered as written (the audit fixture stays <c>Failed</c>); where the guard
/// carries a fact the claim discharges; and a call the row does not gate at all
/// keeps its plain assumption.</para>
/// </summary>
public class ProofRowCalleeCheckPipelineTests : IDisposable
{
    private readonly string _tempDir;

    public ProofRowCalleeCheckPipelineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-row-callee-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// The audit fixture. <c>Inc(0)</c> is 1 and the row states 42, so the claim
    /// is false for every non-positive input in the envelope. The guard that
    /// reaches <c>Guarded</c> is <c>n &gt; 0</c> and its <c>check</c> is
    /// <c>x &gt; 0</c>, so the assumed fact is a tautology and excludes nothing.
    /// The else branch calls nobody, and the claim is false there.
    /// </summary>
    [Fact]
    public void BranchedRowCall_IsAssumedUnderItsGuard_AndBothTiersFail()
    {
        WriteSource("branched.trulic", """
            module Test.BranchedRow

            error RangeError {
              TooSmall
            }

            pure Guarded(x: Integer): Integer
              rejects RangeError
              check x > 0 rejects RangeError.TooSmall
              verify "v" { (1) == 2 }
              verify "r" { (0) rejects RangeError.TooSmall }
            {
              return x + 1;
            }

            pure Inc(n: Integer): Integer
              verify "v" { (1) == 2 }
              proof "false for every n <= 0" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Guarded(n) } else { 42 }
              }
              conjecture "false for every n <= 0 sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Guarded(n) } else { 42 }
              }
            {
              return n + 1;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Single(run, "proof_Inc_");
        var conjecture = Single(run, "conjecture_Inc_");

        Assert.Equal(VerificationState.Failed, proof.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, proof.Reason);
        Assert.Equal(VerificationState.Failed, conjecture.State);
        Assert.Null(conjecture.Reason);
        // The differential itself: one claim, two tiers, one answer.
        Assert.Equal(proof.State, conjecture.State);
    }

    /// <summary>
    /// The other side of the same fixture shape, and the reason a drop is the
    /// wrong remedy. The guard <c>n &gt; 0</c> and the check <c>n &gt;= 10</c>
    /// are different conditions, so <c>n &gt; 0 ⇒ n &gt;= 10</c> excludes 1
    /// through 9 — the inputs on which <c>Guarded</c> rejects and the runtime
    /// never produces a value. The claim is true and must discharge.
    /// </summary>
    [Fact]
    public void GuardedRowCall_DischargesUnderItsGuard_AndBothTiersVerify()
    {
        WriteSource("guarded.trulic", """
            module Test.GuardedRow

            error RangeError {
              TooSmall
            }

            pure Guarded(n: Integer): Integer
              rejects RangeError
              check n >= 10 rejects RangeError.TooSmall
              verify "ok" { (10) == 5 }
              verify "rej" { (0) rejects RangeError.TooSmall }
            {
              return n - 5;
            }

            pure F(n: Integer): Boolean
              verify "ok" { (10) == true }
              proof "the guard carries the check" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Guarded(n) >= 5 } else { true }
              }
              conjecture "the guard carries the check sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Guarded(n) >= 5 } else { true }
              }
            {
              return true;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Single(run, "proof_F_");
        var conjecture = Single(run, "conjecture_F_");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// A row that gates nothing. <c>Guarded(n) - n</c> is 1, so the claim is
    /// <c>Inc(n) &gt; 1</c>, which needs <c>Guarded</c>'s <c>x &gt; 0</c>. The
    /// call carries no guard, so the check is assumed as itself.
    /// </summary>
    [Fact]
    public void UnconditionalRowCall_KeepsTheCalleeCheck_AndBothTiersVerify()
    {
        WriteSource("unconditional.trulic", """
            module Test.UnconditionalRow

            error RangeError {
              TooSmall
            }

            pure Guarded(x: Integer): Integer
              rejects RangeError
              check x > 0 rejects RangeError.TooSmall
              verify "v" { (1) == 2 }
              verify "r" { (0) rejects RangeError.TooSmall }
            {
              return x + 1;
            }

            pure Inc(n: Integer): Integer
              verify "v" { (1) == 2 }
              proof "above the guarded step" forall (n) where n > -1000 && n < 1000 {
                (n) > Guarded(n) - n
              }
              conjecture "above the guarded step sampled" forall (n) where n > -1000 && n < 1000 {
                (n) > Guarded(n) - n
              }
            {
              return n + 1;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Single(run, "proof_Inc_");
        var conjecture = Single(run, "conjecture_Inc_");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// The row branches and the BODY calls the guarded callee. The body's call
    /// carries no guard from the row, so it keeps its plain assumption and the
    /// claim stays proved. Answering <c>Failed</c> here would be #499 in
    /// reverse: a counter-example at n = -999, an input <c>F</c> rejects.
    /// </summary>
    [Fact]
    public void BranchingRow_KeepsTheBodysCalleeCheck_AndBothTiersVerify()
    {
        WriteSource("body.trulic", """
            module Test.BodyDerivedRow

            error RangeError {
              TooSmall
            }

            pure Guarded(n: Integer): Integer
              rejects RangeError
              check n >= 10 rejects RangeError.TooSmall
              verify "ok" { (10) == 5 }
              verify "rej" { (0) rejects RangeError.TooSmall }
            {
              return n - 5;
            }

            pure F(n: Integer): Integer
              rejects RangeError
              verify "ok" { (10) == 5 }
              verify "rej" { (0) rejects RangeError.TooSmall }
              proof "the body still reaches its callee" forall (n) where n > -1000 && n < 1000 {
                (n) >= if (n >= 0) { 5 } else { 5 }
              }
              conjecture "the body still reaches its callee sampled" forall (n) where n > -1000 && n < 1000 {
                (n) >= if (n >= 0) { 5 } else { 5 }
              }
            {
              return Guarded(n);
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Single(run, "proof_F_");
        var conjecture = Single(run, "conjecture_F_");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// `||` short-circuits, so <c>Guarded(n)</c> runs only when
    /// <c>n &lt; 10</c> is false. The guard is that negation, and the callee's
    /// <c>check</c> is the same condition, so the assumed fact is a tautology.
    /// <c>F(0)</c> is false while the right side reads true, so the claim is
    /// false at n = 0 and both tiers say so.
    /// </summary>
    [Fact]
    public void ShortCircuitRowCall_IsAssumedUnderItsOperand_AndBothTiersFail()
    {
        WriteSource("shortcircuit.trulic", """
            module Test.ShortCircuitRow

            error RangeError {
              TooSmall
            }

            pure Guarded(n: Integer): Integer
              rejects RangeError
              check n >= 10 rejects RangeError.TooSmall
              verify "ok" { (10) == 5 }
              verify "rej" { (0) rejects RangeError.TooSmall }
            {
              return n - 5;
            }

            pure F(n: Integer): Boolean
              verify "ok" { (10) == true }
              proof "the right operand carries the guard" forall (n) where n > -1000 && n < 1000 {
                (n) == (n < 10 || Guarded(n) >= 5)
              }
              conjecture "the right operand carries the guard sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == (n < 10 || Guarded(n) >= 5)
              }
            {
              return n >= 10;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Single(run, "proof_F_");
        var conjecture = Single(run, "conjecture_F_");

        Assert.Equal(VerificationState.Failed, proof.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, proof.Reason);
        Assert.Equal(VerificationState.Failed, conjecture.State);
        Assert.Equal(proof.State, conjecture.State);
    }

    /// <summary>
    /// The LEFT operand of <c>&amp;&amp;</c> runs whenever the expression does,
    /// so <c>Guarded</c>'s <c>check</c> is assumed with no guard even though an
    /// unchecked helper sits on the right. Without it the claim is false at
    /// n = 0, so a rule that read "any call on either side" would fail a true
    /// claim about a legal program.
    /// </summary>
    [Fact]
    public void LeftOperandCall_KeepsItsPlainCheck_AndBothTiersVerify()
    {
        WriteSource("leftoperand.trulic", """
            module Test.LeftOperand

            error RangeError {
              TooSmall
            }

            pure Guarded(n: Integer): Integer
              rejects RangeError
              check n >= 10 rejects RangeError.TooSmall
              verify "ok" { (10) == 5 }
              verify "rej" { (0) rejects RangeError.TooSmall }
            {
              return n - 5;
            }

            pure Helper(x: Integer): Integer
              verify "ok" { (3) == 3 }
            {
              return x;
            }

            pure F(n: Integer): Boolean
              verify "ok" { (10) == true }
              proof "the left operand is unconditional" forall (n) where n > -1000 && n < 1000 {
                (n) == (Guarded(n) >= 5 && Helper(n) > 0)
              }
              conjecture "the left operand is unconditional sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == (Guarded(n) >= 5 && Helper(n) > 0)
              }
            {
              return true;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Single(run, "proof_F_");
        var conjecture = Single(run, "conjecture_F_");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// The `where` clause is part of the claim and restricts every row, so a
    /// branch there reproduces the defect one indirection away: <c>Inc(0)</c>
    /// is 1 and the row states more than 1, while the guard that reaches
    /// <c>Guarded</c> is its own <c>check</c> and excludes nothing.
    /// </summary>
    [Fact]
    public void BranchedWhereCall_IsAssumedUnderItsGuard_AndBothTiersFail()
    {
        WriteSource("where.trulic", """
            module Test.BranchedWhere

            error RangeError {
              TooSmall
            }

            pure Guarded(x: Integer): Integer
              rejects RangeError
              check x > 0 rejects RangeError.TooSmall
              verify "v" { (1) == 2 }
              verify "r" { (0) rejects RangeError.TooSmall }
            {
              return x + 1;
            }

            pure Inc(n: Integer): Integer
              verify "v" { (1) == 2 }
              proof "false at zero" forall (n) where n > -1000 && n < 1000 && (if (n > 0) { Guarded(n) } else { 42 }) > 0 {
                (n) > 1
              }
              conjecture "false at zero sampled" forall (n) where n > -1000 && n < 1000 && (if (n > 0) { Guarded(n) } else { 42 }) > 0 {
                (n) > 1
              }
            {
              return n + 1;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Single(run, "proof_Inc_");
        var conjecture = Single(run, "conjecture_Inc_");

        Assert.Equal(VerificationState.Failed, proof.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, proof.Reason);
        Assert.Equal(VerificationState.Failed, conjecture.State);
        Assert.Equal(proof.State, conjecture.State);
    }

    /// <summary>
    /// The idiomatic bounded domain. A `where` clause is assumed true, so every
    /// conjunct of its top-level <c>&amp;&amp;</c> spine was evaluated: the
    /// guard on <c>Guarded(n)</c> is the two bounds, the clause asserts them,
    /// and <c>n &gt; 0</c> follows. The claim is true and must discharge.
    /// </summary>
    [Fact]
    public void CheckedCallInTheWhereSpine_KeepsTheDomain_AndBothTiersVerify()
    {
        WriteSource("wherespine.trulic", """
            module Test.WhereSpine

            error RangeError {
              TooSmall
            }

            pure Guarded(x: Integer): Integer
              rejects RangeError
              check x > 0 rejects RangeError.TooSmall
              verify "v" { (1) == 2 }
              verify "r" { (0) rejects RangeError.TooSmall }
            {
              return x + 1;
            }

            pure F(n: Integer): Integer
              verify "v" { (1) == 1 }
              proof "true on the bounded domain" forall (n) where n > -1000 && n < 1000 && Guarded(n) > 0 {
                (n) > 0
              }
              conjecture "true on the bounded domain sampled" forall (n) where n > -1000 && n < 1000 && Guarded(n) > 0 {
                (n) > 0
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Single(run, "proof_F_");
        var conjecture = Single(run, "conjecture_F_");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// The body branches and the `where` clause holds the checked call. The two
    /// are separate questions: the clause's call is reached whenever the clause
    /// is evaluated, whatever the body does, so the domain keeps
    /// <c>Guarded</c>'s <c>x &gt; 0</c> and the claim discharges. Without it
    /// n = 0 falsifies the row, and the sampler — which skips a sample the
    /// callee rejects — would disagree.
    /// </summary>
    [Fact]
    public void CheckedCallInWhere_UnderABranchingBody_KeepsTheDomain()
    {
        WriteSource("branchingbody.trulic", """
            module Test.BranchingBody

            error RangeError {
              TooSmall
            }

            pure Guarded(x: Integer): Integer
              rejects RangeError
              check x > 0 rejects RangeError.TooSmall
              verify "v" { (1) == 2 }
              verify "r" { (0) rejects RangeError.TooSmall }
            {
              return x + 1;
            }

            pure Abs(n: Integer): Integer
              verify "positive" { (5) == 5 }
              verify "negative" { (0 - 5) == 5 }
              proof "positive on the guarded domain" forall (n) where n > -1000 && n < 1000 && Guarded(n) > 0 {
                (n) > 0
              }
              conjecture "positive on the guarded domain sampled" forall (n) where n > -1000 && n < 1000 && Guarded(n) > 0 {
                (n) > 0
              }
            {
              if (n < 0) {
                return 0 - n;
              } else {
                return n;
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Single(run, "proof_Abs_");
        var conjecture = Single(run, "conjecture_Abs_");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// A `match` arm's condition is a pattern, and this tier writes conditions
    /// as terms. So the guard on a checked call inside an arm cannot be stated,
    /// and the claim is <c>Refused</c> with the construct and the callee named
    /// — never assumed on a path it may not reach, and never answered with a
    /// counter-example the callee rejects.
    /// </summary>
    [Fact]
    public void CheckedCallUnderAMatchArm_IsRefused()
    {
        WriteSource("matcharm.trulic", """
            module Test.MatchArm

            error RangeError {
              TooSmall
            }

            pure Guarded(x: Integer): Integer
              rejects RangeError
              check x > 0 rejects RangeError.TooSmall
              verify "v" { (1) == 2 }
              verify "r" { (0) rejects RangeError.TooSmall }
            {
              return x + 1;
            }

            pure Inc(n: Integer): Integer
              verify "v" { (1) == 2 }
              proof "the arm hides the guard" forall (n) where n > -1000 && n < 1000 {
                (n) == match n {
                  5 => Guarded(n)
                  _ => n + 1
                }
              }
            {
              return n + 1;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Single(run, "proof_Inc_");

        Assert.Equal(VerificationState.Refused, proof.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, proof.Reason);
        Assert.StartsWith("`Guarded` carries a `check`", proof.Message, StringComparison.Ordinal);
    }

    private static VerificationResult Single(VerifyRun run, string entryPrefix) =>
        Assert.Single(run.Results, r => r.EntryName.StartsWith(entryPrefix, StringComparison.Ordinal));

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
