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
              proof "clamp is non-negative" forall (x) {
                (x) >= 0
              }
              proof "clamp is always zero" forall (x) {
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
              proof "nested guards keep the lower bound" forall (n) where n >= -100 && n <= 8 {
                (n) >= -2
              }
              proof "nested guards always return minus two" forall (n) where n >= -100 && n <= 8 {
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
              proof "the result stays in range" forall (n) where n >= -100 && n <= 9223372036854775807 {
                (n) <= 9223372036854775807
              }
              proof "the result is the input" forall (n) {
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
            r.EntryName.Contains("proof_", StringComparison.Ordinal)));
        AssertProof(run, "proof_Clamp_clamp_is_non_negative", VerificationState.Verified);
        AssertProof(run, "proof_Clamp_clamp_is_always_zero", VerificationState.Failed);
        AssertProof(run, "proof_Nested_nested_guards_keep_the_lower_bound", VerificationState.Verified);
        AssertProof(run, "proof_Nested_nested_guards_always_return_minus_two", VerificationState.Failed);
        AssertProof(run, "proof_SafeSuccessor_the_result_stays_in_range", VerificationState.Verified);
        AssertProof(run, "proof_SafeSuccessor_the_result_is_the_input", VerificationState.Failed);
    }

    private static void AssertProof(VerifyRun run, string entryName, VerificationState expected)
    {
        var result = Assert.Single(run.Results, r =>
            r.EntryName.Contains(entryName, StringComparison.Ordinal));
        Assert.True(
            result.State == expected,
            $"expected {entryName} to be {expected}, got {result.State}: {result.Message}");
        Assert.Equal(
            expected == VerificationState.Failed
                ? VerificationFailureReason.ProofDisproven
                : null,
            result.Reason);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }
}
