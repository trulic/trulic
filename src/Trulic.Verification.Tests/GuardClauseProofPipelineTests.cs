using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Pipeline coverage for proof discharge through returning guard clauses (#759).
/// Each fixture must pass analysis before its proof result can establish encoder
/// behavior.
/// </summary>
public sealed class GuardClauseProofPipelineTests : IDisposable
{
    private readonly string _tempDir = Directory
        .CreateTempSubdirectory("trulic-guard-proof-")
        .FullName;

    [Fact]
    public void ReturningGuards_EncodeTheirFallthrough_ForTrueAndFalseProofs()
    {
        const string source = """
            module Test.GuardProofs

            pure Clamp(x: Integer): Integer
              verify "negative" { (-1) == 0 }
              verify "positive" { (4) == 4 }
              verify "clamp is non-negative" forall (x) {
                (x) >= 0
              }
              verify "clamp is always zero" forall (x) {
                (x) == 0
              }
            {
              if (x < 0) {
                return 0;
              }
              return x;
            }

            pure Nested(n: Integer): Integer
              verify "outer guard" { (-20) == -2 }
              verify "inner fallthrough" { (-5) == -1 }
              verify "local fallthrough" { (3) == 4 }
              verify "nested guards keep the lower bound" forall (n) where n >= -100 && n <= 8 {
                (n) >= -2
              }
              verify "nested guards always return minus two" forall (n) where n >= -100 && n <= 8 {
                (n) == -2
              }
            {
              if (n < 0) {
                if (n < -10) {
                  return -2;
                }
                return -1;
              }
              let shifted = n + 1;
              return shifted;
            }

            pure SafeSuccessor(n: Integer): Integer
              verify "maximum" { (9223372036854775807) == 0 }
              verify "ordinary" { (0) == 1 }
              verify "the result stays in range" forall (n) where n >= -100 && n <= 9223372036854775807 {
                (n) <= 9223372036854775807
              }
              verify "the result is the input" forall (n) {
                (n) == n
              }
            {
              if (n == 9223372036854775807) {
                return 0;
              }
              return n + 1;
            }
            """;

        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        File.WriteAllText(Path.Combine(_tempDir, "guards.trulic"), source);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(6, run.Results.Count(r =>
            r.EntryName.Contains("forall_", StringComparison.Ordinal)));
        AssertProof(run, "forall_Clamp_clamp_is_non_negative", VerificationState.Verified);
        AssertProof(run, "forall_Clamp_clamp_is_always_zero", VerificationState.Failed,
            VerificationFailureReason.ProofDisproven);
        AssertProof(run, "forall_Nested_nested_guards_keep_the_lower_bound", VerificationState.Verified);
        AssertProof(run, "forall_Nested_nested_guards_always_return_minus_two", VerificationState.Failed,
            VerificationFailureReason.ProofDisproven);
        AssertProof(run, "forall_SafeSuccessor_the_result_stays_in_range", VerificationState.Verified);
        AssertProof(run, "forall_SafeSuccessor_the_result_is_the_input", VerificationState.Failed,
            VerificationFailureReason.ProofDisproven);
    }

    [Fact]
    public void GuardBoundaries_PreserveLocals_AndDeclineUnsafeOrNonReturningPaths()
    {
        const string source = """
            module Test.GuardBoundaries

            pure LocalBeforeGuard(n: Integer): Integer
              verify "then uses local" { (-2) == -1 }
              verify "fallthrough uses local" { (0) == 2 }
              verify "the local stays bound on both paths" forall (n) where n >= -10 && n <= 10 {
                (n) >= -9
              }
            {
              let shifted = n + 1;
              if (shifted < 0) {
                return shifted;
              }
              return shifted + 1;
            }

            pure ReachableOverflow(n: Integer): Integer
              verify "negative guard" { (-1) == 0 }
              verify "ordinary fallthrough" { (0) == 1 }
              verify "the reachable addition stays positive" forall (n)
                where n >= 0 && n <= 9223372036854775807 {
                (n) >= 1
              }
            {
              if (n < 0) {
                return 0;
              }
              return n + 1;
            }

            pure NonReturningBranch(n: Integer): Integer
              verify "negative" { (-1) == -1 }
              verify "positive" { (1) == 1 }
              verify "identity" forall (n) {
                (n) == n
              }
            {
              if (n < 0) {
                let seen = n;
              }
              return n;
            }
            """;

        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        File.WriteAllText(Path.Combine(_tempDir, "boundaries.trulic"), source);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(3, run.Results.Count(r =>
            r.EntryName.Contains("forall_", StringComparison.Ordinal)));
        AssertProof(run, "forall_LocalBeforeGuard_the_local_stays_bound_on_both_paths",
            VerificationState.Verified);
        // Z3 refuses on the reachable overflow (ADR-0009), so the sampler
        // answers (#922). It draws the top of the range and reaches the
        // overflow, which is a counterexample.
        AssertProof(run, "forall_ReachableOverflow_the_reachable_addition_stays_positive",
            VerificationState.Failed, VerificationFailureReason.ProofDisproven);
        AssertProof(run, "forall_NonReturningBranch_identity",
            VerificationState.Unverified, VerificationFailureReason.EncoderError);
    }

    private static void AssertProof(
        VerifyRun run,
        string entryName,
        VerificationState expected,
        VerificationFailureReason? expectedReason = null)
    {
        var result = Assert.Single(run.Results, r =>
            r.EntryName.Contains(entryName, StringComparison.Ordinal));
        Assert.True(
            result.State == expected,
            $"expected {entryName} to be {expected}, got {result.State}: {result.Message}");
        Assert.Equal(expectedReason, result.Reason);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }
}
