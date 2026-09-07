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
    public void RejectionCompleteness_WitnessedByPassingVerifyRow_EndToEnd()
    {
        // ADR-0010: the driver executes the verify row first, then discharges
        // the module VC witness-first. The passing `(0) rejects E.Bad` row is a
        // concrete witness, so the rejection-completeness VC for E.Bad is
        // Verified with reason `witness` — no solver, and no false dead.
        WriteSource("test.trulic", """
            module Test.Reject

            error E { Bad }

            pure SafeDiv(b: Integer): Integer
              rejects E
              verify "passes through" {
                (5) == 5
              }
              verify "rejects zero" {
                (0) rejects E.Bad
              }
              check b != 0 rejects E.Bad
            {
              return b;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var dump = string.Join("\n",
            run.Diagnostics.Select(d => $"  DIAG {d.Code}: {d.Message}")
                .Concat(run.Results.Select(r => $"  RES {r.EntryName} claim={r.Claim} = {r.State} ({r.Message})")));
        var rejectVc = run.Results.FirstOrDefault(r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.EntryName.Contains("Bad", StringComparison.Ordinal));
        Assert.True(rejectVc is not null, "no rejection VC found:\n" + dump);
        Assert.Equal(VerificationState.Verified, rejectVc.State);
        Assert.Contains("witness", rejectVc.Message);
    }

    [Fact]
    public void RejectionCompleteness_WitnessedByABracedRow_EndToEnd()
    {
        // The witness index reads the row's spelling, and a braced payload is
        // one of the four spellings a row admits. It read its own switch and
        // saw three of them, so this witness fell through and the VC dropped to
        // the symbolic tier for a variant a passing row had already produced.
        WriteSource("test.trulic", """
            module Test.RejectBraced

            error E { Bad(Limit: Integer) }

            pure SafeDiv(b: Integer): Integer
              rejects E
              verify "passes through" {
                (5) == 5
              }
              verify "rejects zero" {
                (0) rejects E.Bad { Limit: 0 }
              }
              check b != 0 rejects E.Bad { Limit: 0 }
            {
              return b;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var dump = string.Join("\n",
            run.Diagnostics.Select(d => $"  DIAG {d.Code}: {d.Message}")
                .Concat(run.Results.Select(r => $"  RES {r.EntryName} claim={r.Claim} = {r.State} ({r.Message})")));
        var rejectVc = run.Results.FirstOrDefault(r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.EntryName.Contains("Bad", StringComparison.Ordinal));
        Assert.True(rejectVc is not null, "no rejection VC found:\n" + dump);
        Assert.Equal(VerificationState.Verified, rejectVc.State);
        Assert.Contains("witness", rejectVc.Message);
    }

    [Fact]
    public void Proof_And_Verify_Coexist_And_Both_Verified()
    {
        WriteSource("test.trulic", """
            module Test.PV

            pure Double(n: Integer): Integer
              verify "concrete" {
                (3) == 6
              }
              proof "double is plus self" forall (n) where n >= -1000000000 && n <= 1000000000 {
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

            error MathError { DivideByZero }

            pure Round2(x: Decimal, n: Decimal): Decimal
              rejects MathError
              check n != 0 rejects MathError.DivideByZero
              verify "concrete" {
                (10.0, 3.0) == 3.33
                (10.0, 0.0) rejects MathError.DivideByZero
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
              conjecture "double is plus self" forall (n) where n >= -1000000000 && n <= 1000000000 {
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
    public void Refused_Proof_Emits_TRULIC3006_Diagnostic_Alongside_Result()
    {
        // A `proof` whose body contains a refused operation (non-exact
        // Decimal division) must surface as both a Refused result row AND
        // a TRULIC3006 diagnostic — the latter is what trulic.json
        // severity overrides (#194) and LSP consumers key off.
        WriteSource("test.trulic", """
            module Test.PR

            pure Halve(n: Decimal): Decimal
              verify "concrete" { (4.0) == 2.0 }
              proof "halve identity" forall (n) {
                (n) == n / 2.0
              }
            { return n / 2.0; }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var refused = run.Results.Single(r =>
            r.EntryName.Contains("halve_identity", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Refused, refused.State);

        var diag = Assert.Single(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ProofRefusedNonExactOperation);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("halve identity", diag.Message);
    }

    [Fact]
    public void Refused_Conjecture_Emits_TRULIC3008_Diagnostic_Alongside_Result()
    {
        WriteSource("test.trulic", """
            module Test.CD

            pure Echo(s: String): String
              verify "concrete" { ("hi") == "hi" }
              conjecture "string identity" forall (s) {
                (s) == s
              }
            { return s; }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var diag = Assert.Single(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ConjectureRefusedDomain);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("string identity", diag.Message);
    }

    [Fact]
    public void Unverified_Proof_Emits_TRULIC3007_Diagnostic_Alongside_Result()
    {
        WriteSource("test.trulic", """
            module Test.PU2

            pure Wrap(n: Integer): List<Integer>
              verify "concrete" { (1) == [1] }
              proof "list identity" forall (n) {
                (n) == [n]
              }
            { return [n]; }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var diag = Assert.Single(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ProofUndischarged);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("list identity", diag.Message);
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

    /// <summary>
    /// The example file in <c>examples/PropertyVerification.trulic</c> is the
    /// developer-facing reference for `proof` and `conjecture`. It must go
    /// through the full pipeline cleanly: every verify row must pass, every
    /// proof must close through Z3 with outcome <c>Verified</c>, and the
    /// conjecture's sampler must report no counter-example. If this test
    /// breaks, the example is no longer a working demonstration of the
    /// feature and the rendered docs underneath it are lying to readers.
    /// </summary>
    [Fact]
    public void PropertyVerification_Example_AllResultsVerified()
    {
        var examplePath = Path.Combine(
            AppContext.BaseDirectory, "examples", "PropertyVerification.trulic");
        Assert.True(File.Exists(examplePath),
            $"Example file missing at {examplePath}; ensure the .csproj copies it.");

        var run = VerifyRunner.RunFiles(new[] { examplePath });

        Assert.False(run.HasFailures,
            "Expected no failures. Diagnostics + results:\n" +
            string.Join("\n",
                run.Diagnostics.Select(d => $"  {d.Code}: {d.Message}")
                    .Concat(run.Results.Select(r => $"  {r.EntryName} = {r.State} ({r.Message})"))));

        // Every claim --- verify, proof, conjecture --- must end in
        // VerificationState.Verified. The example is curated so none of
        // them should land in Failed, Refused, or Unverified; if they do
        // the example needs a fix, not the test.
        Assert.NotEmpty(run.Results);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));

        // The four functions in the example each contribute at least one
        // entry to the result list. Spot-check the proof and conjecture
        // dispatch by name --- the manifest entry names are derived from
        // the module / function / block triple via the existing slug rule.
        Assert.Contains(run.Results,
            r => r.EntryName.Contains("doubling_equals_self_addition", StringComparison.Ordinal));
        Assert.Contains(run.Results,
            r => r.EntryName.Contains("addition_commutes", StringComparison.Ordinal));
        Assert.Contains(run.Results,
            r => r.EntryName.Contains("non_negative_input_passes_through_unchanged", StringComparison.Ordinal));
        Assert.Contains(run.Results,
            r => r.EntryName.Contains("non_negative_rate_never_inflates_a_non_negative_amount", StringComparison.Ordinal));
    }

    [Fact]
    public void Proof_With_UFCS_Call_Lowers_And_Discharges()
    {
        // `n.Double()` is UFCS sugar for `Double(n)` and parses as
        // `CallExpr` with a `MemberAccessExpr` target. The encoder only
        // recognises `IdentifierExpr` / `QualifiedIdentifierExpr` call
        // targets, so without the UFCS rewrite the proof's body would
        // surface as Unverified even though the same call discharges
        // fine when written in direct form.
        WriteSource("test.trulic", """
            module Test.Ufcs

            pure Double(n: Integer): Integer
              verify "double" {
                (2) == 4
              }
            {
              return n + n;
            }

            pure Quad(n: Integer): Integer
              verify "quad" {
                (2) == 8
              }
              proof "quad is double-then-double" forall (n) where n >= -1000000000 && n <= 1000000000 {
                (n) == n.Double().Double()
              }
            {
              return n + n + n + n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures,
            "Expected no failures. Diagnostics + results:\n" +
            string.Join("\n",
                run.Diagnostics.Select(d => $"  {d.Code}: {d.Message}")
                    .Concat(run.Results.Select(r => $"  {r.EntryName} = {r.State} ({r.Message})"))));
        var proofResult = run.Results.Single(r =>
            r.EntryName.Contains("quad_is_double_then_double", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, proofResult.State);
    }

    [Fact]
    public void Proof_And_Conjecture_With_Same_Label_Get_Distinct_EntryNames()
    {
        // Same function carries a verify, a proof, and a conjecture all
        // labelled `"shared"`. Without the claim-kind prefix on the
        // dispatcher's EntryName, all three would slot to the same key
        // and TRX/JUnit/CLI consumers would collapse them or report
        // ambiguous outcomes. The prefix discriminates them upstream.
        WriteSource("test.trulic", """
            module Test.NameCollision

            pure Double(n: Integer): Integer
              verify "shared" {
                (3) == 6
              }
              proof "shared" forall (n) where n >= -1000000000 && n <= 1000000000 {
                (n) == n + n
              }
              conjecture "shared" forall (n) where n >= -1000000000 && n <= 1000000000 {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        var entryNames = run.Results.Select(r => r.EntryName).ToList();
        Assert.Equal(3, entryNames.Count);
        Assert.Equal(3, entryNames.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(entryNames, n => n.StartsWith("proof_", StringComparison.Ordinal));
        Assert.Contains(entryNames, n => n.StartsWith("conjecture_", StringComparison.Ordinal));
        // The verify entry retains the unprefixed naming so existing
        // consumers (and the regenerated docs / snapshots) continue to
        // see the same identifier for verify rows.
        Assert.Contains(entryNames,
            n => !n.StartsWith("proof_", StringComparison.Ordinal)
              && !n.StartsWith("conjecture_", StringComparison.Ordinal));
    }
}
