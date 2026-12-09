using System;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// Shifting and measuring calendar labels by a <see cref="CalendarDuration"/>
/// (#798, ADR-0029). The single owner of the calendar policy.
/// <para>
/// MONTHS FIRST, THEN DAYS. The order is observable, and one day apart:
/// 31 January plus one month less one day is 27 February in a common year under
/// this order and 28 February under days-first, which moves to 30 January
/// before the month shift and so has a day to spare. A day is not a fraction of
/// a month, so the two counts cannot be merged into one and the order has to be
/// stated. <c>CalendarShiftLawTests.MonthsApplyBeforeDays</c> computes both.
/// </para>
/// <para>
/// The month shift is where a label can go missing, and it has two answers.
/// <see cref="Plus"/> REJECTS, and the signature says so. <see cref="Clamp"/>
/// is a separate total member that answers with the last day the shifted month
/// does have. Rolling over to the first of the next month is not offered:
/// language-reference §3.1 says why.
/// </para>
/// <para>
/// The argument is a <see cref="System.DateTime"/> because <c>Trulic.Runtime</c>
/// targets netstandard2.0 (ADR-0018), which carries no <c>DateOnly</c>. A
/// Trulic <c>Date</c> converts at the emitted call and a Trulic
/// <c>LocalDateTime</c> is already one, so one policy serves both receivers. The
/// TIME OF DAY rides along untouched: a calendar span carries no time, so it
/// moves the label's day and nothing else.
/// </para>
/// <para>
/// A shifted label outside the host's range throws, and that is the same
/// reachable defect an out-of-range <c>Instant + Duration</c> is (ADR-0009).
/// It is not a rejection kind: see <see cref="CalendarShiftFault"/>.
/// </para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicCalendar
{
    /// <summary>
    /// <paramref name="label"/> shifted by <paramref name="span"/>, or
    /// <see cref="CalendarShiftFault.NoSuchDayInMonth"/> when the shifted month
    /// is shorter than the day the label names.
    /// </summary>
    public static Result<System.DateTime, CalendarShiftFault> Plus(System.DateTime label, CalendarDuration span)
    {
        var (year, month) = ShiftedMonth(label, span);
        return label.Day > System.DateTime.DaysInMonth(year, month)
            ? Result.Error<System.DateTime, CalendarShiftFault>(CalendarShiftFault.NoSuchDayInMonth)
            : Result.Ok<System.DateTime, CalendarShiftFault>(
                AddDays(Rebuild(label, year, month, label.Day), span));
    }

    /// <summary>
    /// <paramref name="label"/> shifted by <paramref name="span"/>, with a day
    /// the shifted month does not have taken back to the last day it does.
    /// Total.
    /// </summary>
    public static System.DateTime Clamp(System.DateTime label, CalendarDuration span)
    {
        var (year, month) = ShiftedMonth(label, span);
        var day = Math.Min(label.Day, System.DateTime.DaysInMonth(year, month));
        return AddDays(Rebuild(label, year, month, day), span);
    }

    /// <summary>
    /// The span from <paramref name="from"/> to <paramref name="to"/>: whole
    /// months first, then the days left over. Both counts carry the same sign,
    /// and the TIME OF DAY is not read — a calendar span carries none.
    /// <para>
    /// The span is the one <see cref="Clamp"/> takes the start label to the end
    /// label's DATE by. The clock is not restored, because neither member
    /// carries one: this reads the two dates and <see cref="Clamp"/> keeps the
    /// receiver's time. <c>CalendarShiftLawTests</c> sweeps that composition
    /// across three times of day rather than stating it here.
    /// </para>
    /// </summary>
    public static CalendarDuration Between(System.DateTime from, System.DateTime to)
    {
        var start = from.Date;
        var end = to.Date;

        // The largest whole-month shift that does not pass the end date, and
        // then the days left over. Stated this way rather than as a difference
        // of day fields, so the round trip holds BY CONSTRUCTION: the months
        // are measured through the very member that applies them, and a month
        // shift that clamps is measured after its clamping rather than before.
        var months = ((end.Year * 12L) + end.Month) - ((start.Year * 12L) + start.Month);
        if (months > 0 && Shift(start, months) > end) months--;
        else if (months < 0 && Shift(start, months) < end) months++;

        return CalendarDuration.Of(
            months / 12, months % 12, (end - Shift(start, months)).Days);
    }

    private static System.DateTime Shift(System.DateTime start, long months) =>
        Clamp(start, CalendarDuration.OfMonths(months));

    /// <summary>The shifted label, keeping the time of day the original
    /// carried.</summary>
    private static System.DateTime Rebuild(System.DateTime label, int year, int month, int day) =>
        new System.DateTime(year, month, day).AddTicks(label.Ticks % TimeSpan.TicksPerDay);

    /// <summary>
    /// The year and month <paramref name="span"/>'s month count is away from
    /// <paramref name="label"/>'s own, refusing a year the host cannot
    /// represent before it reaches a constructor that would name the month
    /// instead.
    /// </summary>
    private static (int Year, int Month) ShiftedMonth(System.DateTime label, CalendarDuration span)
    {
        // Plain division, because a negative total never reaches the return: it
        // yields a year of zero or less, and the range below is what a calendar
        // label can hold rather than what this arithmetic can express. Rounding
        // toward negative infinity here would only change which unreachable
        // year the throw reports.
        var total = checked((label.Year * 12L) + (label.Month - 1) + span.Months);
        var year = total / 12;
        var month = total - (year * 12) + 1;
        if (year < 1 || year > 9999)
        {
            throw new ArgumentOutOfRangeException(
                nameof(span),
                year,
                "Shifting this calendar label by that many months leaves the years 1 to 9999, "
                + "which is the whole range a calendar label can hold.");
        }
        return ((int)year, (int)month);
    }

    private static System.DateTime AddDays(System.DateTime label, CalendarDuration span)
    {
        long ticks;
        try
        {
            ticks = checked(span.Days * TimeSpan.TicksPerDay);
        }
        catch (OverflowException)
        {
            throw OutsideTheRange(span);
        }

        try
        {
            return label.AddTicks(ticks);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw OutsideTheRange(span);
        }
    }

    /// <summary>
    /// The day shift's own message. The host's says the added or subtracted
    /// value is un-representable as a <c>System.DateTime</c>, which names no
    /// Trulic type and no Trulic member, so an author reading it has nothing to search
    /// for.
    /// </summary>
    private static ArgumentOutOfRangeException OutsideTheRange(CalendarDuration span) =>
        new(
            nameof(span),
            span.Days,
            "Shifting this calendar label by that many days leaves the years 1 to 9999, which is "
            + "the whole range a calendar label can hold.");
}
