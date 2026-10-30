using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A landing whose every input is bounded is answered, not canceled (#751;
/// Fable recheck of 3c07532b, probe l6e). <c>a + 1</c> into an alias of
/// <c>0..9</c> asks Z3 for an <c>a</c> in the 64-bit range whose successor
/// fails the check: a pure linear integer query with every variable
/// bounded, which Z3's default <c>QF_LIA</c> strategy reads on its bounded
/// path, and that path spent the whole resource limit and came back
/// canceled, so the landing was unproven with no counterexample. The SMT
/// core answers it in a few hundred steps.
/// </summary>
public class LandingSolverFallbackTests
{
    private const string Module = """
        module Gate.Bounded

        union Err {
          Range
        }

        type Small: Integer
          check value >= 0 && value < 10 rejects Err.Range

        pure Bump(a: Integer): Small
          verify "v" { (1) == 2 }
        {
          let s: Small = a + 1;
          return s;
        }
        """;

    [Fact]
    public void ALandingOverBoundedIntegers_HasACounterexample_NotACanceledSearch()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-landing-fallback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        VerifyRun run;
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Bounded.trulic"), Module);
            run = VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }

        var landing = Assert.Single(run.Results, r => r.Claim == ModuleVcClaim.AliasLanding);
        Assert.True(landing.State == VerificationState.Failed, $"{landing.State}: {landing.Message}");
        Assert.StartsWith("`a + 1` may not be a valid Small: Z3 found that for a = ", landing.Message, StringComparison.Ordinal);
        var unproven = Assert.Single(run.Diagnostics, d => d.Code == "TRULIC3020");
        Assert.DoesNotContain("canceled", unproven.Message, StringComparison.Ordinal);
    }
}
