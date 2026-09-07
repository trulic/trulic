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
/// assumption and stays <c>Verified</c>, so the fix cannot be satisfied by
/// dropping every callee check.</para>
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
    }

    private static VerificationResult Single(VerifyRun run, string entryPrefix) =>
        Assert.Single(run.Results, r => r.EntryName.StartsWith(entryPrefix, StringComparison.Ordinal));

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
