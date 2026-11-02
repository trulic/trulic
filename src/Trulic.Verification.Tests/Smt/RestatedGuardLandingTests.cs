using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A guard that restates a check discharges it (#751): under
/// <c>if (xs.all(x =&gt; x &gt; 0))</c> the landing <c>let p: Positives = xs;</c>
/// passes the check of <c>Positives</c> with <c>value</c> read as <c>xs</c>,
/// whatever Z3 reads of <c>all</c>. The guard may be a conjunct, the negated
/// condition after an <c>if</c> that leaves, or the function's own
/// <c>check</c>. A guard that only resembles the check is left to Z3, which
/// does not read <c>any</c> or <c>all</c>, so it stays <c>TRULIC3020</c>.
/// A landing whose every check is restated keeps its <c>AliasLanding</c>
/// result, verified without Z3.
/// </summary>
public class RestatedGuardLandingTests
{
    // The code is spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string Unproven = "TRULIC3020";

    private static readonly Lazy<VerifyRun> SharedRun = new(RunModule);

    private readonly VerifyRun _run = SharedRun.Value;

    private static VerifyRun RunModule()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-restated-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Restate.trulic"), Module);
            return VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private const string Module = """
        module Restate.Probe

        type Positives: List<Integer>
          check value.all(x => x > 0) rejects NotPositive("every item is positive")

        type Short: List<Integer>
          check value.all(x => x > 0) rejects Unsigned("every item is positive")
          check value.Length <= 3 rejects TooLong("at most three items")

        pure Restated(xs: List<Integer>): Integer
          verify "rows" {
            ([1]) == 1
            ([0]) == 0
          }
        {
          if (xs.all(x => x > 0)) {
            let restated: Positives = xs;
            return restated.Length;
          }
          return 0;
        }

        pure Conjunct(xs: List<Integer>): Integer
          verify "rows" {
            ([1]) == 1
            ([]) == 0
          }
        {
          if (xs.Length > 0 && xs.all(x => x > 0)) {
            let conjunct: Positives = xs;
            return conjunct.Length;
          }
          return 0;
        }

        pure AfterExit(xs: List<Integer>): Integer
          verify "rows" {
            ([1]) == 1
            ([0]) == 0
          }
        {
          if (!xs.all(x => x > 0)) {
            return 0;
          }
          let afterExit: Positives = xs;
          return afterExit.Length;
        }

        error ListError {
          Bad
        }

        pure Precondition(xs: List<Integer>): Integer
          rejects ListError.Bad
          check xs.all(x => x > 0) rejects ListError.Bad
          verify "rows" {
            ([1]) == 1
            ([0]) rejects ListError.Bad
          }
        {
          let precondition: Positives = xs;
          return precondition.Length;
        }

        pure Both(xs: List<Integer>): Integer
          verify "rows" {
            ([1]) == 1
            ([0]) == 0
          }
        {
          if (xs.all(x => x > 0) && xs.Length <= 3) {
            let both: Short = xs;
            return both.Length;
          }
          return 0;
        }

        pure Size(p: Positives): Integer
          verify "rows" { ([1]) == 1 }
        {
          return p.Length;
        }

        pure Shadowed(xs: List<Integer>, groups: List<List<Integer>>): Integer
          verify "rows" {
            ([1], [[1]]) == 1
            ([0], []) == 0
          }
        {
          if (xs.all(x => x > 0)) {
            return groups.map(xs => Size(xs)).Length;
          }
          return 0;
        }

        pure ArmShadowed(xs: List<Integer>, other: Option<List<Integer>>): Integer
          verify "rows" {
            ([1], Some([1])) == 1
            ([0], None) == 0
          }
        {
          if (xs.all(x => x > 0)) {
            return match other {
              Some(xs) => Size(xs)
              None => 0
            };
          }
          return 0;
        }

        pure Resembles(xs: List<Integer>): Integer
          verify "rows" {
            ([1]) == 1
            ([0]) == 0
          }
        {
          if (xs.any(x => x > 0)) {
            let resembles: Positives = xs;
            return resembles.Length;
          }
          return 0;
        }
        """;

    private static int LineOf(string text)
    {
        var lines = Module.ReplaceLineEndings("\n").Split('\n');
        return Array.FindIndex(lines, l => l.Contains(text, StringComparison.Ordinal)) + 1;
    }

    [Theory]
    [InlineData("let restated: Positives = xs;")]
    [InlineData("let conjunct: Positives = xs;")]
    [InlineData("let afterExit: Positives = xs;")]
    [InlineData("let precondition: Positives = xs;")]
    [InlineData("let both: Short = xs;")]
    public void AGuardThatRestatesTheCheck_DischargesTheLanding(string landing)
    {
        var line = LineOf(landing);
        Assert.True(line > 0);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == line);
        Assert.DoesNotContain(_run.Results, r => r.Claim == ModuleVcClaim.AliasLanding
            && r.Line == line && r.State != VerificationState.Verified);
        // The landing keeps its VC, answered without Z3.
        Assert.Contains(_run.Results, r => r.Claim == ModuleVcClaim.AliasLanding
            && r.Line == line && r.State == VerificationState.Verified);
    }

    [Theory]
    [InlineData("return groups.map(xs => Size(xs)).Length;")]
    [InlineData("Some(xs) => Size(xs)")]
    public void AGuardOverANameALambdaOrAnArmRebinds_RestatesNothingAboutTheNewName(string landing)
    {
        var line = LineOf(landing);
        Assert.True(line > 0);
        Assert.Contains(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == line);
    }

    [Fact]
    public void AGuardThatOnlyResemblesTheCheck_IsLeftToZ3()
    {
        var line = LineOf("let resembles: Positives = xs;");
        var error = Assert.Single(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == line);
        Assert.StartsWith("cannot prove that `xs` is a valid Positives", error.Message, StringComparison.Ordinal);
    }
}
