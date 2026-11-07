using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The tier assumes an inlined callee's <c>check</c> under the condition that
/// reaches the call (#979). Reference §6.9.2 owns the rule and its guard table;
/// this suite is the measurement, one fixture per row of that table and one per
/// direction the rule can be got wrong.
///
/// <para>The two tiers answer the same claim, so every fixture asserts both.
/// The sampler evaluates the branch each sample takes and skips a sample its
/// callee rejects, which is the executable reading of the same rule. Every
/// assertion names the exact state and the exact reason — a row that never ran,
/// or one refused for an unrelated reason, must not read as a pass.</para>
///
/// <para>Both directions are held. Where the guard and the <c>check</c> say the
/// same thing the assumed fact is a tautology and the claim is answered as
/// written; where they differ the guard carries the <c>check</c> into the
/// claim; and a call under no branch keeps its plain assumption.</para>
///
/// <para>Two fixtures are the exception to "both tiers give one answer", and
/// both are pinned rather than glossed: a claim holding a lambda is declined by
/// each tier for its own reason, and a guard collapse that empties the domain
/// leaves the proof vacuously <c>Verified</c> where the sampler has nothing to
/// sample.</para>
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
              verify "false for every n <= 0" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Guarded(n) } else { 42 }
              }
              verify "false for every n <= 0 sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Guarded(n) } else { 42 }
              }
            {
              return n + 1;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_Inc_false_for_every_n____0");
        var conjecture = SamplerTier.Answer(run, "forall_Inc_false_for_every_n____0_sampled");

        Assert.Equal(VerificationState.Failed, proof.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, proof.Reason);
        // The differential itself: one claim, two tiers, one answer.
        Assert.Equal(VerificationState.Failed, conjecture.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, conjecture.Reason);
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
              verify "the guard carries the check" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Guarded(n) >= 5 } else { true }
              }
              verify "the guard carries the check sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Guarded(n) >= 5 } else { true }
              }
            {
              return true;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_F_the_guard_carries_the_check");
        var conjecture = SamplerTier.Answer(run, "forall_F_the_guard_carries_the_check_sampled");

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
              verify "above the guarded step" forall (n) where n > -1000 && n < 1000 {
                (n) > Guarded(n) - n
              }
              verify "above the guarded step sampled" forall (n) where n > -1000 && n < 1000 {
                (n) > Guarded(n) - n
              }
            {
              return n + 1;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_Inc_above_the_guarded_step");
        var conjecture = SamplerTier.Answer(run, "forall_Inc_above_the_guarded_step_sampled");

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
              verify "the body still reaches its callee" forall (n) where n > -1000 && n < 1000 {
                (n) >= if (n >= 0) { 5 } else { 5 }
              }
              verify "the body still reaches its callee sampled" forall (n) where n > -1000 && n < 1000 {
                (n) >= if (n >= 0) { 5 } else { 5 }
              }
            {
              return Guarded(n);
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_F_the_body_still_reaches_its_callee");
        var conjecture = SamplerTier.Answer(run, "forall_F_the_body_still_reaches_its_callee_sampled");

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
              verify "the right operand carries the guard" forall (n) where n > -1000 && n < 1000 {
                (n) == (n < 10 || Guarded(n) >= 5)
              }
              verify "the right operand carries the guard sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == (n < 10 || Guarded(n) >= 5)
              }
            {
              return n >= 10;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_F_the_right_operand_carries_the_guard");
        var conjecture = SamplerTier.Answer(run, "forall_F_the_right_operand_carries_the_guard_sampled");

        Assert.Equal(VerificationState.Failed, proof.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, proof.Reason);
        Assert.Equal(VerificationState.Failed, conjecture.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, conjecture.Reason);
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
              verify "the left operand is unconditional" forall (n) where n > -1000 && n < 1000 {
                (n) == (Guarded(n) >= 5 && Helper(n) > 0)
              }
              verify "the left operand is unconditional sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == (Guarded(n) >= 5 && Helper(n) > 0)
              }
            {
              return true;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_F_the_left_operand_is_unconditional");
        var conjecture = SamplerTier.Answer(run, "forall_F_the_left_operand_is_unconditional_sampled");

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
              verify "false at zero" forall (n) where n > -1000 && n < 1000 && (if (n > 0) { Guarded(n) } else { 42 }) > 0 {
                (n) > 1
              }
              verify "false at zero sampled" forall (n) where n > -1000 && n < 1000 && (if (n > 0) { Guarded(n) } else { 42 }) > 0 {
                (n) > 1
              }
            {
              return n + 1;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_Inc_false_at_zero");
        var conjecture = SamplerTier.Answer(run, "forall_Inc_false_at_zero_sampled");

        Assert.Equal(VerificationState.Failed, proof.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, proof.Reason);
        Assert.Equal(VerificationState.Failed, conjecture.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, conjecture.Reason);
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
              verify "true on the bounded domain" forall (n) where n > -1000 && n < 1000 && Guarded(n) > 0 {
                (n) > 0
              }
              verify "true on the bounded domain sampled" forall (n) where n > -1000 && n < 1000 && Guarded(n) > 0 {
                (n) > 0
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_F_true_on_the_bounded_domain");
        var conjecture = SamplerTier.Answer(run, "forall_F_true_on_the_bounded_domain_sampled");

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
              verify "positive on the guarded domain" forall (n) where n > -1000 && n < 1000 && Guarded(n) > 0 {
                (n) > 0
              }
              verify "positive on the guarded domain sampled" forall (n) where n > -1000 && n < 1000 && Guarded(n) > 0 {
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
        var proof = Entry(run, "forall_Abs_positive_on_the_guarded_domain");
        var conjecture = SamplerTier.Answer(run, "forall_Abs_positive_on_the_guarded_domain_sampled");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// Both tiers read a claim that holds a <c>match</c> over a scalar subject,
    /// and both answer the same.
    /// </summary>
    /// <remarks>
    /// <para>The encoder gained a <c>MatchExpr</c> case (#897), so the arm no
    /// longer hides the callee's guard: the arm's body is encoded under the
    /// arm's own condition, and <c>Guarded</c>'s <c>check x &gt; 0</c> is
    /// assumed under that path (§6.9.2). At <c>n == 5</c> the guard holds and
    /// the claim is true, so the proof discharges.</para>
    /// <para>The sampler's interpreter now reads the same form, so the
    /// conjecture discharges too. Keeping both halves in ONE fixture is what
    /// makes the agreement a measurement: an author who writes the claim twice
    /// gets one answer, and a tier that stopped reading the form would redden
    /// this test rather than a separate one nobody compares.</para>
    /// <para>Where they still differ is the SUBJECT, not the form:
    /// <see cref="ClaimHoldingAUnionMatch_IsReadByTheProofTierAndNotTheSampler"/>
    /// pins that. §6.9.2 named three forms neither tier read, each with its own
    /// fixture: this one,
    /// <see cref="ClaimHoldingADecisionTable_IsReadByNeitherTier"/> and
    /// <see cref="ClaimHoldingALambda_IsReadByNeitherTier"/>. Two remain, and
    /// teaching either tier one of them turns its own fixture red the way this
    /// one turned red twice.</para>
    /// </remarks>
    [Fact]
    public void ClaimHoldingAScalarMatch_IsReadByBothTiers()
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
              verify "the arm hides the guard" forall (n) where n > -1000 && n < 1000 {
                (n) == match n {
                  5 => Guarded(n)
                  _ => n + 1
                }
              }
              verify "the arm hides the guard sampled" forall (n) where n > -1000 && n < 1000 {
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

        var proof = Entry(run, "forall_Inc_the_arm_hides_the_guard");
        var conjecture = SamplerTier.Answer(run, "forall_Inc_the_arm_hides_the_guard_sampled");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// The subject is where the two tiers still part. The encoder reads a union
    /// subject; the sampler cannot draw a union value, so it never runs the
    /// interpreter at all.
    /// </summary>
    /// <remarks>
    /// <para>The decline is at the BINDING, not at the match: the sampler
    /// generates Integer, Decimal and Boolean, so a union binding
    /// is refused with the missing generator named
    /// (<c>ConjectureSampler.Decline.BindingDomain</c>, reported as
    /// <c>DischargeDeferred</c>). Naming the binding rather than the form is
    /// what says which WORK closes it — a generator, not a wider interpreter —
    /// and #279 holds that work.</para>
    /// <para>So the disagreement this fixture pins is narrower than the one it
    /// replaces. A union subject stops one step earlier than a form the
    /// interpreter cannot evaluate, and the message says so.</para>
    /// </remarks>
    [Fact]
    public void ClaimHoldingAUnionMatch_IsReadByTheProofTierAndNotTheSampler()
    {
        WriteSource("unionmatcharm.trulic", """
            module Test.UnionMatchArm

            union Colour {
              Red
              Green
            }

            pure Rank(c: Colour): Integer
              verify "red" { (Colour.Red) == 1 }
              verify "green" { (Colour.Green) == 2 }
              verify "the union arms answer" forall (c) {
                (c) == match c {
                  Colour.Red => 1
                  Colour.Green => 2
                }
              }
              verify "the union arms answer sampled" forall (c) {
                (c) == match c {
                  Colour.Red => 1
                  Colour.Green => 2
                }
              }
            {
              return match c {
                Colour.Red => 1
                Colour.Green => 2
              };
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var proof = Entry(run, "forall_Rank_the_union_arms_answer");
        var conjecture = SamplerTier.Answer(run, "forall_Rank_the_union_arms_answer_sampled");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Refused, conjecture.State);
        Assert.Equal(VerificationFailureReason.DischargeDeferred, conjecture.Reason);
        // The BINDING is named, not the match: the work that closes it is a
        // generator for the union's domain.
        Assert.Contains("`Colour`", conjecture.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("`MatchExpr`", conjecture.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The decision-table cell of the same sentence. The encoder has no
    /// <c>TableExpr</c> case and the sampler's interpreter has none, so a claim
    /// holding one is read by neither tier.
    /// </summary>
    [Fact]
    public void ClaimHoldingADecisionTable_IsReadByNeitherTier()
    {
        WriteSource("tablerow.trulic", """
            module Test.TableRow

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
              verify "the row hides the guard" forall (n) where n > -1000 && n < 1000 {
                (n) == table (n) {
                  (> 100) => 101
                  (_)     => Guarded(n)
                }
              }
              verify "the row hides the guard sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == table (n) {
                  (> 100) => 101
                  (_)     => Guarded(n)
                }
              }
            {
              return n + 1;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var proof = Entry(run, "forall_Inc_the_row_hides_the_guard");
        var conjecture = SamplerTier.Answer(run, "forall_Inc_the_row_hides_the_guard_sampled");

        Assert.Equal(VerificationState.Unverified, proof.State);
        Assert.Equal(VerificationFailureReason.EncoderError, proof.Reason);
        Assert.Contains("`TableExpr` is not encoded", proof.Message, StringComparison.Ordinal);
        Assert.Equal(VerificationState.Unverified, conjecture.State);
        Assert.Equal(VerificationFailureReason.DischargeDeferred, conjecture.Reason);
        Assert.Contains("`TableExpr`", conjecture.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The lambda cell, and the one place the two tiers decline for different
    /// reasons: the encoder has no case for the member call that takes the
    /// lambda, while the sampler stops one step earlier, on a <c>List</c>
    /// binding it cannot generate. Both decline, and the proof's decline is
    /// still the error that fails the build. §6.9.2 says so rather than
    /// promising TRULIC3007 from both tiers.
    /// </summary>
    [Fact]
    public void ClaimHoldingALambda_IsReadByNeitherTier()
    {
        WriteSource("lambda.trulic", """
            module Test.LambdaClaim

            pure AllAbove(xs: List<Integer>, n: Integer): Boolean
              verify "v" { ([1, 2], 0) == true }
              verify "the lambda is not read" forall (xs, n) {
                (xs, n) == xs.all(x => x > n)
              }
              verify "the lambda is not read sampled" forall (xs, n) {
                (xs, n) == xs.all(x => x > n)
              }
            {
              return xs.all(x => x > n);
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var proof = Entry(run, "forall_AllAbove_the_lambda_is_not_read");
        var conjecture = SamplerTier.Answer(run, "forall_AllAbove_the_lambda_is_not_read_sampled");

        Assert.Equal(VerificationState.Unverified, proof.State);
        Assert.Equal(VerificationFailureReason.EncoderError, proof.Reason);
        Assert.Contains("member call `all` is not encoded", proof.Message, StringComparison.Ordinal);
        Assert.Equal(VerificationState.Refused, conjecture.State);
        // The sampler declined because no generator exists for a `List` binding, which is a discharge that did
        // not happen rather than a construct the tier could not state (#897).
        Assert.Equal(VerificationFailureReason.DischargeDeferred, conjecture.Reason);
        Assert.Contains("no generator exists yet", conjecture.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The `else` row of the guard table. The call sits in the else branch, so
    /// the guard is the negated condition: <c>n &gt;= 1 ⇒ n &gt;= 10</c>
    /// excludes 1 through 9, and the claim holds on what is left.
    /// </summary>
    [Fact]
    public void ElseBranchCall_IsAssumedUnderTheNegatedGuard_AndBothTiersVerify()
    {
        WriteSource("elsebranch.trulic", """
            module Test.ElseBranch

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
              verify "the else branch carries the negated guard" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n < 1) { true } else { Guarded(n) >= 5 }
              }
              verify "the else branch carries the negated guard sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n < 1) { true } else { Guarded(n) >= 5 }
              }
            {
              return true;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_F_the_else_branch_carries_the_negated_guard");
        var conjecture = SamplerTier.Answer(run, "forall_F_the_else_branch_carries_the_negated_guard_sampled");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// The `else` row again, where the callee's <c>check</c> contradicts the
    /// branch that reaches it. The guard is <c>n &lt;= 0</c> and the check is
    /// <c>n &gt; 0</c>, so <c>n &lt;= 0 ⇒ n &gt; 0</c> collapses to
    /// <c>n &gt; 0</c>: the else side is where the callee rejects and the
    /// function has no value, so the domain is the then side and the claim
    /// holds there. This is the fixture that bites if the guard is pushed
    /// un-negated — the domain is then unrestricted and n = -10 falsifies the
    /// row through the else branch.
    /// </summary>
    [Fact]
    public void ElseBranchCall_WhoseCheckContradictsTheGuard_RestrictsTheDomain()
    {
        WriteSource("elsecontra.trulic", """
            module Test.ElseContradiction

            error RangeError {
              TooSmall
            }

            pure Guarded(n: Integer): Integer
              rejects RangeError
              check n > 0 rejects RangeError.TooSmall
              verify "ok" { (1) == 2 }
              verify "rej" { (0) rejects RangeError.TooSmall }
            {
              return n + 1;
            }

            pure F(n: Integer): Integer
              verify "ok" { (1) == 7 }
              verify "the then side is all there is" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { 7 } else { Guarded(n) }
              }
              verify "the then side is all there is sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { 7 } else { Guarded(n) }
              }
            {
              return 7;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_F_the_then_side_is_all_there_is");
        var conjecture = SamplerTier.Answer(run, "forall_F_the_then_side_is_all_there_is_sampled");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// The collapse above restricts a domain; it does not bless what is inside
    /// it. Same shape, with the then side false: the domain is still
    /// <c>n &gt; 0</c>, and the row is false on every input in it.
    /// </summary>
    [Fact]
    public void ElseBranchCall_DoesNotBlessAFalseThenSide_AndBothTiersFail()
    {
        WriteSource("elsefalse.trulic", """
            module Test.ElseFalseThen

            error RangeError {
              TooSmall
            }

            pure Guarded(n: Integer): Integer
              rejects RangeError
              check n > 0 rejects RangeError.TooSmall
              verify "ok" { (1) == 2 }
              verify "rej" { (0) rejects RangeError.TooSmall }
            {
              return n + 1;
            }

            pure F(n: Integer): Integer
              verify "ok" { (1) == 7 }
              verify "the then side is false" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { 42 } else { Guarded(n) }
              }
              verify "the then side is false sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { 42 } else { Guarded(n) }
              }
            {
              return 7;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_F_the_then_side_is_false");
        var conjecture = SamplerTier.Answer(run, "forall_F_the_then_side_is_false_sampled");

        Assert.Equal(VerificationState.Failed, proof.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, proof.Reason);
        Assert.Equal(VerificationState.Failed, conjecture.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, conjecture.Reason);
    }

    /// <summary>
    /// The guard rule in a function BODY. A rejecting call cannot be an
    /// operand, so a body reaches a checked callee only as a whole `return`
    /// value — which an `if` statement can still branch. The call in the then
    /// branch carries that branch's condition, and the claim holds because
    /// <c>n &gt;= 10</c> follows from it.
    /// </summary>
    [Fact]
    public void BodyIfBranchCall_IsAssumedUnderItsGuard_AndBothTiersVerify()
    {
        WriteSource("bodyif.trulic", """
            module Test.BodyIf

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
              verify "high" { (10) == 5 }
              verify "low" { (0) == 0 }
              verify "rej" { (5) rejects RangeError.TooSmall }
              verify "the branch condition reaches the call" forall (n) where n > -1000 && n < 1000 {
                (n) >= 0
              }
              verify "the branch condition reaches the call sampled" forall (n) where n > -1000 && n < 1000 {
                (n) >= 0
              }
            {
              if (n >= 5) {
                return Guarded(n);
              } else {
                return 0;
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_F_the_branch_condition_reaches_the_call");
        var conjecture = SamplerTier.Answer(run, "forall_F_the_branch_condition_reaches_the_call_sampled");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// The short-circuit guard reaches a second consumer: ADR-0009's overflow
    /// obligations. <c>x * x</c> runs only when <c>x &lt; 1000</c> holds, so the
    /// product is discharged under that bound instead of over the whole domain,
    /// and the claim is answered rather than refused. No callee `check` is
    /// involved — this is the guard on its own.
    /// </summary>
    [Fact]
    public void ShortCircuitGuard_BoundsTheRightOperandsArithmetic()
    {
        WriteSource("overflow.trulic", """
            module Test.ShortCircuitOverflow

            pure Safe(x: Integer): Boolean
              verify "small" { (2) == true }
              verify "big" { (5000) == false }
              verify "guarded product" forall (x) where x > 0 {
                (x) == (x < 1000 && x * x < 1000000)
              }
              verify "guarded product sampled" forall (x) where x > 0 {
                (x) == (x < 1000 && x * x < 1000000)
              }
            {
              return x < 1000 && x * x < 1000000;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_Safe_guarded_product");
        var conjecture = SamplerTier.Answer(run, "forall_Safe_guarded_product_sampled");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// The <c>||</c> cell of the same consumer, where the guard is the left
    /// operand NEGATED: <c>x * x</c> runs only when <c>x &gt;= 1000</c> is
    /// false, so the product is discharged under <c>x &lt; 1000</c>. A guard
    /// pushed un-negated would bound the product by <c>x &gt;= 1000</c>, which
    /// bounds nothing, and the claim would be refused.
    /// </summary>
    [Fact]
    public void ShortCircuitOrGuard_BoundsTheRightOperandsArithmetic()
    {
        WriteSource("oroverflow.trulic", """
            module Test.OrShortCircuitOverflow

            pure Safe(x: Integer): Boolean
              verify "small" { (2) == true }
              verify "big" { (5000) == true }
              verify "guarded product on the or" forall (x) where x > 0 {
                (x) == (x >= 1000 || x * x < 1000000)
              }
              verify "guarded product on the or sampled" forall (x) where x > 0 {
                (x) == (x >= 1000 || x * x < 1000000)
              }
            {
              return x >= 1000 || x * x < 1000000;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_Safe_guarded_product_on_the_or");
        var conjecture = SamplerTier.Answer(run, "forall_Safe_guarded_product_on_the_or_sampled");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// The same narrowing, in a function BODY and nowhere else: this claim's
    /// row holds no product at all, so the only <c>&amp;&amp;</c> in the
    /// program is the body's, and it is not an <c>if</c>. The guard reaches the
    /// obligation there too. Without it the product is discharged over the
    /// whole domain and the claim is <c>Refused</c> with TRULIC3016.
    /// </summary>
    [Fact]
    public void ShortCircuitGuardInABody_BoundsItsArithmetic()
    {
        WriteSource("bodyoverflow.trulic", """
            module Test.BodyShortCircuitOverflow

            pure Safe(x: Integer): Boolean
              verify "small" { (2) == true }
              verify "big" { (5000) == false }
              verify "the row holds no product" forall (x) where x > 0 {
                (x) == (x < 1000)
              }
              verify "the row holds no product sampled" forall (x) where x > 0 {
                (x) == (x < 1000)
              }
            {
              return x < 1000 && x * x < 1000000;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Entry(run, "forall_Safe_the_row_holds_no_product");
        var conjecture = SamplerTier.Answer(run, "forall_Safe_the_row_holds_no_product_sampled");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);
    }

    /// <summary>
    /// Where the guard collapse empties the domain the two tiers part company:
    /// every input reaches a callee that rejects it, so the proof's goal is
    /// vacuously true while the sampler evaluates no row at all and declines.
    /// The proof side now has a verdict of its own for it (#1049): the run's
    /// check asks Z3 for an input in the domain, finds none, and reports the
    /// empty domain as the error TRULIC3025.
    /// </summary>
    [Fact]
    public void GuardCollapseThatEmptiesTheDomain_IsVacuous_WithTrulic3025()
    {
        WriteSource("emptydomain.trulic", """
            module Test.EmptyDomain

            error RangeError {
              Bad
            }

            pure Pos(n: Integer): Integer
              rejects RangeError
              check n > 0 rejects RangeError.Bad
              verify "ok" { (1) == 2 }
              verify "rej" { (0) rejects RangeError.Bad }
            {
              return n + 1;
            }

            pure Neg(n: Integer): Integer
              rejects RangeError
              check n <= 0 rejects RangeError.Bad
              verify "ok" { (0) == 1 }
              verify "rej" { (1) rejects RangeError.Bad }
            {
              return n + 1;
            }

            pure F(n: Integer): Integer
              verify "ok" { (1) == 9 }
              verify "both sides reject" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Neg(n) } else { Pos(n) }
              }
              verify "both sides reject sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Neg(n) } else { Pos(n) }
              }
            {
              return 9;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(
            ["TRULIC3025 (27,3)", "TRULIC3025 (30,3)"],
            run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column})"));
        var proof = Entry(run, "forall_F_both_sides_reject");
        var conjecture = SamplerTier.Answer(run, "forall_F_both_sides_reject_sampled");

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);
        Assert.Equal(CrossCheckKind.EmptyDomain, proof.CrossCheck?.Kind);
        Assert.Equal(VerificationState.Refused, conjecture.State);
        // The sampler declined because no sample reached the assertions, which is a discharge that did
        // not happen rather than a construct the tier could not state (#897).
        Assert.Equal(VerificationFailureReason.DischargeDeferred, conjecture.Reason);
        Assert.Contains("no assertions were evaluated", conjecture.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A refined alias whose own <c>check</c> can overflow states a DOMAIN, and
    /// the domain excludes the inputs it cannot be evaluated on. Both tiers
    /// answer for the same claim over the same domain, and the row runs.
    ///
    /// <para>The claim is FALSE inside the excluded band, so a tier that keeps
    /// the band reddens here rather than passing quietly: over <c>Integer</c>,
    /// <c>n * n</c> leaves the range past about <c>3 × 10⁹</c> and the row
    /// states <c>n &lt; 10¹⁰</c>. Over <c>Decimal</c> the check's own
    /// arithmetic can need more digits than a <c>Decimal</c> holds, which the
    /// host rounds and a check the proof assumes cannot state, so the proof
    /// refuses there; <c>ConjectureSamplerTests</c> pins that row (#751).</para>
    ///
    /// <para>The check's arithmetic is the alias's own, so it is an antecedent
    /// in one of the positions language reference §6.9.3 names; the
    /// <c>where</c> clause is another, measured over both tiers in
    /// <c>ConjectureSamplerTests</c>. A callee's <c>check</c> is none of them:
    /// it guards what the callee's body evaluates AFTER it, and the fixtures
    /// above hold that line.</para>
    /// </summary>
    [Theory]
    [InlineData("Integer", "value * value >= 0", "10000000000", "2")]
    public void AnAliasCheckThatCannotBeEvaluated_ExcludesTheInput_AndBothTiersAgree(
        string baseType, string check, string bound, string row)
    {
        WriteSource("aliasdomain.trulic", $$"""
            module Test.AliasDomain

            error BigError {
              OutOfRange
            }

            type Big: {{baseType}}
              check {{check}} rejects BigError.OutOfRange
              verify "check evaluates" { ({{row}}) == {{row}} }

            pure Id(n: Big): {{baseType}}
              verify "concrete" { ({{row}}) == {{row}} }
              verify "bounded" forall (n) {
                (n) < {{bound}}
              }
              verify "bounded sampled" forall (n) {
                (n) < {{bound}}
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(new[] { "TRULIC3022" }, run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));

        var proof = Entry(run, "forall_Id_bounded");
        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.Reason);

        var conjecture = SamplerTier.Answer(run, "forall_Id_bounded_sampled");
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.Null(conjecture.Reason);

        var concrete = Single(run, "Id_concrete");
        Assert.Equal(VerificationState.Verified, concrete.State);
        Assert.Null(concrete.Reason);
    }

    /// <summary>
    /// A term the antecedent SHARES with the body is ONE term, so the domain
    /// rule reaches the body's copy too — and that is the rule rather than a
    /// leak: an input the antecedent raises on is outside the claim's domain,
    /// so the body is never asked about it.
    ///
    /// <para>The alias's own <c>value + value</c> and the body's <c>n + n</c>
    /// are the same Z3 term, so the assumption the antecedent states discharges
    /// the obligation the body records. Both tiers answer <c>Verified</c>, and
    /// the row runs.</para>
    ///
    /// <para>The CONTROL is the discriminator: a body whose sum the
    /// antecedent does not name keeps its obligation, so the proof tier
    /// declines <c>n + n + n + n</c>. Without it this fixture would pass on a
    /// change that silenced every obligation the antecedent's position could
    /// reach.</para>
    ///
    /// <para>The control's sampler row is asserted exactly as measured, so a
    /// change that moves it is seen. The fixture used squares once, then
    /// <c>Decimal</c> sums; both can need more digits than a <c>Decimal</c>
    /// holds, and such a claim is refused for precision whatever the
    /// antecedent assumes (#751), so the fixture is over <c>Integer</c>, whose
    /// overflow obligation is the one the shared term discharges.</para>
    /// </summary>
    [Fact]
    public void ATermTheAntecedentShares_IsOneTerm_AndTheBodysCopyIsAssumedToo()
    {
        WriteSource("sharedterm.trulic", """
            module Test.SharedTerm

            error BigError {
              OutOfRange
            }

            type Big: Integer
              check value + value >= value rejects BigError.OutOfRange
              verify "check domain" {
                (-1) rejects BigError.OutOfRange
                (0) == 0
              }

            pure Square(n: Big): Integer
              verify "concrete" { (2) == 4 }
              verify "a square is never negative" forall (n) {
                (n) >= 0
              }
              verify "a square is never negative, sampled" forall (n) {
                (n) >= 0
              }
            {
              return n + n;
            }

            pure Fourth(n: Big): Integer
              verify "concrete" { (2) == 8 }
              verify "a fourth power is never negative" forall (n) {
                (n) >= 0
              }
              verify "a fourth power is never negative, sampled" forall (n) {
                (n) >= 0
              }
            {
              return n + n + n + n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        // The shared term: both tiers answer the claim.
        var provedShared = Entry(run, "forall_Square_a_square_is_never_negative");
        Assert.Equal(VerificationState.Verified, provedShared.State);
        Assert.Null(provedShared.Reason);

        var sampledShared = SamplerTier.Answer(run, "forall_Square_a_square_is_never_negative__sampled");
        Assert.Equal(VerificationState.Verified, sampledShared.State);
        Assert.Null(sampledShared.Reason);

        Assert.Equal(VerificationState.Verified, Single(run, "Square_concrete").State);

        // The control: a product the antecedent does not name keeps its
        // obligation, so Z3 refuses it. The pipeline then samples the claim
        // (#922): the row is sampled, never proven, and keeps Z3's reason.
        var provedUnshared = Entry(run, "forall_Fourth_a_fourth_power_is_never_negative");
        Assert.Equal(VerificationState.Verified, provedUnshared.State);
        Assert.NotNull(provedUnshared.SampledCases);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, provedUnshared.Reason);

        // The sampler answers Verified, because the alias's own band leaves it
        // nothing large enough to draw — the draw-reach limit, not the domain
        // rule. Asserted exactly, so a change that moves it is seen.
        var sampledUnshared = SamplerTier.Answer(run, "forall_Fourth_a_fourth_power_is_never_negative__sampled");
        Assert.Equal(VerificationState.Verified, sampledUnshared.State);
    }

    private static VerificationResult Single(VerifyRun run, string entryPrefix) =>
        Assert.Single(run.Results, r => r.EntryName.StartsWith(entryPrefix, StringComparison.Ordinal));

    /// <summary>The pipeline's row for one forall claim, by its exact name:
    /// Z3's answer, or the sampler's when Z3 refused.</summary>
    private static VerificationResult Entry(VerifyRun run, string entryName) =>
        Assert.Single(run.Results, r => r.EntryName == entryName);

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
