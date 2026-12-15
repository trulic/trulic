using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Verification pipeline coverage for the ternary conditional expression (#1420):
/// Z3 <c>verify ... forall</c> proofs (differential valid vs weakened), outcome
/// obligations (<c>TRULIC3005</c>), and mutation analysis.
/// </summary>
public sealed class TernaryVerificationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-ternary-verify-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private VerifyRun Run(string source)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".trulic");
        File.WriteAllText(path, source);
        return VerifyRunner.RunFiles([path]);
    }

    [Theory]
    [InlineData("it(n) >= 0", VerificationState.Verified)]
    [InlineData("it(n) > 0", VerificationState.Failed)]
    public void ForallProofOverTernary_DistinguishesValidAndBrokenClaims(string claimBody, VerificationState expected)
    {
        var run = Run($$"""
            module Probe.TernaryForall

            pure Abs(n: Integer): Integer
              verify "examples" {
                (5) == 5
                (-3) == 3
              }
              verify "bound" forall (n: Integer) where n > -1000000 {
                {{claimBody}}
              }
            {
              return n >= 0 ? n : -n;
            }
            """);

        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Abs_bound");
        Assert.Equal(expected, claim.State);
    }

    [Fact]
    public void OutcomeObligation_ReportsUncoveredTernaryBranch_AndClearsWhenBothCovered()
    {
        var uncovered = Run("""
            module Probe.TernaryObligation

            pure Sign(n: Integer): Integer
              verify "positive only" {
                (5) == 1
              }
            {
              return n > 0 ? 1 : -1;
            }
            """);

        var finding = Assert.Single(uncovered.Diagnostics, d => d.Code == DiagnosticCodes.UntakenOutcome);
        Assert.Contains("else branch of `n > 0 ? …`", finding.Message, StringComparison.Ordinal);

        var covered = Run("""
            module Probe.TernaryObligationCovered

            pure Sign(n: Integer): Integer
              verify "both sides" {
                (5) == 1
                (-2) == -1
              }
            {
              return n > 0 ? 1 : -1;
            }
            """);

        Assert.DoesNotContain(covered.Diagnostics, d => d.Code == DiagnosticCodes.UntakenOutcome);
    }

    [Fact]
    public void MutationAnalysis_MutatesTernaryAndDistinguishesWithCompleteRows()
    {
        var weakPath = Path.Combine(_dir, "TernaryMutWeak.trulic");
        File.WriteAllText(weakPath, """
            module Probe.TernaryMutationWeak

            pure SignShift(n: Integer): Integer
              verify "misses zero boundary" {
                (-1) == -1
                (5) == 5
              }
            {
              return n < 0 ? -1 : n;
            }
            """);

        var weakBaseline = MutationBaseline.Run([weakPath]);
        Assert.True(weakBaseline.IsOk, weakBaseline.IsError ? weakBaseline.Error.ToString() : "");
        using var weakRunner = new MutationRunner();
        var weakReport = weakRunner.Run(weakBaseline.Value);
        Assert.True(weakReport.IndistinguishableCount > 0, "Expected boundary mutation `<` -> `<=` to survive without (0) == 0.");

        var strongPath = Path.Combine(_dir, "TernaryMutStrong.trulic");
        File.WriteAllText(strongPath, """
            module Probe.TernaryMutationStrong

            pure SignShift(n: Integer): Integer
              verify "covers zero boundary" {
                (-1) == -1
                (0) == 0
                (5) == 5
              }
            {
              return n < 0 ? -1 : n;
            }
            """);

        var strongBaseline = MutationBaseline.Run([strongPath]);
        Assert.True(strongBaseline.IsOk, strongBaseline.IsError ? strongBaseline.Error.ToString() : "");

        using var strongRunner = new MutationRunner();
        var strongReport = strongRunner.Run(strongBaseline.Value);
        Assert.True(strongReport.Variants.Count > 0, "Expected at least one mutation variant on ternary expression.");
        Assert.Equal(0, strongReport.IndistinguishableCount);
        Assert.True(strongReport.DistinguishedCount > 0);
    }

    [Fact]
    public void LeadingIfInsideTernaryCondition_DoesNotShareOutcomeKeyWithOuterTernary()
    {
        var uncovered = Run("""
            module Probe.TernaryKeyCollision

            pure Decide(n: Integer): Integer
              verify "takes both inner-if branches but never the outer else" {
                (1) == 1
                (0) == 1
              }
            {
              return if (n > 0) { true } else { n == 0 } ? 1 : 0;
            }
            """);

        var finding = Assert.Single(uncovered.Diagnostics, d => d.Code == DiagnosticCodes.UntakenOutcome);
        Assert.Contains("else branch", finding.Message, StringComparison.Ordinal);

        var covered = Run("""
            module Probe.TernaryKeyCollisionCovered

            pure Decide(n: Integer): Integer
              verify "covers all branches" {
                (1) == 1
                (0) == 1
                (-1) == 0
              }
            {
              return if (n > 0) { true } else { n == 0 } ? 1 : 0;
            }
            """);

        Assert.DoesNotContain(covered.Diagnostics, d => d.Code == DiagnosticCodes.UntakenOutcome);
    }

    [Fact]
    public void MutationReplaceWithEquality_ParenthesizesTernaryArgumentWithoutCrashing()
    {
        var path = Path.Combine(_dir, "TernaryIntrinsicMut.trulic");
        File.WriteAllText(path, """
            module Probe.TernaryIntrinsicMut

            pure MatchesPrefix(flag: Boolean, s: String): Boolean
              verify "covers prefix and equality distinction" {
                (true, "alpha") == true
                (true, "a") == true
                (true, "beta") == false
                (false, "beta") == true
                (false, "b") == true
                (false, "alpha") == false
              }
            {
              return s.startsWith(flag ? "a" : "b");
            }
            """);

        var baseline = MutationBaseline.Run([path]);
        Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");

        using var runner = new MutationRunner();
        var report = runner.Run(baseline.Value);
        Assert.True(report.Variants.Count > 0);
        Assert.Equal(0, report.IndistinguishableCount);
    }
}
