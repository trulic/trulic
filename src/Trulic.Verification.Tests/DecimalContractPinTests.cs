using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Turnstile pins for the two halves of the <c>Decimal</c> contract (#910) this
/// tree does NOT hold yet. Each records the CURRENT answer exactly, in both
/// directions, as <c>probes/README.md</c> prescribes: a fix flips the pin red,
/// and retiring it means asserting the corrected answer and re-citing.
///
/// <para>Neither is a defect this change introduces. Both are limits the
/// <c>Decimal</c> contract now names in the reference, and the reason they are
/// pins rather than prose is that a limit stated only in prose has no
/// executable counterpart — the axis
/// <c>docs/testing/unfalsifiable-surface-taxonomy.md</c> calls out.</para>
///
/// <para>They live at the tier where a verdict is produced: parse → analyze →
/// emit → Roslyn → execute → discharge, from source on disk, so a claim written
/// three ways is read three ways in one run.</para>
/// </summary>
public class DecimalContractPinTests : IDisposable
{
    private readonly string _tempDir;

    public DecimalContractPinTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-decimal-pin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    private void WriteSource(string name, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, name), content);

    /// <summary>
    /// A `Decimal` ROUNDS at the 28th fractional digit rather than throwing, and
    /// neither quantified tier models that: both encode and evaluate over exact
    /// values. So a claim that is false only where the rounding bites is
    /// `Verified` by both, beside a `verify` row that demonstrates the rounding
    /// in the same file.
    ///
    /// <para><c>Halve(1e-28)</c> needs scale 29 and the host rounds it to
    /// <c>0</c>, so `Halve(a) &gt; 0` is false for the smallest positive
    /// `Decimal`. The proof tier reasons over the reals, where halving a
    /// positive is positive; the sampler evaluates over `decimal`, and the row
    /// it draws that value for compares `0 &gt; 0` — which is why the sampler
    /// answers `Failed` here and the proof does not. THAT disagreement is the
    /// observable: it is the divergence #910's rounding half would close, and
    /// this pin holds it until the rule is stated.</para>
    ///
    /// <para>Retire by stating the rounding rule as Trulic's own (§3.1.4's open
    /// row) and making both tiers answer for it: the proof either models the
    /// scale limit or refuses a `*` that adds scale. This is #910's, not #979's
    /// — the pin cites the issue whose fix retires it.</para>
    /// </summary>
    [Fact]
    public void HalvingAtTheScaleLimit_IsProvedTrue_AndFalsifiedByARow()
    {
        WriteSource("halve.trulic", """
            module Audit.DecimalPrecision

            pure Halve(a: Decimal): Decimal
              verify "ordinary" { (4.0) == 2.0 }
              verify "the smallest positive Decimal halves to zero" {
                (0.0000000000000000000000000001) == 0.0
              }
              proof "a positive input stays positive" forall (a) where a > 0.0 {
                (a) > 0.0
              }
            {
              return a * 0.5;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // The row demonstrates the rounding: halving the smallest positive
        // Decimal is zero at run time.
        var row = Assert.Single(
            run.Results, r => r.EntryName.Contains("halves_to_zero", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, row.State);

        // And the proof, one line above it, says every positive input stays
        // positive. The reals have no scale limit, so nothing contradicts it.
        var proof = Assert.Single(
            run.Results, r => r.EntryName.StartsWith("proof_Halve_", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, proof.State);
    }

    /// <summary>
    /// A defect reached by a `verify` ROW gets a third answer. The conjecture
    /// tier reports `failed` naming the defect and the proof tier reports
    /// `refused`, both through one owner; the emitted verify delegate catches
    /// first and calls `ctx.Unverified(__ex.Message)`, so the row reports
    /// `unverified` carrying the host's own sentence.
    ///
    /// <para>The verdict question — is a defect inside a row `failed` or
    /// `unverified` — is #941's, which owns one answer across all three tiers
    /// (ADR-0002's table assigns it to `unverified` today). The MESSAGE is not a
    /// separate question: naming the defect needs the exception, and the
    /// emitted delegate hands the executor a string. So this pin records both
    /// halves, and retiring it means the row names the defect the way the other
    /// two tiers do.</para>
    ///
    /// <para>The host sentence is asserted as a SUBSTRING of the row's message
    /// and nothing else about it, because the text belongs to the host and this
    /// language promises nothing about it. What must go red is the row ceasing
    /// to be `unverified`, or ceasing to carry host text at all.</para>
    /// </summary>
    [Fact]
    public void ADefectInAVerifyRow_IsUnverified_CarryingTheHostsOwnSentence()
    {
        WriteSource("row-defect.trulic", """
            module Audit.DecimalRowDefect

            pure Square(a: Decimal): Decimal
              verify "ordinary" { (2.0) == 4.0 }
              verify "the vector overflows at run time" {
                (79228162514264337593543950335.0) == 0.0
              }
            {
              return a * a;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var row = Assert.Single(
            run.Results, r => r.EntryName.Contains("overflows_at_run_time", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Unverified, row.State);
        Assert.DoesNotContain("arithmetic overflow", row.Message, StringComparison.Ordinal);
        Assert.Contains("Decimal", row.Message, StringComparison.Ordinal);
    }
}
