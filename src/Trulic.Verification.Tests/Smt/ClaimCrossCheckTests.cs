using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The run checks every answer Z3 gives a forall claim (#1049): Z3's
/// counterexample is replayed, and a proven claim is sampled. A seeded
/// encoder fault (<see cref="SmtExprEncoder.SeedMultiplyFault"/>)
/// makes Z3 answer wrongly, and the run must say so.
/// </summary>
public sealed class ClaimCrossCheckTests
{
    private static ProofConjectureDispatcher.Output Run(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module!]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        return ProofConjectureDispatcher.Run([module!], ["crosscheck.trulic"]);
    }

    private static VerificationResult Single(ProofConjectureDispatcher.Output output) =>
        Assert.Single(output.Results);

    private const string Doubling = """
        module Test.CrossCheck

        pure Double(n: Integer): Integer
          verify "base" { (2) == 4 }
          verify "doubling equals self addition" forall (n) where n >= -1000 && n <= 1000 {
            (n) == n + n
          }
        {
          return n * 2;
        }
        """;

    private const string AddsTwo = """
        module Test.CrossCheck

        pure Double(n: Integer): Integer
          verify "base" { (2) == 4 }
          verify "doubling adds two" forall (n) where n >= -1000 && n <= 1000 {
            (n) == n + 2
          }
        {
          return n * 2;
        }
        """;

    [Fact]
    public void AProvenClaim_IsSampled_AndTheRunConfirmsIt()
    {
        var output = Run(Doubling);
        var result = Single(output);

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Null(result.SampledCases);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Confirmed, check.Kind);
        Assert.True(check.Cases > 0);
        Assert.Empty(output.Diagnostics);
    }

    [Fact]
    public void AFalseClaim_ReplaysZ3sCounterexample_AndTheRunConfirmsIt()
    {
        var output = Run(AddsTwo);
        var result = Single(output);

        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, result.Reason);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Confirmed, check.Kind);
        Assert.Equal(1, check.Cases);
        Assert.StartsWith("Z3's counterexample fails when run: n = ", check.Detail, System.StringComparison.Ordinal);
        Assert.Empty(output.Diagnostics);
    }

    [Fact]
    public void ASeededFault_ThatProvesAFalseClaim_IsFailedByTheRun_WithTrulic3024()
    {
        ProofConjectureDispatcher.Output output;
        using (SmtExprEncoder.SeedMultiplyFault())
            output = Run(AddsTwo);
        var result = Single(output);

        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(VerificationFailureReason.ToolchainDisagreement, result.Reason);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Disputed, check.Kind);
        Assert.Null(check.Cases);
        Assert.Equal(check.Detail, result.Message);
        Assert.StartsWith("Z3 proved the claim, and the run falsifies it: counter-example at case ", check.Detail, System.StringComparison.Ordinal);
        var diagnostic = Assert.Single(output.Diagnostics);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            $"Forall claim 'doubling adds two' on `Test.CrossCheck.Double`: Z3 and the run disagree, so the toolchain is wrong here: {check.Detail}. Report it with this claim; trulic.json cannot lower it",
            diagnostic.Message);
    }

    [Fact]
    public void ASeededFault_ThatFailsATrueClaim_LeavesItUnverified_WithTrulic3024()
    {
        ProofConjectureDispatcher.Output output;
        using (SmtExprEncoder.SeedMultiplyFault())
            output = Run(Doubling);
        var result = Single(output);

        Assert.Equal(VerificationState.Unverified, result.State);
        Assert.Equal(VerificationFailureReason.ToolchainDisagreement, result.Reason);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Disputed, check.Kind);
        Assert.StartsWith("Z3's counterexample holds when run: n = ", check.Detail, System.StringComparison.Ordinal);
        var diagnostic = Assert.Single(output.Diagnostics);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Fact]
    public void AProvenClaimOverAStringBinding_IsNotRun_AndSaysWhy()
    {
        var output = Run("""
            module Test.CrossCheck

            pure Same(s: String): String
              verify "base" { ("a") == "a" }
              verify "identity" forall (s) { (s) == s }
            {
              return s;
            }
            """);
        var result = Single(output);

        Assert.Equal(VerificationState.Verified, result.State);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.NotRun, check.Kind);
        Assert.Null(check.Cases);
        Assert.Contains("raw String", check.Detail, System.StringComparison.Ordinal);
    }

    private static string Claim(string claim) => $$"""
        module Test.CrossCheck

        pure Double(n: Integer): Integer
          verify "base" { (2) == 4 }
          {{claim}}
        {
          return n * 2;
        }
        """;

    [Fact]
    public void AProvenClaimOverAnEmptyDomain_HoldsVacuously_WithTrulic3025()
    {
        var output = Run(Claim("""verify "never" forall (n) where n == n + 1 { (n) == 0 }"""));
        var result = Single(output);

        Assert.Equal(VerificationState.Verified, result.State);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.EmptyDomain, check.Kind);
        Assert.Null(check.Cases);
        var diagnostic = Assert.Single(output.Diagnostics);
        Assert.Equal(DiagnosticCodes.EmptyClaimDomain, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "Forall claim 'never' on `Test.CrossCheck.Double` holds vacuously: no input satisfies the claim's domain "
            + "(its `where` clause, its bindings' checks and a row's preconditions). "
            + "Widen the `where` clause or the checks so that some input reaches a row",
            diagnostic.Message);
    }

    [Fact]
    public void AProvenClaimNoSampleReaches_RunsZ3sDomainInput_AndTheRunConfirmsIt()
    {
        var output = Run(Claim("""verify "rare" forall (n) where n == 123456789 { (n) == n + n }"""));
        var result = Single(output);

        Assert.Equal(VerificationState.Verified, result.State);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Confirmed, check.Kind);
        Assert.Equal(1, check.Cases);
        Assert.Equal("no sample reached the domain, and Z3's input holds when run: n = 123456789", check.Detail);
        Assert.Empty(output.Diagnostics);
    }

    [Fact]
    public void ASeededFault_ThatProvesAFalseClaimNoSampleReaches_IsFailedByZ3sDomainInput_WithTrulic3024()
    {
        ProofConjectureDispatcher.Output output;
        using (SmtExprEncoder.SeedMultiplyFault())
            output = Run(Claim("""verify "rare" forall (n) where n == 123456789 { (n) == n + 2 }"""));
        var result = Single(output);

        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(VerificationFailureReason.ToolchainDisagreement, result.Reason);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Disputed, check.Kind);
        Assert.Equal("Z3 proved the claim, and its domain input fails when run: n = 123456789", check.Detail);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, Assert.Single(output.Diagnostics).Code);
    }
}
