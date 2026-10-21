using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// End-to-end integration: a <c>.trulic</c> source carrying <c>verify</c>
/// blocks, with and without <c>forall</c>, must flow through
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
        // A braced payload is one of the four spellings a row admits, and the
        // witness index credits the member every one of them names — so this
        // row discharges the VC witness-first, without the solver.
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
        var matches = run.Results.Where(r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.EntryName.Contains("Bad", StringComparison.Ordinal)).ToList();
        Assert.True(matches.Count > 0, "no rejection VC found:\n" + dump);
        var rejectVc = Assert.Single(matches);
        Assert.Equal(VerificationState.Verified, rejectVc.State);
        Assert.Contains("witness", rejectVc.Message);
    }

    [Fact]
    public void AForallAndAVerify_Coexist_And_Both_Verified()
    {
        WriteSource("test.trulic", """
            module Test.PV

            pure Double(n: Integer): Integer
              verify "concrete" {
                (3) == 6
              }
              verify "double is plus self" forall (n) where n >= -1000000000 && n <= 1000000000 {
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
    public void AFalseForallClaim_SurfacesAsFailed()
    {
        WriteSource("test.trulic", """
            module Test.PF

            pure Square(n: Integer): Integer
              verify "concrete" {
                (3) == 9
              }
              verify "square equals double" forall (n) {
                (n) == n + n
              }
            {
              return n * n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures);
        var claim = run.Results.Single(r => r.EntryName.Contains("square_equals_double", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Failed, claim.State);
    }

    [Fact]
    public void ARoundedDivision_Z3Refuses_AndTheSamplerFindsTheCounterexample()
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
              verify "rounded identity" forall (x) {
                (x, 1.0) == x
              }
            {
              return x / n rounded HalfUp to 2;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // Z3 refuses the rounding, so the sampler answers. Rounding to two
        // places is not the identity, and a sample with more places shows it.
        var claim = run.Results.Single(r => r.EntryName.Contains("rounded_identity", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Failed, claim.State);
        Assert.NotNull(claim.SampledCases);
        Assert.Contains("counter-example", claim.Message);
    }

    /// <summary>
    /// A true claim Z3 refuses (non-exact Decimal division) is sampled. It is
    /// Verified, carries its case count, and still warns with TRULIC3006,
    /// because a sample is not a proof. The diagnostic is what trulic.json
    /// severity overrides (#194) and LSP consumers key off.
    /// </summary>
    [Fact]
    public void AClaimZ3Refuses_IsSampled_AndStillEmitsTRULIC3006()
    {
        WriteSource("test.trulic", """
            module Test.PR

            pure Halve(n: Decimal): Decimal
              verify "concrete" { (4.0) == 2.0 }
              verify "halve identity" forall (n) {
                (n) == n / 2.0
              }
            { return n / 2.0; }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        var sampled = run.Results.Single(r =>
            r.EntryName.Contains("halve_identity", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, sampled.State);
        Assert.True(sampled.SampledCases > 0, $"expected sampled cases, got {sampled.SampledCases}");
        Assert.Contains("sampled", sampled.Message);
        Assert.Contains("(Z3 refused to prove it: ", sampled.Message);

        var diag = Assert.Single(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ProofRefusedNonExactOperation);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("halve identity", diag.Message);
        // The warning names Z3's refusal and the case count; the sampler's
        // own detail stays on the result row, so a domain note prints once.
        Assert.StartsWith(
            "Forall claim 'halve identity' on `Test.PR.Halve` is sampled, not proven: Z3 refused to prove it: ",
            diag.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            $"; it held on {sampled.SampledCases} sampled case(s)", diag.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("(Z3 refused", diag.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A claim Z3 proves is never sampled: Verified with no case count.
    /// </summary>
    [Fact]
    public void AClaimZ3Proves_IsNotSampled()
    {
        WriteSource("test.trulic", """
            module Test.CT

            pure Double(n: Integer): Integer
              verify "concrete" {
                (3) == 6
              }
              verify "double is plus self" forall (n) where n >= -1000000000 && n <= 1000000000 {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        var proven = run.Results.Single(r => r.EntryName.Contains("double_is_plus_self", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, proven.State);
        Assert.Null(proven.SampledCases);
        Assert.DoesNotContain(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ProofRefusedNonExactOperation);
    }

    [Fact]
    public void Forall_Binding_With_Bogus_Name_Reports_TRULIC3009()
    {
        WriteSource("test.trulic", """
            module Test.B

            pure One(n: Integer): Integer
              verify "concrete" { (1) == 1 }
              verify "bogus binding" forall (typo) {
                (typo) == typo
              }
            { return n; }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Contains(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForallBindingUnresolved);
    }

    /// <summary>
    /// Z3 refuses the non-exact division and the sampler refuses the raw
    /// `String` it would have to draw. Neither tier answers, so the claim
    /// stays Refused with Z3's reason, and TRULIC3008 says both refused.
    /// </summary>
    private const string NeitherTierAnswers = """
        module Test.CD

        pure Halve(n: Decimal, s: String): Decimal
          verify "concrete" { (4.0, "hi") == 2.0 }
          verify "tagged halve" forall (n, s) {
            (n, s) == n / 2.0
          }
        { return n / 2.0; }
        """;

    [Fact]
    public void AClaimNeitherTierAnswers_EmitsTRULIC3008()
    {
        WriteSource("test.trulic", NeitherTierAnswers);

        var run = VerifyRunner.Run(_tempDir);

        var diag = Assert.Single(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForallSamplingRefused);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("tagged halve", diag.Message);
    }

    [Fact]
    public void AClaimNeitherTierAnswers_SurfacesAsRefused_WithZ3sReason()
    {
        WriteSource("test.trulic", NeitherTierAnswers);

        var run = VerifyRunner.Run(_tempDir);

        var refused = run.Results.Single(r =>
            r.EntryName.Contains("tagged_halve", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Refused, refused.State);
        Assert.Equal(0, refused.SampledCases);
        Assert.Equal(VerificationFailureReason.RefusedOperator, refused.Reason);
        Assert.Contains("the sampler did not answer either", refused.Message);
        Assert.Contains("raw String", refused.Message);
    }

    [Fact]
    public void AnUnverifiedForallClaim_EmitsTRULIC3007_AlongsideItsResult()
    {
        WriteSource("test.trulic", """
            module Test.PU2

            pure Wrap(n: Integer): List<Integer>
              verify "concrete" { (1) == [1] }
              verify "list identity" forall (n) {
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

    /// <summary>
    /// The encoder cannot represent a List-returning function, so the
    /// discharge step throws EncoderUnknownException → Unverified. Only a
    /// refusal is sampled, so the claim stays Unverified.
    /// </summary>
    [Fact]
    public void AForallClaimOverAnUnsupportedBody_SurfacesAsUnverified()
    {
        WriteSource("test.trulic", """
            module Test.PU

            pure Wrap(n: Integer): List<Integer>
              verify "concrete" { (1) == [1] }
              verify "list identity" forall (n) {
                (n) == [n]
              }
            { return [n]; }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var claim = run.Results.Single(r =>
            r.EntryName.Contains("list_identity", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Unverified, claim.State);
        Assert.Null(claim.SampledCases);
    }

    /// <summary>
    /// The example file in <c>examples/PropertyVerification.trulic</c> is the
    /// developer-facing reference for `verify … forall`. It must go through
    /// the full pipeline cleanly: every verify row must pass, and every
    /// universal claim must end Verified, proven by Z3 or held by the
    /// sampler. If this test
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

        // Every claim --- example rows and universal claims --- must end in
        // VerificationState.Verified. The example is curated so none of
        // them should land in Failed, Refused, or Unverified; if they do
        // the example needs a fix, not the test.
        Assert.NotEmpty(run.Results);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));

        // The four functions in the example each contribute at least one
        // entry to the result list. Spot-check the universal claims'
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
    public void AForallClaimWithAUfcsCall_LowersAndDischarges()
    {
        // `n.Double()` is UFCS sugar for `Double(n)` and parses as
        // `CallExpr` with a `MemberAccessExpr` target. The encoder only
        // recognises `IdentifierExpr` / `QualifiedIdentifierExpr` call
        // targets, so without the UFCS rewrite the claim's body would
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
              verify "quad is double-then-double" forall (n) where n >= -1000000000 && n <= 1000000000 {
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
        var claim = run.Results.Single(r =>
            r.EntryName.Contains("quad_is_double_then_double", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, claim.State);
    }

    [Fact]
    public void AVerifyAndAForallWithTheSameLabel_GetDistinctEntryNames()
    {
        // The same function carries a verify block and a `verify … forall`
        // block, both labelled `"shared"`. Without the claim-kind prefix on
        // the dispatcher's EntryName both would slot to the same key, and
        // TRX/JUnit/CLI consumers would collapse them or report ambiguous
        // outcomes. The prefix discriminates them upstream.
        WriteSource("test.trulic", """
            module Test.NameCollision

            pure Double(n: Integer): Integer
              verify "shared" {
                (3) == 6
              }
              verify "shared" forall (n) where n >= -1000000000 && n <= 1000000000 {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        var entryNames = run.Results.Select(r => r.EntryName).ToList();
        Assert.Equal(2, entryNames.Count);
        Assert.Contains("forall_Double_shared", entryNames);
        // The verify entry keeps the unprefixed naming so existing consumers
        // (and the regenerated docs / snapshots) see the same identifier.
        Assert.Contains(entryNames, n => !n.StartsWith("forall_", StringComparison.Ordinal));
    }
}
