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
    private static IEnumerable<DateTime> EveryDay()
    {
        for (var day = new DateTime(2023, 1, 1); day.Year <= 2026; day = day.AddDays(1))
            yield return day;
    }

    /// <summary>The day offsets the round trip is measured over — inside a
    /// month, across one, across a year, and in both directions.</summary>
    private static readonly int[] Offsets =
        [-800, -366, -365, -60, -31, -30, -29, -1, 0, 1, 28, 29, 30, 31, 59, 365, 366, 800];

    /// <summary>The month offsets the shift is measured over, two years either
    /// way plus the boundaries.</summary>
    private static readonly int[] MonthOffsets =
        [-24, -13, -12, -11, -2, -1, 0, 1, 2, 11, 12, 13, 24];

    /// <summary>
    /// THE round trip: the span from one day to another, applied to the first,
    /// gives the second. This is what makes
    /// <c>Date.calendarDurationUntil</c> and <c>Date.plusClamping</c> a pair
    /// rather than two unrelated members.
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
    public void EverySpanBetweenTwoDays_TakesTheFirstDayToTheSecond()
    {
        var broken = new List<string>();
        foreach (var from in EveryDay())
        foreach (var offset in Offsets)
        {
            var to = from.AddDays(offset);
            var span = TrulicCalendar.Between(from, to);
            var back = TrulicCalendar.Clamp(from, span);
            if (back != to) broken.Add($"{from:yyyy-MM-dd} -> {to:yyyy-MM-dd} gave {span}, "
                + $"which lands on {back:yyyy-MM-dd}");
        }

        Assert.True(broken.Count == 0,
            $"{broken.Count} of {EveryDay().Count() * Offsets.Length} pairs do not round-trip:\n  "
            + string.Join("\n  ", broken.Take(10)));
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
        var from = new DateTime(2026, 1, 31);
        var to = new DateTime(2026, 2, 28);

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
        var mixed = EveryDay()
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
        foreach (var from in EveryDay())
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
        foreach (var from in EveryDay())
        foreach (var months in MonthOffsets)
        {
            var total = (from.Year * 12) + (from.Month - 1) + months;
            var year = total / 12;
            var month = (total % 12) + 1;
            var expected = from.Day > DateTime.DaysInMonth(year, month);

            if (TrulicCalendar.Plus(from, CalendarDuration.OfMonths(months)).IsError != expected)
                wrong.Add($"{from:yyyy-MM-dd} + {months} months");
        }

        Assert.True(wrong.Count == 0,
            "the refusal does not follow the shifted month's length:\n  "
            + string.Join("\n  ", wrong.Take(10)));
    }

    /// <summary>
    /// A span carries no time of day, so it moves the label's day and nothing
    /// else. The <c>DateTime</c> receiver rests on this.
    /// </summary>
    [Fact]
    public void AShift_LeavesTheTimeOfDayAlone()
    {
        var label = new DateTime(2026, 1, 31, 23, 30, 17);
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
    /// <c>DateTime</c> receiver's <c>calendarDurationUntil</c> could read a
    /// day that a partial day never completed.
    /// </summary>
    [Fact]
    public void ASpan_IgnoresTheTimeOfDay()
    {
        var from = new DateTime(2026, 1, 15, 23, 59, 59);
        var to = new DateTime(2026, 2, 16, 0, 0, 1);

        Assert.Equal(CalendarDuration.Of(0, 1, 1), TrulicCalendar.Between(from, to));
    }

    /// <summary>
    /// The order the two counts apply in, measured on the pair that separates
    /// them. Days first would give 30 or 31 December of the wrong month.
    /// </summary>
    [Fact]
    public void MonthsApplyBeforeDays()
    {
        Assert.Equal(
            new DateTime(2026, 2, 27),
            TrulicCalendar.Clamp(new DateTime(2026, 1, 31), CalendarDuration.Of(0, 1, -1)));

        Assert.Equal(
            new DateTime(2024, 2, 28),
            TrulicCalendar.Clamp(new DateTime(2024, 1, 31), CalendarDuration.Of(0, 1, -1)));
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
    /// The rendered span, which is what <c>.text</c> gives a rule and a
    /// document. Years come back out of the month count, and a zero span is
    /// <c>P0D</c> rather than a bare <c>P</c>.
    /// </summary>
    [Theory]
    [InlineData(0, 0, 0, "P0D")]
    [InlineData(0, 1, 0, "P1M")]
    [InlineData(0, 0, 3, "P3D")]
    [InlineData(1, 2, 3, "P1Y2M3D")]
    [InlineData(0, 14, 0, "P1Y2M")]
    [InlineData(-1, -2, -3, "P-1Y-2M-3D")]
    public void ASpan_RendersAsItsIsoSpelling(long years, long months, long days, string text) =>
        Assert.Equal(text, CalendarDuration.Of(years, months, days).ToString());

    /// <summary>
    /// A shift past the host's range is a DEFECT, not a rejection kind, and it
    /// throws where the host's own arithmetic would (ADR-0009). Stated so the
    /// choice is a measurement rather than an omission.
    /// </summary>
    [Fact]
    public void AShiftOutsideTheHostRange_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => TrulicCalendar.Clamp(new DateTime(9999, 12, 31), CalendarDuration.OfMonths(1)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => TrulicCalendar.Clamp(new DateTime(1, 1, 1), CalendarDuration.OfMonths(-1)));
    }
}
