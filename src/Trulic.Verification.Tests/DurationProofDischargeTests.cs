using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// <c>Duration</c> gained a scalar ABI row in #675 and stays on the
/// UNINTERPRETED sort family with <c>ByValue</c> equality. That split is the
/// deferral #782 owns, and it is the whole point of the deferral: a rule over a
/// window RUNS and is verified by execution, while the same rule cannot be
/// PROVED: the encoder has no arithmetic over an uninterpreted sort, and says
/// so (TRULIC3007).
/// <para>
/// Both halves are asserted, because either alone reads as the wrong story: a
/// decline on its own looks like <c>Duration</c> is unusable, and a passing
/// verify on its own hides that the proof tier declines.
/// </para>
/// </summary>
public class DurationProofDischargeTests : IDisposable
{
    private readonly string _tempDir;

    public DurationProofDischargeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-duration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// The reproducer from #675's fourth comment, with a proof block added.
    /// </summary>
    private const string Source = """
        module Test.Cutoff

        pure Cutoff(now: DateTime, inactivity: Duration): DateTime
          verify "180 days before the reference instant" {
            ("2026-08-01T00:00:00Z", "180.00:00:00") == "2026-02-02T00:00:00Z"
          }
          proof "the cutoff is never after the reference instant" forall (now, inactivity) {
            (now, inactivity) <= now
          }
        {
          return now - inactivity;
        }
        """;

    private VerifyRun Run()
    {
        File.WriteAllText(Path.Combine(_tempDir, "cutoff.trulic"), Source);
        return VerifyRunner.Run(_tempDir);
    }

    [Fact]
    public void TheVerifyRow_Executes_AndPasses()
    {
        var run = Run();
        var dump = Dump(run);

        // The ONLY error is the undischarged proof. If anything else refused,
        // the passing verify row below would be a claim about a different
        // program than the one #782 is about.
        var errors = run.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .ToList();
        Assert.True(errors.SequenceEqual(["TRULIC3007"]),
            "expected exactly the undischarged-proof diagnostic:\n" + dump);

        var verify = Single(run, "180_days");
        Assert.Equal(VerificationState.Verified, verify.State);
    }

    [Fact]
    public void TheProofObligation_DoesNotDischarge()
    {
        var run = Run();
        var proof = Single(run, "the_cutoff_is_never_after");

        // Unverified, not Failed: the encoder declines to STATE the obligation
        // rather than finding a counterexample. #782 owns turning this into
        // Verified, and until it does the decline must stay visible — a Failed
        // here would claim the rule is wrong, which it is not.
        Assert.Equal(VerificationState.Unverified, proof.State);
        Assert.Contains("expected arithmetic operand", proof.Message!, StringComparison.Ordinal);
    }

    [Fact(Skip = "Requires #782: Duration is on the uninterpreted sort family, so the encoder has no arithmetic for `now - inactivity`")]
    public void TheProofObligation_Discharges()
    {
        var run = Run();
        var proof = Single(run, "the_cutoff_is_never_after");
        Assert.Equal(VerificationState.Verified, proof.State);
    }

    private static VerificationResult Single(VerifyRun run, string entryFragment)
    {
        var matches = run.Results
            .Where(r => r.EntryName.Contains(entryFragment, StringComparison.Ordinal))
            .ToList();
        Assert.True(matches.Count == 1,
            $"expected one result whose name carries '{entryFragment}':\n" + Dump(run));
        return matches[0];
    }

    private static string Dump(VerifyRun run) =>
        string.Join("\n",
            run.Diagnostics.Select(d => $"  DIAG {d.Code}: {d.Message}")
                .Concat(run.Results.Select(r =>
                    $"  RES {r.EntryName} claim={r.Claim} = {r.State} ({r.Message})")));
}
