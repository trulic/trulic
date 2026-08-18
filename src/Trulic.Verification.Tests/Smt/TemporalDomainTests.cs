using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The timeline domains the encoder assumes, and the discharge they buy (#796,
/// ADR-0029).
/// <para>
/// The EXPECTED side is recomputed from the host type on every run. The actual
/// side comes from the encoder's table. A hand-written pair of numbers would
/// pin whatever was typed the day it was typed.
/// </para>
/// </summary>
public class TemporalDomainTests : IDisposable
{
    private static readonly long EpochTicks =
        new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    private static readonly int EpochDay = new DateOnly(1970, 1, 1).DayNumber;

    public static TheoryData<string, long, long> Domains() => new()
    {
        // Ticks from the epoch, so the epoch itself is zero.
        { "Instant", DateTime.MinValue.Ticks - EpochTicks, DateTime.MaxValue.Ticks - EpochTicks },
        { "DateTime", DateTime.MinValue.Ticks - EpochTicks, DateTime.MaxValue.Ticks - EpochTicks },
        // Days from the epoch day.
        { "Date", DateOnly.MinValue.DayNumber - EpochDay, DateOnly.MaxValue.DayNumber - EpochDay },
        // Ticks from midnight.
        { "Time", TimeOnly.MinValue.Ticks, TimeOnly.MaxValue.Ticks },
    };

    [Theory]
    [MemberData(nameof(Domains))]
    public void EveryTimelineName_CarriesTheHostRange(string typeName, long min, long max)
    {
        var domain = Trulic.Verification.Smt.SmtTypeMapping.TemporalDomain(typeName);
        Assert.NotNull(domain);
        Assert.Equal((min, max), (domain!.Value.Min, domain.Value.Max));
    }

    /// <summary>
    /// <c>Duration</c> and the two uninterpreted names carry no domain row. A
    /// <c>TimeSpan</c> spans the whole <c>Int64</c> tick range, so its domain IS
    /// the width bound the encoder already asserts.
    /// </summary>
    [Theory]
    [InlineData("Duration")]
    [InlineData("CalendarDuration")]
    [InlineData("Zone")]
    [InlineData("Integer")]
    [InlineData("String")]
    public void EveryOtherName_CarriesNoDomain(string typeName) =>
        Assert.Null(Trulic.Verification.Smt.SmtTypeMapping.TemporalDomain(typeName));

    /// <summary>
    /// The domain is what makes the discharge possible, and this is the
    /// differential that shows it. The same claim over two <c>Integer</c>
    /// parameters refuses on reachable overflow. An <c>Integer</c> spans the
    /// whole <c>Int64</c> range, and their difference does not.
    /// </summary>
    [Fact]
    public void TheDomain_IsWhatTurnsTheOverflowRefusalIntoADischarge()
    {
        var bounded = Run("""
            module Test.Bounded

            pure Between(a: Instant, b: Instant): Duration
              verify "one hour" {
                ("2026-08-01T00:00:00Z", "2026-08-01T01:00:00Z") == "PT1H"
              }
              proof "an ordered pair never gives a negative window" forall (a, b) where a <= b {
                (a, b) >= b - b
              }
            {
              return b - a;
            }
            """);

        var unbounded = Run("""
            module Test.Unbounded

            pure Between(a: Integer, b: Integer): Integer
              verify "one" {
                (1, 2) == 1
              }
              proof "an ordered pair never gives a negative difference" forall (a, b) where a <= b {
                (a, b) >= b - b
              }
            {
              return b - a;
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(bounded, "an_ordered_pair_never_gives_a_negative_window").State);

        var integers = Single(unbounded, "an_ordered_pair_never_gives_a_negative_difference");
        Assert.Equal(VerificationState.Refused, integers.State);
        Assert.Contains("overflow is reachable", integers.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The <c>Date</c> row carries its own weight. A day count is a plain
    /// subtraction and needs no bound. Arithmetic OVER one is tracked. Without
    /// the row Z3 reads the two day numbers as unbounded integers. It then
    /// refuses the product on a reachable overflow.
    /// </summary>
    [Fact]
    public void TheDateDomain_LetsArithmeticOverADayCountDischarge()
    {
        var run = Run("""
            module Test.DoubleDays

            pure DoubleDays(a: Date, b: Date): Integer
              verify "twice the day count" {
                ("2026-01-01", "2026-01-04") == 6
              }
              proof "an ordered pair never counts backwards" forall (a, b) where a <= b {
                (a, b) >= 0
              }
            {
              return a.daysUntil(b) * 2;
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "an_ordered_pair_never_counts_backwards").State);
    }

    /// <summary>
    /// The obligation side of the same table. The input side assumes the host
    /// range, so this half must SPEND it: an `Instant` that a window moves past
    /// `DateTime.MaxValue` throws `ArgumentOutOfRangeException`, and `checked`
    /// does not see it — `DateTimeOffset.op_Addition` is not a checked operator.
    /// Reading the obligation at the `Int64` range made this claim `Verified`
    /// (#796). A one-day window against a sentinel then threw inside the proven
    /// domain.
    /// </summary>
    [Fact]
    public void AShiftThatCanLeaveTheHostRange_IsRefused()
    {
        var run = Run("""
            module Test.Shift

            pure Shift(at: Instant, a: Instant, b: Instant): Instant
              verify "a zero window leaves the instant alone" {
                ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
              }
              proof "shifting by a non-negative window never moves back" forall (at, a, b) where a <= b {
                (at, a, b) >= at
              }
            {
              return at + (b - a);
            }
            """);

        var result = Single(run, "shifting_by_a_non_negative_window_never_moves_back");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains("overflow is reachable", result.Message!, StringComparison.Ordinal);
        // The hint names the timeline, not `Int64`. An author told to bound an
        // `Int64` reads a range 34x too wide and bounds the wrong thing.
        Assert.Contains("Instant range", result.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The refusal above is a real one, not a blanket. Cap the shift against
    /// another `Instant` input and the same body discharges — the cap carries
    /// the host range, so the sum inherits it.
    /// </summary>
    [Fact]
    public void ACappedShift_StillDischarges()
    {
        var run = Run("""
            module Test.Capped

            pure Shift(at: Instant, a: Instant, b: Instant, cap: Instant): Instant
              verify "a zero window leaves the instant alone" {
                ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2030-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
              }
              proof "a capped window never leaves the timeline" forall (at, a, b, cap) where ((a <= b) && ((at <= cap) && ((b - a) <= (cap - at)))) {
                (at, a, b, cap) >= at
              }
            {
              return at + (b - a);
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "a_capped_window_never_leaves_the_timeline").State);
    }

    /// <summary>
    /// The obligation is keyed on the RESULT type. `Instant - Instant` yields a
    /// `Duration`, whose true range IS the whole `Int64` tick span, so narrowing
    /// by the operands would refuse a window no run can overflow. The claim is
    /// about the DIFFERENCE, so only the result arm can carry it.
    /// </summary>
    [Fact]
    public void ADifferenceOfTwoInstants_KeepsTheWholeInt64Range()
    {
        var run = Run("""
            module Test.Window

            pure Window(a: Instant, b: Instant): Duration
              verify "one hour" {
                ("2026-08-01T00:00:00Z", "2026-08-01T01:00:00Z") == "PT1H"
              }
              proof "a window doubled stays a window" forall (a, b) where a <= b {
                (a, b) >= b - b
              }
            {
              return (b - a) + (b - a);
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "a_window_doubled_stays_a_window").State);
    }

    /// <summary>
    /// The other direction of the same asymmetry. This claim holds for every
    /// pair of `Date` values the host can build. With the domain assumed only
    /// for defect-freedom the goal quantified over unbounded ℤ, and the build
    /// failed on a day number ten thousand years before `DateOnly.MinValue`.
    /// </summary>
    [Fact]
    public void AClaimOverTheWholeDateSpan_DoesNotFailOnAnUnreachableDay()
    {
        var run = Run("""
            module Test.Span

            pure Span(a: Date, b: Date): Integer
              verify "one day apart" {
                ("2026-01-01", "2026-01-02") == 1
              }
              proof "the day gap never exceeds the calendar span" forall (a, b) {
                (a, b) <= 3652058
              }
            {
              return a.daysUntil(b);
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "the_day_gap_never_exceeds_the_calendar_span").State);
    }

    /// <summary>
    /// The goal-side assumption bounds the DOMAIN, and it does not excuse a
    /// false claim inside it. One day narrower than the span is false, and the
    /// counter-example must be a pair of real day numbers.
    /// </summary>
    [Fact]
    public void AClaimOneDayShortOfTheSpan_StillFails()
    {
        var run = Run("""
            module Test.SpanShort

            pure Span(a: Date, b: Date): Integer
              verify "one day apart" {
                ("2026-01-01", "2026-01-02") == 1
              }
              proof "the day gap never reaches the calendar span" forall (a, b) {
                (a, b) <= 3652057
              }
            {
              return a.daysUntil(b);
            }
            """);

        var result = Single(run, "the_day_gap_never_reaches_the_calendar_span");
        Assert.Equal(VerificationState.Failed, result.State);
    }

    /// <summary>
    /// A FALSE claim over a timeline row. The other tests here assert
    /// `Verified` or `Refused`, so nothing re-checked that the tier can still
    /// disprove a claim now that the timeline names carry `IntSort`. A day
    /// count is negative when the pair is out of order.
    /// </summary>
    [Fact]
    public void AFalseDayCountClaim_Fails()
    {
        var run = Run("""
            module Test.FalseDays

            pure Days(a: Date, b: Date): Integer
              verify "one day apart" {
                ("2026-01-01", "2026-01-02") == 1
              }
              proof "a day count is never negative" forall (a, b) {
                (a, b) >= 0
              }
            {
              return a.daysUntil(b);
            }
            """);

        var result = Single(run, "a_day_count_is_never_negative");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Contains("counter-example", result.Message!, StringComparison.Ordinal);
    }

    private readonly List<string> _dirs = new();

    private VerifyRun Run(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-domain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "module.trulic"), source);
        return VerifyRunner.Run(dir);
    }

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
