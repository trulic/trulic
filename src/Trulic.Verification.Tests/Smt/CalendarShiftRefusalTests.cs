using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The proof tier over a calendar shift (#798, ADR-0029).
/// <para>
/// The PAIR is the provability split, and that is why there are two duration
/// types. A <c>Duration</c> is an exact count of ticks, so timeline arithmetic
/// over one is linear integer arithmetic and discharges. A
/// <c>CalendarDuration</c> carries months, and a month is not a fixed number of
/// days, so no linear term gives the shifted label — the encoder REFUSES rather
/// than pretending (design-philosophy §6).
/// </para>
/// <para>
/// Every claim here is measured against its own DIFFERENTIAL. A refusal alone
/// says nothing: a tier that refused every temporal proof would look identical.
/// So each refusal sits beside a <c>daysUntil</c> claim over the same fixture
/// that DISCHARGES.
/// </para>
/// </summary>
public class CalendarShiftRefusalTests : IDisposable
{
    /// <summary>The three members a calendar span reaches, and the fixture body
    /// each one needs. Every row rejects or takes a span, so each is written
    /// out rather than derived from one shape.</summary>
    public static TheoryData<string, string, string> ShiftingRules() => new()
    {
        {
            "plus",
            "shifted_day",
            """
            pure Shift(a: Date, s: CalendarDuration): Date
              rejects CalendarShiftFault
              verify "the shift, and the day the shifted month does not have" {
                (Date("2026-01-15"), CalendarDuration.Months(1)) == Date("2026-02-15")
                (Date("2026-01-31"), CalendarDuration.Months(1))
                  rejects CalendarShiftFault.NoSuchDayInMonth
              }
              verify "a shifted day is on or after the day it shifted from" forall (a, s) {
                (a, s) >= a
              }
            {
              return a.plus(s);
            }
            """
        },
        {
            "plusClamping",
            "shifted_day",
            """
            pure Shift(a: Date, s: CalendarDuration): Date
              verify "a short month takes the last day it has" {
                (Date("2026-01-31"), CalendarDuration.Months(1)) == Date("2026-02-28")
              }
              verify "a shifted day is on or after the day it shifted from" forall (a, s) {
                (a, s) >= a
              }
            {
              return a.plusClamping(s);
            }
            """
        },
        {
            "calendarDurationUntil",
            "a_span_is_itself",
            """
            pure Span(a: Date, b: Date): CalendarDuration
              verify "three days apart" {
                (Date("2026-01-15"), Date("2026-01-18")) == Date("2026-01-15").calendarDurationUntil(Date("2026-01-18"))
              }
              verify "a span is itself" forall (a, b) {
                (a, b) == a.calendarDurationUntil(b)
              }
            {
              return a.calendarDurationUntil(b);
            }
            """
        },
    };

    /// <summary>
    /// The proof REFUSES, and the refusal speaks Trulic. It names the type the
    /// author wrote and never the solver's sort: an author who reads
    /// "Uninterpreted" has been handed the encoder's vocabulary for a decision
    /// the language made.
    /// </summary>
    [Theory]
    [MemberData(nameof(ShiftingRules))]
    public void AProofOverACalendarShift_IsRefusedInTrulicVocabulary(
        string member, string claim, string rule)
    {
        var run = Run("module Test.CalendarProof\n\n" + rule + "\n");

        var result = Single(run, claim);
        Assert.Equal(VerificationState.Refused, result.State);

        Assert.Contains($"`{member}`", result.Message!, StringComparison.Ordinal);
        Assert.Contains("`CalendarDuration`", result.Message!, StringComparison.Ordinal);

        foreach (var sortName in new[] { "Uninterpreted", "IntSort", "SeqSort", "BoolSort" })
        {
            Assert.False(
                result.Message!.Contains(sortName, StringComparison.Ordinal),
                $"the refusal for `{member}` leaks the SMT sort name '{sortName}':\n  "
                + result.Message);
        }
    }

    /// <summary>
    /// The DIFFERENTIAL, and the whole reason the model carries two duration
    /// types. The same shape of claim over <c>Date.daysUntil</c> — the day
    /// count #796 put on <c>IntSort</c> — discharges. Without this row the
    /// refusals above would be satisfied by a tier that refused everything.
    /// </summary>
    [Fact]
    public void TheSameShapeOfClaim_OverADayCount_Discharges()
    {
        var run = Run("""
            module Test.CalendarProof

            pure Ahead(a: Date, b: Date): Boolean
              verify "a later day is ahead" {
                (Date("2026-01-15"), Date("2026-01-18")) == true
              }
              verify "a day count is ahead exactly when the count is positive" forall (a, b) {
                (a, b) == (a.daysUntil(b) > 0)
              }
            {
              return a.daysUntil(b) > 0;
            }
            """);

        Assert.Equal(
            VerificationState.Verified, Single(run, "a_day_count_is_ahead").State);
    }

    /// <summary>
    /// The second half of the split, on the other type. A <c>Duration</c> is an
    /// exact count of ticks, so a window claim over an <c>Instant</c>
    /// discharges — which is what makes the refusal above a statement about
    /// months rather than about time.
    /// </summary>
    [Fact]
    public void TheSameShapeOfClaim_OverAnExactWindow_Discharges()
    {
        var run = Run("""
            module Test.CalendarProof

            pure Window(a: Instant, b: Instant): Duration
              verify "one hour" {
                ("2026-08-01T00:00:00Z", "2026-08-01T01:00:00Z") == "PT1H"
              }
              verify "a window never runs backwards" forall (a, b) where a <= b {
                (a, b) >= b - b
              }
            {
              return b - a;
            }
            """);

        Assert.Equal(
            VerificationState.Verified, Single(run, "never_runs_backwards").State);
    }

    private readonly List<string> _dirs = new();

    private VerifyRun Run(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-calendar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "module.trulic"), source);
        return VerifyRunner.Run(dir);
    }

    /// <summary>The one result whose name carries the fragment, so a fixture
    /// that stopped producing it fails here rather than being filtered
    /// away.</summary>
    private static VerificationResult Single(VerifyRun run, string entryFragment)
    {
        var matches = run.Results
            .Where(r => r.EntryName.Contains(entryFragment, StringComparison.Ordinal))
            .ToList();
        Assert.True(matches.Count == 1,
            $"expected one result whose name carries '{entryFragment}':\n"
            + string.Join("\n", run.Results.Select(r => $"  {r.EntryName} = {r.State} ({r.Message})")));
        return matches[0];
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        GC.SuppressFinalize(this);
    }
}
