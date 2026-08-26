using System;

namespace Trulic.Runtime;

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
/// The argument is a <see cref="DateTime"/> because <c>Trulic.Runtime</c>
/// targets netstandard2.0 (ADR-0018), which carries no <c>DateOnly</c>. A
/// Trulic <c>Date</c> converts at the emitted call and a Trulic
/// <c>DateTime</c> is already one, so one policy serves both receivers. The
/// TIME OF DAY rides along untouched: a calendar span carries no time, so it
/// moves the label's day and nothing else.
/// </para>
/// <para>
/// A shifted label outside the host's range throws, and that is the same
/// reachable defect an out-of-range <c>Instant + Duration</c> is (ADR-0009).
/// It is not a rejection kind: see <see cref="CalendarShiftFault"/>.
/// </para>
/// </summary>
public static class TrulicCalendar
{
    /// <summary>
    /// <paramref name="label"/> shifted by <paramref name="span"/>, or
    /// <see cref="CalendarShiftFault.NoSuchDayInMonth"/> when the shifted month
    /// is shorter than the day the label names.
    /// </summary>
    public static Result<DateTime, CalendarShiftFault> Plus(DateTime label, CalendarDuration span)
    {
        var (year, month) = ShiftedMonth(label, span.Months);
        return label.Day > DateTime.DaysInMonth(year, month)
            ? Result.Error<DateTime, CalendarShiftFault>(CalendarShiftFault.NoSuchDayInMonth)
            : Result.Ok<DateTime, CalendarShiftFault>(
                AddDays(Rebuild(label, year, month, label.Day), span.Days));
    }

    /// <summary>
    /// <paramref name="label"/> shifted by <paramref name="span"/>, with a day
    /// the shifted month does not have taken back to the last day it does.
    /// Total.
    /// </summary>
    public static DateTime Clamp(DateTime label, CalendarDuration span)
    {
        var (year, month) = ShiftedMonth(label, span.Months);
        var day = Math.Min(label.Day, DateTime.DaysInMonth(year, month));
        return AddDays(Rebuild(label, year, month, day), span.Days);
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
    public static CalendarDuration Between(DateTime from, DateTime to)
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

    private static DateTime Shift(DateTime start, long months) =>
        Clamp(start, CalendarDuration.OfMonths(months));

    /// <summary>The shifted label, keeping the time of day the original
    /// carried.</summary>
    private static DateTime Rebuild(DateTime label, int year, int month, int day) =>
        new DateTime(year, month, day).AddTicks(label.Ticks % TimeSpan.TicksPerDay);

    /// <summary>
    /// The year and month <paramref name="months"/> away from
    /// <paramref name="label"/>'s own, refusing a year the host cannot
    /// represent before it reaches a constructor that would name the month
    /// instead.
    /// </summary>
    private static (int Year, int Month) ShiftedMonth(DateTime label, long months)
    {
        var total = (label.Year * 12L) + (label.Month - 1) + months;
        var year = FloorDiv(total, 12);
        var month = total - (year * 12) + 1;
        if (year < 1 || year > 9999)
        {
            throw new ArgumentOutOfRangeException(
                nameof(months),
                months,
                "The shifted label falls outside the years 1 to 9999, which is the whole range a "
                + "calendar label can hold.");
        }
        return ((int)year, (int)month);
    }

    /// <summary>Division that rounds toward negative infinity, so a month
    /// count that reaches back past year zero still names a month rather than
    /// a remainder with the wrong sign.</summary>
    private static long FloorDiv(long value, long divisor)
    {
        var quotient = value / divisor;
        return value % divisor < 0 ? quotient - 1 : quotient;
    }

    private static DateTime AddDays(DateTime label, long days) =>
        label.AddTicks(checked(days * TimeSpan.TicksPerDay));
}
