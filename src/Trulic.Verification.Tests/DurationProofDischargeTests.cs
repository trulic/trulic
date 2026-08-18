using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// <c>Duration</c> and <c>Instant</c> reach the <c>IntSort</c> family in #796,
/// so timeline arithmetic is linear integer arithmetic and it DISCHARGES.
/// <para>
/// Both halves are asserted here. Either half alone reads as the wrong story. A
/// discharge on its own looks like the proof tier answers every time question.
/// A refusal on its own looks like it answers none.
/// </para>
/// <para>
/// The negative half is a ZONE conversion, which must still refuse. A
/// <c>Zone</c> carries a table of transition dates, and no term over an
/// instant's ticks gives the civil label (ADR-0029). It also pins the
/// VOCABULARY of the refusal, because a reason naming a Z3 sort tells an author
/// nothing.
/// </para>
/// </summary>
public class DurationProofDischargeTests : IDisposable
{
    private readonly string _tempDir;

    public DurationProofDischargeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-duration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// <c>now - now</c> is the zero window. No <c>Duration</c> literal the
    /// proof tier encodes exists, and #828 records that gap.
    /// </summary>
    private const string Source = """
        module Test.Cutoff

        pure Idle(since: Instant, now: Instant): Duration
          verify "180 days of idleness" {
            ("2026-02-02T00:00:00Z", "2026-08-01T00:00:00Z") == "180.00:00:00"
          }
          proof "an ordered pair never gives a negative window" forall (since, now) where since <= now {
            (since, now) >= now - now
          }
        {
          return now - since;
        }

        pure LocalDay(at: Instant, zone: Zone): Date
          verify "the civil day in Stockholm" {
            (Instant("2026-02-11T23:30:17Z"), Zone.Of("Europe/Stockholm")) == "2026-02-12"
          }
          proof "one instant and one zone give one civil day" forall (at, zone) {
            (at, zone) == at.in(zone).Date
          }
        {
          return at.in(zone).Date;
        }
        """;

    private VerifyRun Run()
    {
        File.WriteAllText(Path.Combine(_tempDir, "cutoff.trulic"), Source);
        return VerifyRunner.Run(_tempDir);
    }

    [Fact]
    public void TheTimelineProof_Discharges()
    {
        var run = Run();
        var dump = Dump(run);

        // No error of any code. An undischarged proof reports TRULIC3007 and
        // fails the build, which is what #782 measured before the sort landed.
        var errors = run.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .ToList();
        Assert.True(errors.Count == 0, "expected no error diagnostic:\n" + dump);

        Assert.Equal(VerificationState.Verified, Single(run, "180_days").State);
        Assert.Equal(
            VerificationState.Verified,
            Single(run, "an_ordered_pair_never_gives_a_negative_window").State);
    }

    /// <summary>
    /// The zone conversion refuses, and the reason reads in Trulic vocabulary.
    /// The claim is a tautology, so nothing but the encoder's own decline can
    /// produce this outcome.
    /// </summary>
    [Fact]
    public void TheZoneConversion_StillRefuses()
    {
        var run = Run();
        var proof = Single(run, "one_instant_and_one_zone_give_one_civil_day");

        Assert.Equal(VerificationState.Refused, proof.State);
        Assert.Contains("`Zone` carries a table", proof.Message!, StringComparison.Ordinal);
        Assert.Contains("linear integer arithmetic", proof.Message!, StringComparison.Ordinal);
        // A reason naming a Z3 sort names a machine the author never wrote.
        Assert.DoesNotContain("Sort", proof.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// A civil component is an unconstrained uninterpreted function. So a TRUE
    /// claim over one reports a counter-example, and the build fails. Measured
    /// identical at `84a812c`, so the sort change did not cause it.
    /// </summary>
    [Fact(Skip = "Requires #827: a civil component carries no domain, so a true claim reports a false counter-example")]
    public void ACivilComponent_IsNotFalsifiable()
    {
        File.WriteAllText(Path.Combine(_tempDir, "year.trulic"), """
            module Test.Year

            pure YearOf(d: Date): Integer
              verify "the year" { ("2026-02-12") == 2026 }
              proof "a year is positive" forall (d) {
                (d) >= 1
              }
            {
              return d.Year;
            }
            """);
        var run = VerifyRunner.Run(_tempDir);

        // Refused or Verified. Never Failed: the encoder found no defect, it
        // has no model of the member.
        Assert.NotEqual(VerificationState.Failed, Single(run, "a_year_is_positive").State);
    }

    /// <summary>
    /// The claim this file carried before #796 inverted it. It needs a
    /// non-negative window, and no <c>Duration</c> literal the proof tier
    /// encodes exists to state one.
    /// <para>
    /// The floor is a parameter, not a literal. A shifted instant is checked
    /// against the `Instant` range, so `inactivity >= "PT0S"` alone leaves the
    /// result free to fall below `DateTime.MinValue` and the proof refuses. The
    /// cap is what makes the claim true, and only the literal is blocked.
    /// </para>
    /// </summary>
    [Fact(Skip = "Requires #828: no time literal is encoded, so a `where` clause over a window fails the build")]
    public void ABoundedWindow_Discharges()
    {
        File.WriteAllText(Path.Combine(_tempDir, "bounded.trulic"), """
            module Test.Bounded

            pure Cutoff(now: Instant, inactivity: Duration, floor: Instant): Instant
              verify "180 days before the reference instant" {
                ("2026-08-01T00:00:00Z", "180.00:00:00", "2000-01-01T00:00:00Z") == "2026-02-02T00:00:00Z"
              }
              proof "the cutoff is never after the reference instant" forall (now, inactivity, floor)
                  where ((inactivity >= "PT0S") && ((floor <= now) && (inactivity <= (now - floor)))) {
                (now, inactivity, floor) <= now
              }
            {
              return now - inactivity;
            }
            """);
        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "the_cutoff_is_never_after_the_reference_instant").State);
    }

    private static VerificationResult Single(VerifyRun run, string entryFragment)
    {
        var matches = run.Results
            .Where(r => r.EntryName.Contains(entryFragment, StringComparison.Ordinal))
            .ToList();
        Assert.True(matches.Count == 1,
            $"expected one result whose name carries '{entryFragment}':\n" + Dump(run));
        return matches[0];
    }

    private static string Dump(VerifyRun run) =>
        string.Join("\n",
            run.Diagnostics.Select(d => $"  DIAG {d.Code}: {d.Message}")
                .Concat(run.Results.Select(r =>
                    $"  RES {r.EntryName} claim={r.Claim} = {r.State} ({r.Message})")));
}
