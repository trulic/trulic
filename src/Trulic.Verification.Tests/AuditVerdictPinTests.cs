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

        Assert.Empty(run.Diagnostics);
        var bigRect = Assert.Single(run.Results, r => r.EntryName == "Area_big_rect");
        Assert.Equal(VerificationState.Unverified, bigRect.State);
        Assert.Contains("Non-exhaustive match", bigRect.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The sampler's <c>Decimal</c> draw always includes the type's MAX, so
    /// the overflow here does not depend on which seed the run picks: the
    /// escape reproduces on every seed, and this pin is not sampling-flaky.
    /// The catch list names the sample-rejection, defect and
    /// interpreter-unknown exceptions only, so the host's overflow escapes
    /// the whole run instead of failing one row. The seed itself is the claim
    /// key, which carries the Logic Hash, so Phase 7.6 of
    /// <c>audit-2026-09-remediation-plan.md</c> — the Logic Hash ignoring
    /// formatting-only properties — reshuffles the sample stream under this
    /// pin without touching the sampler. Retire by asserting the conjecture
    /// reports Failed with the defect named.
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

    /// <summary>
    /// The false blessing beside the escape above: the same body, the same
    /// bound, discharged by the proof tier reports Verified while the runtime
    /// throws on it. The encoder records an overflow obligation for integer
    /// arithmetic only, and this body is <c>Decimal</c> throughout, so no
    /// obligation is raised and nothing constrains the product.
    ///
    /// <para>The proof twin needs its OWN module rather than a second block
    /// beside the conjecture, and that is part of the finding: with both
    /// blocks on one function the sampler's overflow escapes before any
    /// result is recorded, so the run prints no table and the proof's verdict
    /// cannot be observed at all. Retire by asserting the proof declines the
    /// claim, or records the overflow obligation and reports Failed.</para>
    /// </summary>
    [Fact]
    public void ProofOverDecimal_ThatOverflowsAtRunTime_ReportsVerified()
    {
        WriteSource("overflow-proof.trulic", """
            module Audit.DecimalOverflowProof

            pure Pow(a: Decimal): Decimal
              verify "v" { (1.0) == 1.0 }
              proof "nonneg" forall (a) where a >= 0.0 {
                (a) >= 0.0
              }
            {
              return a * a * a * a * a * a * a * a * a * a * a;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Empty(run.Diagnostics);
        var proof = Assert.Single(run.Results, r => r.EntryName.StartsWith("proof_Pow_", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, proof.State);
    }

    /// <summary>
    /// Entity <c>==</c> compares identity, which ADR-0021 settles for the
    /// language. In a verify row it means an author who wrote the fields out
    /// is told the row holds when only the identity matched: the two sides
    /// differ in <c>Total</c> and the row reports Verified.
    ///
    /// <para>The retirement is a DIAGNOSTIC, not a different verdict, so the
    /// silence is the half that has to be pinned: the module draws no
    /// diagnostic at all, at any severity. An error-only assertion would stay
    /// green when the fix lands as the advisory it most likely is.</para>
    /// </summary>
    [Fact]
    public void EntityEqualityInAVerifyRow_ComparesIdentityOnly_AndReportsVerified()
    {
        WriteSource("entity-equality.trulic", """
            module Audit.EntityEquality

            entity Order(Id) {
              Id: String
              Total: Integer
            }

            pure Same(o: Order): Order
              verify "differs in Total" {
                (Order { Id: "X", Total: 1 }) == Order { Id: "X", Total: 999 }
              }
            {
              return o;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Empty(run.Diagnostics);
        var row = Assert.Single(run.Results, r => r.EntryName == "Same_differs_in_Total");
        Assert.Equal(VerificationState.Verified, row.State);
    }

    /// <summary>
    /// The reference §3.11 says the defect category is closed: arithmetic
    /// overflow, division by zero, out-of-bounds indexing. <c>.reduce</c>
    /// over an empty list is none of the three and reaches run time, where
    /// the host answers with the same exception type the language uses for an
    /// absent option and a non-exhaustive match — so the row's message names
    /// no defect a rule author could act on.
    ///
    /// <para>Both retirement paths are pinned, because either one alone
    /// leaves the other invisible: the message is asserted WHOLE, so naming
    /// the defect reddens this even if the host detail is kept alongside it,
    /// and the module is asserted to draw no diagnostic at any severity, so a
    /// warning on the unguarded receiver reddens it too.</para>
    ///
    /// <para>The asserted text is the host's, not Trulic's: it is the BCL's
    /// message for an empty aggregate, so a runtime bump or a non-invariant
    /// culture reddens this pin without the emitter or the defect set having
    /// moved. That is the cost of asserting it whole, and it is worth paying
    /// while the message is the only thing distinguishing this defect from a
    /// bug — but a red here is checked against the runtime before it is read
    /// as the fix.</para>
    /// </summary>
    [Fact]
    public void ReduceOverAnEmptyList_ReachesRunTime_OutsideTheClosedDefectSet()
    {
        WriteSource("empty-reduce.trulic", """
            module Audit.EmptyReduce

            pure SumOf(xs: List<Integer>): Integer
              verify "empty" { ([]) == 0 }
            {
              return xs.reduce(a => b => a + b);
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Empty(run.Diagnostics);
        var row = Assert.Single(run.Results, r => r.EntryName == "SumOf_empty");
        Assert.Equal(VerificationState.Unverified, row.State);
        Assert.Equal("Sequence contains no elements", row.Message);
    }

    /// <summary>
    /// <c>.length</c> is typed <c>Integer</c> by the spec and <c>int</c> by
    /// every host overload, and the emitter wraps arithmetic in
    /// <c>checked</c>, so a product the language types as 64-bit overflows at
    /// 32 with five elements. #973 names the compile-time symptom; this is
    /// the run-time one. Retire by asserting the row is Verified once
    /// <c>.length</c> arithmetic is widened.
    ///
    /// <para>Same coupling as the pin above: the asserted message is
    /// <c>OverflowException</c>'s default text, owned and localized by the
    /// host, so a runtime bump can redden this without <c>.length</c> having
    /// been widened.</para>
    /// </summary>
    [Fact]
    public void LengthArithmetic_OverflowsAtThirtyTwoBits_AndReportsUnverified()
    {
        WriteSource("length-overflow.trulic", """
            module Audit.LengthOverflow

            pure Scaled(xs: List<Integer>): Integer
              verify "five" { ([1, 2, 3, 4, 5]) == 5000000000000 }
            {
              return xs.length * 1000000 * 1000000;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Empty(run.Diagnostics);
        var row = Assert.Single(run.Results, r => r.EntryName == "Scaled_five");
        Assert.Equal(VerificationState.Unverified, row.State);
        Assert.Equal("Arithmetic operation resulted in an overflow.", row.Message);
    }

    private void WriteSource(string name, string source) =>
        File.WriteAllText(Path.Combine(_tempDir, name), source);
}
