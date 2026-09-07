using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// A callee's <c>check</c> is a fact about the values the callee returns, so
/// the encoder may assume it only where the call is reached. The encoder read
/// the ENCLOSING function's body to answer that, and a proof ROW is not the
/// body: a call under the row's own <c>if</c> is reached on one branch, and its
/// precondition still became the whole row's antecedent, so a claim false on
/// the other branch reported <c>Verified</c>.
///
/// <para>The two tiers answer the same claim, so this suite pins them against
/// each other. The conjecture sampler evaluates the branch it takes and finds
/// the counter-example; a proof that disagrees is the defect, and agreement is
/// the invariant. Every assertion names the exact state and the exact reason —
/// a row that never ran, or one refused for an unrelated reason, must not read
/// as a pass.</para>
///
/// <para>Both directions are held. A row whose call is unconditional keeps the
/// assumption and stays <c>Verified</c>, and so does the enclosing body under a
/// branching row — a row's branch gates what the ROW wrote and nothing else. So
/// the fix cannot be satisfied by dropping every callee check, which would be
/// #499 in reverse: a counter-example the function rejects.</para>
///
/// <para>A branch is not only an <c>if</c>. <c>&amp;&amp;</c> and <c>||</c>
/// short-circuit, and the <c>where</c> clause restricts every row in the block,
/// so each of those carries its own row here.</para>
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
    /// <c>Inc(0)</c> is 1 and the row states 42, so the claim is false for
    /// every non-positive input inside the <c>where</c> envelope. The call to
    /// <c>Guarded</c> sits under the row's own <c>if</c>, so its <c>x &gt; 0</c>
    /// is not the row's antecedent, and both tiers must report the same
    /// counter-example.
    /// </summary>
    [Fact]
    public void BranchedRowCall_LosesTheCalleeCheck_AndBothTiersFail()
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
        // The author is told why the counter-example is not excluded.
        Assert.EndsWith(RowDropClause, proof.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The control for the test above, and the reason a blanket drop of every
    /// callee check does not answer this. <c>Guarded(n) - n</c> is 1, so the
    /// claim is <c>Inc(n) &gt; 1</c>, which needs <c>Guarded</c>'s
    /// <c>x &gt; 0</c>. The call is unconditional, so the row keeps the
    /// assumption and both tiers report the claim proved.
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
        Assert.Equal(proof.State, conjecture.State);
        // Nothing was dropped, so nothing is reported dropped.
        Assert.Null(proof.Message);
    }

    /// <summary>
    /// The row branches and the BODY calls the guarded callee. The row's `if`
    /// says nothing about whether the body reaches `Guarded`, so the body keeps
    /// its assumption and the claim stays proved. Dropping it here would be the
    /// #499 defect in reverse: a counter-example at n = -999, an input `F`
    /// rejects.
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
    /// `||` short-circuits, so `Guarded(n)` runs only when `n &lt; 10` is false.
    /// The row states `F(n) == (n &lt; 10 || Guarded(n) &gt;= 5)`, and `F(0)` is
    /// false while the right side reads true, so the claim is false at n = 0.
    /// A rule that reads `if` and not `||` answers one claim two ways.
    /// </summary>
    [Fact]
    public void ShortCircuitRowCall_LosesTheCalleeCheck_AndBothTiersFail()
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
              proof "the right operand is a branch" forall (n) where n > -1000 && n < 1000 {
                (n) == (n < 10 || Guarded(n) >= 5)
              }
              conjecture "the right operand is a branch sampled" forall (n) where n > -1000 && n < 1000 {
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
    /// The `where` clause is part of the claim, and its callee checks restrict
    /// every row in the block. A branch there reproduces the defect one
    /// indirection away: `Inc(0)` is 1 and the row states more than 1, while
    /// `Guarded`'s `x > 0` excluded n = 0 from the whole domain.
    /// </summary>
    [Fact]
    public void BranchedWhereCall_LosesTheCalleeCheck_AndBothTiersFail()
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

        // The drop is the `where` clause's, not the row's, so the row-scoped
        // clause stays off the message.
        Assert.DoesNotContain(RowDropClause, proof.Message);
    }

    private const string RowDropClause = " (the row's branch drops the callee precondition)";

    private static VerificationResult Single(VerifyRun run, string entryPrefix) =>
        Assert.Single(run.Results, r => r.EntryName.StartsWith(entryPrefix, StringComparison.Ordinal));

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
