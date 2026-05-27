using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// End-to-end integration: a <c>.trulic</c> source carrying <c>verify</c>,
/// <c>proof</c>, and <c>conjecture</c> blocks must flow through
/// <see cref="VerifyRunner"/> and surface one
/// <see cref="VerificationResult"/> per attached claim, with the four-state
/// outcome from ADR-0002 reflected on each.
/// </summary>
public class PropertyVerificationIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public PropertyVerificationIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-prop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);

    [Fact]
    public void Proof_And_Verify_Coexist_And_Both_Verified()
    {
        WriteSource("test.trulic", """
            module Test.PV

            pure Double(n: Integer): Integer
              verify "concrete" {
                (3) == 6
              }
              proof "double is plus self" forall (n) {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures,
            string.Join("; ", run.Diagnostics.Select(d => $"{d.Code}:{d.Message}")
                .Concat(run.Results.Select(r => $"{r.EntryName}={r.State} {r.Message}"))));
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void Proof_Of_False_Claim_Surfaces_As_Failed()
    {
        WriteSource("test.trulic", """
            module Test.PF

            pure Square(n: Integer): Integer
              verify "concrete" {
                (3) == 9
              }
              proof "square equals double" forall (n) {
                (n) == n + n
              }
            {
              return n * n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures);
        var proofResult = run.Results.Single(r => r.EntryName.Contains("square_equals_double", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Failed, proofResult.State);
    }

    [Fact]
    public void Proof_Over_Rounded_Division_Is_Refused()
    {
        WriteSource("test.trulic", """
            module Test.PR

            pure Round2(x: Decimal, n: Decimal): Decimal
              verify "concrete" {
                (10.0, 3.0) == 3.33
              }
              proof "rounded identity" forall (x) {
                (x, 1.0) == x
              }
            {
              return x / n rounded HalfUp to 2;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // The verify will fail (10.0 / 3.0 rounded HalfUp to 2 = 3.33) so
        // we focus on the proof here.
        var proofResult = run.Results.Single(r => r.EntryName.Contains("rounded_identity", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Refused, proofResult.State);
        Assert.Contains("rounded", proofResult.Message);
    }

    [Fact]
    public void Conjecture_With_True_Claim_Reports_Sampled()
    {
        WriteSource("test.trulic", """
            module Test.CT

            pure Double(n: Integer): Integer
              verify "concrete" {
                (3) == 6
              }
              conjecture "double is plus self" forall (n) {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        var conj = run.Results.Single(r => r.EntryName.Contains("double_is_plus_self", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, conj.State);
        Assert.Contains("sampled", conj.Message);
    }

    [Fact]
    public void Forall_Binding_With_Bogus_Name_Reports_TRULIC3009()
    {
        WriteSource("test.trulic", """
            module Test.B

            pure One(n: Integer): Integer
              verify "concrete" { (1) == 1 }
              proof "bogus binding" forall (typo) {
                (typo) == typo
              }
            { return n; }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Contains(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForallBindingUnresolved);
    }

    [Fact]
    public void Conjecture_With_False_Claim_Surfaces_As_Failed()
    {
        WriteSource("test.trulic", """
            module Test.CF

            pure Square(n: Integer): Integer
              verify "concrete" { (3) == 9 }
              conjecture "square equals double" forall (n) {
                (n) == n + n
              }
            { return n * n; }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var conj = run.Results.Single(r =>
            r.EntryName.Contains("square_equals_double", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Failed, conj.State);
    }

    [Fact]
    public void Conjecture_Over_RawString_Surfaces_As_Refused()
    {
        WriteSource("test.trulic", """
            module Test.CR

            pure Echo(s: String): String
              verify "concrete" { ("hi") == "hi" }
              conjecture "string identity" forall (s) {
                (s) == s
              }
            { return s; }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var conj = run.Results.Single(r =>
            r.EntryName.Contains("string_identity", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Refused, conj.State);
    }

    [Fact]
    public void Conjecture_With_Body_Returning_List_Surfaces_As_Unverified()
    {
        // The conjecture sampler interpreter doesn't evaluate ListExpr —
        // routes to InterpreterUnknownException → Unverified, distinct
        // from the SMT encoder's path.
        WriteSource("test.trulic", """
            module Test.CU

            pure Wrap(n: Integer): List<Integer>
              verify "concrete" { (0) == [0] }
              conjecture "wrap" forall (n) {
                (n) == [n]
              }
            { return [n]; }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var conj = run.Results.Single(r =>
            r.EntryName.Contains("wrap", StringComparison.Ordinal) &&
            r.EntryName.Contains("Wrap_", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Unverified, conj.State);
    }

    [Fact]
    public void Proof_With_Unsupported_Body_Surfaces_As_Unverified()
    {
        // The encoder cannot represent a List-returning function, so the
        // discharge step throws EncoderUnknownException → Unverified.
        WriteSource("test.trulic", """
            module Test.PU

            pure Wrap(n: Integer): List<Integer>
              verify "concrete" { (1) == [1] }
              proof "list identity" forall (n) {
                (n) == [n]
              }
            { return [n]; }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var proof = run.Results.Single(r =>
            r.EntryName.Contains("list_identity", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Unverified, proof.State);
    }
}
