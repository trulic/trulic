using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E.Runtime;

/// <summary>
/// The laws <c>TrulicCalendar</c> holds, swept rather than sampled (#798,
/// ADR-0029).
/// <para>
/// A calendar shift has no closed form to check an answer against, so each
/// claim here is a PROPERTY over a swept domain instead of a table of expected
/// values. The domain runs across a leap year and its neighbours, so 29
/// February is an ordinary member of it rather than a special case somebody
/// remembered to add.
/// </para>
/// <para>
/// These are RUNTIME laws. The language surface — which member rejects, which
/// clamps, and what each one lowers to — is <c>TemporalMemberTableTests</c>'
/// and the <c>probes/798-*</c> corpus's.
/// </para>
/// </summary>
public class CalendarShiftLawTests
{
    /// <summary>
    /// Every day from 2023 through 2026 inclusive: two common years, a leap
    /// year, and the year after it. 1,461 days.
    /// </summary>
    private static IEnumerable<System.DateTime> EveryDay()
    {
        for (var day = new System.DateTime(2023, 1, 1); day.Year <= 2026; day = day.AddDays(1))
            yield return day;
    }

    /// <summary>
    /// The times of day the sweep crosses every date with — midnight, a working
    /// hour, and the last second of the day.
    /// <para>
    /// TIME OF DAY IS A DIMENSION, not a detail. The <c>LocalDateTime</c> receiver
    /// introduced it: <see cref="TrulicCalendar.Between"/> reads the date and
    /// nothing else, while <see cref="TrulicCalendar.Clamp"/> keeps the
    /// RECEIVER's time. Each half is measured on its own below, and their
    /// COMPOSITION is where they disagree — which a sweep at one time of day
    /// cannot see, because every pair in it shares that time.
    /// </para>
    /// </summary>
    private static readonly TimeSpan[] TimesOfDay =
        [TimeSpan.Zero, new TimeSpan(9, 0, 0), new TimeSpan(23, 59, 59)];

    /// <summary>Every day crossed with every time of day: the labels a
    /// <c>LocalDateTime</c> receiver actually ranges over.</summary>
    private static IEnumerable<System.DateTime> EveryLabel() =>
        EveryDay().SelectMany(day => TimesOfDay.Select(time => day + time));

    /// <summary>The day offsets the round trip is measured over — inside a
    /// month, across one, across a year, and in both directions.</summary>
    private static readonly int[] Offsets =
        [-800, -366, -365, -60, -31, -30, -29, -1, 0, 1, 28, 29, 30, 31, 59, 365, 366, 800];

    /// <summary>The month offsets the shift is measured over, two years either
    /// way plus the boundaries.</summary>
    private static readonly int[] MonthOffsets =
        [-24, -13, -12, -11, -2, -1, 0, 1, 2, 11, 12, 13, 24];

    /// <summary>
    /// THE round trip: the span from one label to another, applied to the
    /// first, lands on the second's CALENDAR DAY. This is what makes
    /// <c>calendarDurationUntil</c> and <c>plusClamping</c> a pair rather than
    /// two unrelated members.
    /// <para>
    /// The day and not the label, because a calendar span carries no time of
    /// day: the span is measured from the two dates and the shift keeps the
    /// RECEIVER's time. On a <c>Date</c> there is no time to keep and the law
    /// is <c>a.plusClamping(a.calendarDurationUntil(b))</c> is <c>b</c>. On a
    /// <c>LocalDateTime</c> the composition lands on <c>b</c>'s date wearing
    /// <c>a</c>'s clock, and
    /// <see cref="TheRoundTrip_LandsOnTheSecondsDateWearingTheFirstsClock"/> is
    /// the cell that says so.
    /// </para>
    /// <para>
    /// Stated over <c>Clamp</c> and not over <c>Plus</c>, because the span
    /// <c>Between</c> gives can name a day the intermediate month does not
    /// have — <c>31 January</c> to <c>28 February</c> is one month, and one
    /// month from 31 January names nothing.
    /// <see cref="TheRoundTrip_DoesNotHoldForTheRejectingMember"/> keeps that
    /// difference a measurement.
    /// </para>
    /// </summary>
    [Fact]
    public void EverySpanBetweenTwoLabels_TakesTheFirstToTheSecondsDay()
    {
        var broken = new List<string>();
        var pairs = 0;
        foreach (var from in EveryLabel())
        foreach (var offset in Offsets)
        foreach (var time in TimesOfDay)
        {
            pairs++;
            var to = from.Date.AddDays(offset) + time;
            var span = TrulicCalendar.Between(from, to);
            var back = TrulicCalendar.Clamp(from, span);
            if (back.Date != to.Date || back.TimeOfDay != from.TimeOfDay)
            {
                broken.Add($"{from:yyyy-MM-dd HH:mm:ss} -> {to:yyyy-MM-dd HH:mm:ss} gave {span}, "
                    + $"which lands on {back:yyyy-MM-dd HH:mm:ss}");
            }
        }

        Assert.True(broken.Count == 0,
            $"{broken.Count} of {pairs} pairs do not round-trip:\n  "
            + string.Join("\n  ", broken.Take(10)));
    }

    /// <summary>
    /// The composition of the two halves below, which is the cell neither of
    /// them covers. A <c>LocalDateTime</c> receiver does NOT round-trip to the
    /// argument: the span carries no clock, so the answer wears the receiver's.
    /// <para>
    /// Pinned as an inequality as well as an equality, so a claim that the
    /// round trip is unconditional cannot be written back into the docs without
    /// this failing.
    /// </para>
    /// </summary>
    [Fact]
    public void TheRoundTrip_LandsOnTheSecondsDateWearingTheFirstsClock()
    {
        var from = new System.DateTime(2026, 1, 15, 9, 0, 0);
        var to = new System.DateTime(2026, 2, 20, 17, 30, 0);

        var back = TrulicCalendar.Clamp(from, TrulicCalendar.Between(from, to));

        Assert.NotEqual(to, back);
        Assert.Equal(new System.DateTime(2026, 2, 20, 9, 0, 0), back);

        // A `Date` receiver carries no time of day, so for it the same
        // composition IS the identity the reference states.
        var day = new System.DateTime(2026, 1, 15);
        var otherDay = new System.DateTime(2026, 2, 20);
        Assert.Equal(otherDay, TrulicCalendar.Clamp(day, TrulicCalendar.Between(day, otherDay)));
    }

    /// <summary>
    /// The round trip is a claim about <c>Clamp</c> alone, and this is the
    /// measurement that says so rather than a sentence above. 31 January to 28
    /// February is one whole month, and one month from 31 January names no
    /// date.
    /// </summary>
    [Fact]
    public void TheRoundTrip_DoesNotHoldForTheRejectingMember()
    {
        var from = new System.DateTime(2026, 1, 31);
        var to = new System.DateTime(2026, 2, 28);

        var span = TrulicCalendar.Between(from, to);
        Assert.Equal(CalendarDuration.OfMonths(1), span);
        Assert.Equal(to, TrulicCalendar.Clamp(from, span));
        Assert.True(TrulicCalendar.Plus(from, span).IsError);
    }

    /// <summary>
    /// Both counts of a span carry ONE sign, so an author reading a rendered
    /// span never has to combine a positive month with a negative day.
    /// </summary>
    [Fact]
    public void EverySpan_CarriesOneSign()
    {
        var mixed = EveryLabel()
            .SelectMany(from => Offsets.Select(o => TrulicCalendar.Between(from, from.AddDays(o))))
            .Where(s => (s.Months > 0 && s.Days < 0) || (s.Months < 0 && s.Days > 0))
            .Take(10)
            .ToList();

        Assert.True(mixed.Count == 0,
            "spans carrying two signs: " + string.Join(", ", mixed));
    }

    /// <summary>
    /// The two members agree wherever the rejecting one answers, so the split
    /// between them is exactly the missing day and nothing else.
    /// </summary>
    [Fact]
    public void WhereTheRejectingMemberAnswers_ItAgreesWithTheClampingOne()
    {
        var disagreed = new List<string>();
        var refused = 0;
        foreach (var from in EveryLabel())
        foreach (var months in MonthOffsets)
        {
            var span = CalendarDuration.OfMonths(months);
            var strict = TrulicCalendar.Plus(from, span);
            var clamped = TrulicCalendar.Clamp(from, span);
            if (strict.IsError) { refused++; continue; }
            if (strict.Value != clamped)
                disagreed.Add($"{from:yyyy-MM-dd} + {span}: {strict.Value:yyyy-MM-dd} vs {clamped:yyyy-MM-dd}");
        }

        Assert.True(disagreed.Count == 0,
            "the two members disagree where both answer:\n  " + string.Join("\n  ", disagreed.Take(10)));
        // The sweep is not vacuous on the refusing side either: a domain in
        // which nothing refused would make the agreement above trivially true.
        Assert.True(refused > 0, "no shift in the swept domain named a missing day");
    }

    /// <summary>
    /// The rejecting member refuses EXACTLY when the shifted month is shorter
    /// than the day the label names. The expected side is computed from the
    /// host's own month lengths rather than read back from the runtime.
    /// </summary>
    [Fact]
    public void TheRejectingMember_RefusesExactlyTheDaysTheShiftedMonthLacks()
    {
        var wrong = new List<string>();
        foreach (var from in EveryLabel())
        foreach (var months in MonthOffsets)
        {
            var total = (from.Year * 12) + (from.Month - 1) + months;
            var year = total / 12;
            var month = (total % 12) + 1;
            var expected = from.Day > System.DateTime.DaysInMonth(year, month);

            if (TrulicCalendar.Plus(from, CalendarDuration.OfMonths(months)).IsError != expected)
                wrong.Add($"{from:yyyy-MM-dd} + {months} months");
        }

        Assert.True(wrong.Count == 0,
            "the refusal does not follow the shifted month's length:\n  "
            + string.Join("\n  ", wrong.Take(10)));
    }

    /// <summary>
    /// A span carries no time of day, so it moves the label's day and nothing
    /// else. The <c>LocalDateTime</c> receiver rests on this.
    /// </summary>
    [Fact]
    public void AShift_LeavesTheTimeOfDayAlone()
    {
        var label = new System.DateTime(2026, 1, 31, 23, 30, 17);
        foreach (var months in MonthOffsets)
        {
            var span = CalendarDuration.Of(0, months, 3);
            var shifted = TrulicCalendar.Clamp(label, span);
            Assert.Equal(label.TimeOfDay, shifted.TimeOfDay);
        }
    }

    /// <summary>
    /// A span measured over a time-of-day difference is a span of DAYS: the
    /// clock has no place in a calendar count. Without this, the
    /// <c>LocalDateTime</c> receiver's <c>calendarDurationUntil</c> could read a
    /// day that a partial day never completed.
    /// </summary>
    [Fact]
    public void ASpan_IgnoresTheTimeOfDay()
    {
        var from = new System.DateTime(2026, 1, 15, 23, 59, 59);
        var to = new System.DateTime(2026, 2, 16, 0, 0, 1);

        Assert.Equal(CalendarDuration.Of(0, 1, 1), TrulicCalendar.Between(from, to));
    }

    /// <summary>
    /// The order the two counts apply in, with BOTH orders computed — the
    /// counterfactual is what makes the order observable, so pinning only the
    /// answer taken would assert nothing about the choice.
    /// <para>
    /// The two orders land ONE DAY apart, in the same month of the same year:
    /// days-first moves 31 January to 30 January, and the month shift then has
    /// a day to spare where months-first had to clamp. December is not
    /// reachable by either order.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(2026, "2026-02-27", "2026-02-28")]
    [InlineData(2024, "2024-02-28", "2024-02-29")]
    public void MonthsApplyBeforeDays(int year, string monthsFirst, string daysFirst)
    {
        var label = new System.DateTime(year, 1, 31);
        var span = CalendarDuration.Of(0, 1, -1);

        Assert.Equal(System.DateTime.Parse(monthsFirst, Culture), TrulicCalendar.Clamp(label, span));
        Assert.Equal(System.DateTime.Parse(daysFirst, Culture), DaysBeforeMonths(label, span));
        Assert.NotEqual(monthsFirst, daysFirst);
    }

    private static readonly System.Globalization.CultureInfo Culture =
        System.Globalization.CultureInfo.InvariantCulture;

    /// <summary>
    /// The order <see cref="TrulicCalendar.Clamp"/> does NOT take, written here
    /// so the claim about the order is a difference between two computed
    /// answers rather than a sentence beside one of them.
    /// </summary>
    private static System.DateTime DaysBeforeMonths(System.DateTime label, CalendarDuration span)
    {
        var moved = label.AddDays(span.Days);
        var total = (moved.Year * 12L) + (moved.Month - 1) + span.Months;
        var year = (int)(total / 12);
        var month = (int)(total - (year * 12L) + 1);
        return new System.DateTime(year, month, Math.Min(moved.Day, System.DateTime.DaysInMonth(year, month)))
            .AddTicks(moved.Ticks % TimeSpan.TicksPerDay);
    }

    /// <summary>
    /// The two endorsed idioms compose into a trap. <c>Of(0, 1, -1)</c> is the
    /// end-of-period span, and the rejecting member tests the missing day
    /// BEFORE the day component is applied — so it refuses for a label whose
    /// asked-for answer exists.
    /// </summary>
    [Fact]
    public void TheEndOfPeriodSpan_RefusesUnderTheRejectingMemberWhereTheAnswerExists()
    {
        var span = CalendarDuration.Of(0, 1, -1);

        // 31 January: the month shift names 31 February, and 27 February — the
        // day the span asks for — is never reached.
        Assert.True(TrulicCalendar.Plus(new System.DateTime(2026, 1, 31), span).IsError);
        Assert.Equal(
            new System.DateTime(2026, 2, 27), TrulicCalendar.Clamp(new System.DateTime(2026, 1, 31), span));

        var refused = EveryDay().Count(day => TrulicCalendar.Plus(day, span).IsError);
        Assert.True(refused > 0,
            "no start day in the swept domain refuses the end-of-period span, so the trap this "
            + "pins is not reachable and the reference should stop naming it");
    }

    /// <summary>
    /// <c>plusClamping</c> is NOT additive: shifting twice by one month is not
    /// shifting once by two. Clamping loses the day, and the second shift has
    /// no way back to it.
    /// </summary>
    [Fact]
    public void AClampingShift_IsNotAdditive()
    {
        var start = new System.DateTime(2023, 1, 29);
        Assert.Equal(
            new System.DateTime(2023, 3, 28),
            TrulicCalendar.Clamp(
                TrulicCalendar.Clamp(start, CalendarDuration.OfMonths(1)),
                CalendarDuration.OfMonths(1)));
        Assert.Equal(
            new System.DateTime(2023, 3, 29),
            TrulicCalendar.Clamp(start, CalendarDuration.OfMonths(2)));

        Assert.True(StepwiseDiffersFromDirect() > 0,
            "no label in the swept domain distinguishes a stepwise shift from a direct one, so "
            + "the reference's claim that the two differ has no witness");
    }

    /// <summary>The labels and month counts where two shifts of <c>n</c> months
    /// do not agree with one shift of <c>2n</c>.</summary>
    private static int StepwiseDiffersFromDirect() =>
        EveryLabel().SelectMany(_ => MonthOffsets, (label, months) => (label, months))
            .Count(c =>
                TrulicCalendar.Clamp(
                    TrulicCalendar.Clamp(c.label, CalendarDuration.OfMonths(c.months)),
                    CalendarDuration.OfMonths(c.months))
                != TrulicCalendar.Clamp(c.label, CalendarDuration.OfMonths(2L * c.months)));

    /// <summary>
    /// <c>plusClamping</c> is NOT invertible: a shift forward and the same
    /// shift back does not return the label it started from.
    /// </summary>
    [Fact]
    public void AClampingShift_IsNotInvertible()
    {
        var start = new System.DateTime(2023, 1, 29);
        var there = TrulicCalendar.Clamp(start, CalendarDuration.OfMonths(1));
        Assert.Equal(
            new System.DateTime(2023, 1, 28), TrulicCalendar.Clamp(there, CalendarDuration.OfMonths(-1)));

        var lost = EveryLabel().SelectMany(_ => MonthOffsets, (label, months) => (label, months))
            .Count(c => TrulicCalendar.Clamp(
                TrulicCalendar.Clamp(c.label, CalendarDuration.OfMonths(c.months)),
                CalendarDuration.OfMonths(-c.months)) != c.label);
        Assert.True(lost > 0,
            "no label in the swept domain fails to return, so the reference's claim that the "
            + "member is not invertible has no witness");
    }

    /// <summary>
    /// <c>calendarDurationUntil</c> is NOT antisymmetric: the span back is not
    /// the span out negated, because each is measured from its own start.
    /// </summary>
    [Fact]
    public void ASpanBetweenTwoDays_IsNotTheNegationOfTheSpanBack()
    {
        var from = new System.DateTime(2023, 1, 1);
        var to = new System.DateTime(2022, 11, 2);
        Assert.Equal(CalendarDuration.Of(0, -1, -29), TrulicCalendar.Between(from, to));
        Assert.Equal(CalendarDuration.Of(0, 1, 30), TrulicCalendar.Between(to, from));

        var asymmetric = EveryDay().SelectMany(_ => Offsets, (day, offset) => (day, offset))
            .Count(c =>
            {
                var other = c.day.AddDays(c.offset);
                var there = TrulicCalendar.Between(c.day, other);
                var back = TrulicCalendar.Between(other, c.day);
                return there.Months != -back.Months || there.Days != -back.Days;
            });
        Assert.True(asymmetric > 0,
            "no pair in the swept domain breaks antisymmetry, so the reference's claim that it "
            + "does not hold has no witness");
    }

    /// <summary>
    /// A year is twelve months, so the two spellings of one span are one value.
    /// </summary>
    [Fact]
    public void AYearIsTwelveMonths()
    {
        Assert.Equal(CalendarDuration.OfMonths(12), CalendarDuration.Of(1, 0, 0));
        Assert.Equal(CalendarDuration.OfMonths(14), CalendarDuration.Of(1, 2, 0));
        Assert.Equal(CalendarDuration.OfMonths(-14), CalendarDuration.Of(-1, -2, 0));
    }

    /// <summary>
    /// The rendered span, which is what <c>.Text</c> gives a rule and a
    /// document. Years come back out of the month count, a zero span is
    /// <c>P0D</c> rather than a bare <c>P</c>, and EACH COMPONENT carries its
    /// own sign.
    /// <para>
    /// The last two rows are the ones the name is about. Per-component signs
    /// are <c>java.time.Period</c>'s extension rather than ISO 8601, which puts
    /// one sign before the <c>P</c>, so <c>P1M-1D</c> — the end-of-period span
    /// the reference holds up — is not an ISO 8601 duration.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(0, 0, 0, "P0D")]
    [InlineData(0, 1, 0, "P1M")]
    [InlineData(0, 0, 3, "P3D")]
    [InlineData(1, 2, 3, "P1Y2M3D")]
    [InlineData(0, 14, 0, "P1Y2M")]
    [InlineData(-1, -2, -3, "P-1Y-2M-3D")]
    [InlineData(0, 1, -1, "P1M-1D")]
    [InlineData(0, -14, 0, "P-1Y-2M")]
    public void ASpan_RendersEachComponentWithItsOwnSign(
        long years, long months, long days, string text) =>
        Assert.Equal(text, CalendarDuration.Of(years, months, days).ToString());

    /// <summary>A year is twelve months, so the shorthand and the count are one
    /// value.</summary>
    [Fact]
    public void AYearSpan_IsTwelveMonths()
    {
        Assert.Equal(CalendarDuration.OfMonths(12), CalendarDuration.OfYears(1));
        Assert.Equal(CalendarDuration.Of(-3, 0, 0), CalendarDuration.OfYears(-3));
    }

    /// <summary>
    /// A shift past the host's range is a DEFECT, not a rejection kind, and it
    /// throws where the host's own arithmetic would (ADR-0009). Stated so the
    /// choice is a measurement rather than an omission.
    /// <para>
    /// Every overflow path says so in this language's words. The MONTH path
    /// reports the year it left the range at, never the month count: a count
    /// of 1 rendered as the "actual value" reads as the offending number and
    /// is not. The DAY path and the CONSTRUCTION path each had the host's own
    /// text, which names neither a Trulic type nor a Trulic member.
    /// </para>
    /// </summary>
    [Fact]
    public void AShiftOutsideTheHostRange_ThrowsInThisLanguagesWords()
    {
        var months = Assert.Throws<ArgumentOutOfRangeException>(
            () => TrulicCalendar.Clamp(new System.DateTime(9999, 12, 31), CalendarDuration.OfMonths(1)));
        Assert.Contains("calendar label", months.Message, StringComparison.Ordinal);
        // The year it left the range at, not the count of months it shifted by.
        Assert.Equal(10000L, months.ActualValue);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => TrulicCalendar.Clamp(new System.DateTime(1, 1, 1), CalendarDuration.OfMonths(-1)));

        var days = Assert.Throws<ArgumentOutOfRangeException>(
            () => TrulicCalendar.Clamp(new System.DateTime(9999, 12, 31), CalendarDuration.OfDays(1)));
        Assert.Contains("calendar label", days.Message, StringComparison.Ordinal);
        Assert.Equal(1L, days.ActualValue);

        var construction = Assert.Throws<OverflowException>(
            () => CalendarDuration.Of(long.MaxValue, 1, 0));
        Assert.Contains("`CalendarDuration`", construction.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A month count so large that the total month number overflows is caught
    /// rather than wrapped. Unchecked, the wrap lands on an ordinary year and
    /// the shift ANSWERS — a wrong label out of a total member.
    /// </summary>
    [Fact]
    public void AMonthCountThatOverflowsTheTotal_Throws()
    {
        Assert.Throws<OverflowException>(
            () => TrulicCalendar.Clamp(
                new System.DateTime(2026, 1, 15), CalendarDuration.OfMonths(long.MaxValue)));
    }

    /// <summary>
    /// The month shift's division rounds toward zero, and the years 1 to 9999
    /// are why that is enough: a total month number below zero names a year of
    /// zero or less under either rounding, and the range check refuses both.
    /// So no input distinguishes them.
    /// </summary>
    [Theory]
    [InlineData(1, 1, 1, -1)]
    [InlineData(1, 1, 1, -12)]
    [InlineData(1, 6, 1, -6)]
    [InlineData(1, 1, 1, -13)]
    public void AShiftBackPastYearOne_Throws(int year, int month, int day, int months)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => TrulicCalendar.Clamp(
                new System.DateTime(year, month, day), CalendarDuration.OfMonths(months)));
    }
}
