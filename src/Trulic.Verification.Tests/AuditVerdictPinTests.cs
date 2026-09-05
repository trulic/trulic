using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Turnstile pins for verdicts the 2026-09 audit (#979) measured as wrong.
/// The probe corpus classifies a program against "check passes, emit
/// compiles" and cannot express a verdict, so these pins live at the tier
/// where the verdict is produced: parse → analyze → emit → Roslyn → execute
/// → discharge, from source on disk.
///
/// <para>Each test asserts the CURRENT answer, in both directions, exactly
/// as <c>probes/README.md</c> prescribes for a probe. A fix flips the pin
/// red; retiring it means asserting the corrected verdict and citing the
/// issue that fixed it. Deleting a pin to silence it is the failure mode the
/// probe corpus exists to prevent.</para>
/// </summary>
public class AuditVerdictPinTests : IDisposable
{
    private readonly string _tempDir;

    public AuditVerdictPinTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-audit-pin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// <c>Inc(0)</c> is 1 and the row states 42, so the claim is false for
    /// every non-positive input. The encoder decides whether to assume callee
    /// checks from the ENCLOSING function's body alone, then assumes
    /// <c>Guarded</c>'s <c>x &gt; 0</c> while encoding the row's expected
    /// side, and the row's goal antecedent absorbs it. The conjecture twin
    /// evaluates only the branch taken and answers Failed at <c>n = 0</c>,
    /// which is the differential this pin keeps: the two tiers disagree on
    /// one claim. Retire by asserting both report Failed.
    /// </summary>
    [Fact]
    public void ProofRow_AbsorbsCalleeCheckAsAntecedent_AndDisagreesWithItsConjectureTwin()
    {
        WriteSource("antecedent.trulic", """
            module Audit.Antecedent

            error RangeError {
              TooSmall
            }

            pure Guarded(x: Integer): Integer
              rejects RangeError
              check x > 0 rejects RangeError.TooSmall
              verify "v" { (1) == 2 }
              verify "r" { (0) rejects RangeError.TooSmall }
            {
              return x + 1;
            }

            pure Inc(n: Integer): Integer
              verify "v" { (1) == 2 }
              proof "false for every n <= 0" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Guarded(n) } else { 42 }
              }
              conjecture "false for every n <= 0 sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Guarded(n) } else { 42 }
              }
            {
              return n + 1;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Assert.Single(run.Results, r => r.EntryName.StartsWith("proof_Inc_", StringComparison.Ordinal));
        var conjecture = Assert.Single(run.Results, r => r.EntryName.StartsWith("conjecture_Inc_", StringComparison.Ordinal));

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Equal(VerificationState.Failed, conjecture.State);
    }

    /// <summary>
    /// <c>F(1)</c> produces <c>NotFound</c>; the row names <c>Forbidden</c>.
    /// The manifest's rejection check type-tests only when the expectation
    /// spells a qualified variant, and a bare name yields no type, so the
    /// row passes on any rejection. Retire by asserting the row is Failed.
    /// </summary>
    [Fact]
    public void RejectsRow_NamingABareVariant_PassesOnAnyRejection()
    {
        WriteSource("bare.trulic", """
            module Audit.BareVariant

            error E {
              NotFound
              Forbidden
            }

            pure F(n: Integer): Integer
              rejects E
              verify "r" {
                (0) rejects NotFound
                (1) rejects Forbidden
              }
              verify "ok" { (2) == 2 }
            {
              if (n == 0) { reject E.NotFound; }
              if (n == 1) { reject E.NotFound; }
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        // Two rejection rows and the "ok" row: every one of them green,
        // although F(1) never produces Forbidden.
        var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    /// <summary>
    /// A literal-payload pattern covers one <c>Rect</c>, not every one, and
    /// the arm set has no wildcard. The exhaustiveness rule credits the
    /// variant name regardless of totality, so analysis is clean and the
    /// third row reaches the emitted fallback at run time. Retire by
    /// asserting analysis reports the match as non-total.
    /// </summary>
    [Fact]
    public void PartialDestructuringPattern_IsCreditedAsCoverage_AndThrowsAtRunTime()
    {
        WriteSource("partial.trulic", """
            module Audit.PartialPattern

            union Shape {
              Rect(Width: Integer, Height: Integer)
              Circle(R: Integer)
            }

            pure Area(s: Shape): Integer
              verify "unit" { (Shape.Rect { Width: 1, Height: 1 }) == 1 }
              verify "circle" { (Shape.Circle(2)) == 12 }
              verify "big rect" { (Shape.Rect { Width: 2, Height: 2 }) == 4 }
            {
              return match s {
                Rect { Width: 1, Height: 1 } => 1
                Circle(r) => r * r * 3
              };
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var bigRect = Assert.Single(run.Results, r => r.EntryName == "Area_big_rect");
        Assert.Equal(VerificationState.Unverified, bigRect.State);
        Assert.Contains("Non-exhaustive match", bigRect.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The sampler draws <c>a = 1024</c> and <c>1024^11</c> exceeds
    /// <c>decimal</c>. Its catch list names the sample-rejection, defect and
    /// interpreter-unknown exceptions only, so the host's overflow escapes
    /// the whole run instead of failing one row. Retire by asserting the
    /// conjecture reports Failed with the defect named.
    /// </summary>
    [Fact]
    public void ConjectureOverDecimal_ThatOverflows_EscapesTheRun()
    {
        WriteSource("overflow.trulic", """
            module Audit.DecimalOverflow

            pure Pow(a: Decimal): Decimal
              verify "v" { (1.0) == 1.0 }
              conjecture "nonneg" forall (a) where a >= 0.0 {
                (a) >= 0.0
              }
            {
              return a * a * a * a * a * a * a * a * a * a * a;
            }
            """);

        Assert.Throws<OverflowException>(() => VerifyRunner.Run(_tempDir));
    }

    private void WriteSource(string name, string source) =>
        File.WriteAllText(Path.Combine(_tempDir, name), source);
}
