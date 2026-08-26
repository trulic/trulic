using System;
using System.Globalization;
using System.Text;

namespace Trulic.Runtime;

/// <summary>
/// A span of calendar months and days (#798, ADR-0029).
/// <para>
/// The other half of the pair ADR-0029 splits. A <see cref="TimeSpan"/> is an
/// exact count of ticks, so "90 minutes" means the same thing wherever it is
/// added. "1 month" does not: it means something only against a calendar, and
/// what it means depends on the day it is added to. The two are different
/// types because they answer to different arithmetic, and because only the
/// first one discharges at the proof tier.
/// </para>
/// <para>
/// A YEAR IS TWELVE MONTHS, exactly and always, so the two are held as one
/// count. Nothing about the calendar makes a year anything else, and keeping
/// them apart would offer two spellings of one value. A DAY IS NOT A FRACTION
/// OF A MONTH, so days are held apart from months and applied after them.
/// <see cref="TrulicCalendar"/> owns that order and the policy for the day the
/// shifted month does not have.
/// </para>
/// <para>
/// The component properties are public because a struct with no readable parts
/// is not a value. Reading one off a <c>CalendarDuration</c>-typed receiver in
/// a rule is untyped member access, which is #739 and reaches <c>String</c>,
/// <c>Decimal</c> and <c>Zone</c> the same way.
/// </para>
/// </summary>
public readonly struct CalendarDuration : IEquatable<CalendarDuration>, IFormattable
{
    private CalendarDuration(long months, long days)
    {
        Months = months;
        Days = days;
    }

    /// <summary>The whole months this span carries, years folded in at twelve
    /// months each.</summary>
    public long Months { get; }

    /// <summary>The whole days this span carries, applied after the
    /// months.</summary>
    public long Days { get; }

    /// <summary>
    /// A span of years, months and days. Written <c>CalendarDuration.Of</c> in
    /// a rule.
    /// <para>
    /// The three arguments need not agree in sign, and mixing them is the point
    /// rather than a mistake to refuse: <c>Of(0, 1, -1)</c> is "the day before
    /// the same day next month", which is how an end-of-period boundary is
    /// stated.
    /// </para>
    /// </summary>
    public static CalendarDuration Of(long years, long months, long days)
    {
        try
        {
            return new CalendarDuration(checked((years * 12) + months), days);
        }
        catch (OverflowException)
        {
            // The host's message is "Arithmetic operation resulted in an
            // overflow", which names neither the count that overflowed nor the
            // type it belongs to.
            throw new OverflowException(string.Format(
                CultureInfo.InvariantCulture,
                "A span of {0} years and {1} months carries more whole months than a "
                + "`CalendarDuration` can hold.",
                years,
                months));
        }
    }

    /// <summary>A span of whole months. Written <c>CalendarDuration.Months</c>
    /// in a rule.</summary>
    public static CalendarDuration OfMonths(long months) => new(months, 0);

    /// <summary>
    /// A span of whole years. Written <c>CalendarDuration.Years</c> in a rule.
    /// <para>
    /// It is <see cref="OfMonths"/> times twelve and not a fourth count. It
    /// exists because <c>Of(n, 0, 0)</c> is the guessable-wrong construction:
    /// every slot is an <c>Integer</c>, so a year count written in the month
    /// position is a program no diagnostic can refuse.
    /// </para>
    /// </summary>
    public static CalendarDuration OfYears(long years) => new(checked(years * 12), 0);

    /// <summary>
    /// A span of whole days. Written <c>CalendarDuration.Days</c> in a rule.
    /// <para>
    /// A span whose months are zero is still a <c>CalendarDuration</c>, and it
    /// takes the same members as any other. Counting days between two dates is
    /// a different question, and <c>Date.daysUntil</c> answers it on the
    /// provable side (#796).
    /// </para>
    /// </summary>
    public static CalendarDuration OfDays(long days) => new(0, days);

    /// <summary>Whether the two spans carry the same counts. Two spans that
    /// shift every date alike are not thereby equal: one month and thirty days
    /// agree on no date at all.</summary>
    public bool Equals(CalendarDuration other) =>
        Months == other.Months && Days == other.Days;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is CalendarDuration other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        unchecked
        {
            return (Months.GetHashCode() * 397) ^ Days.GetHashCode();
        }
    }

    public static bool operator ==(CalendarDuration left, CalendarDuration right) =>
        left.Equals(right);

    public static bool operator !=(CalendarDuration left, CalendarDuration right) =>
        !left.Equals(right);

    /// <summary>
    /// The span as <c>P1Y2M3D</c>, with years split back out of the month count
    /// and EACH COMPONENT carrying its own sign. A zero span renders
    /// <c>P0D</c>, because a bare <c>P</c> names no duration.
    /// <para>
    /// Per-component signs are <c>java.time.Period</c>'s extension, not ISO
    /// 8601, which puts one sign before the <c>P</c>. So a span whose
    /// components agree in sign renders identically under both readings and a
    /// span whose components disagree — <c>P1M-1D</c> — is not an ISO 8601
    /// duration and a strict parser refuses it.
    /// <c>CalendarShiftLawTests.ASpan_RendersEachComponentWithItsOwnSign</c>
    /// pins the form.
    /// </para>
    /// </summary>
    public override string ToString() => ToString(null, CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public string ToString(string? format, IFormatProvider? formatProvider)
    {
        if (Months == 0 && Days == 0) return "P0D";

        var text = new StringBuilder("P");
        var years = Months / 12;
        var months = Months % 12;
        if (years != 0) text.Append(years.ToString(CultureInfo.InvariantCulture)).Append('Y');
        if (months != 0) text.Append(months.ToString(CultureInfo.InvariantCulture)).Append('M');
        if (Days != 0) text.Append(Days.ToString(CultureInfo.InvariantCulture)).Append('D');
        return text.ToString();
    }
}
