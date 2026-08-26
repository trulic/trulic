namespace Trulic.Runtime;

/// <summary>
/// The one way shifting a calendar date by a <see cref="CalendarDuration"/>
/// names no date (#798, ADR-0029).
/// <para>
/// A built-in error union, available everywhere without an import, exactly as
/// <see cref="DaylightSavingFault"/> is. It is the declared channel of
/// <c>Date.plus</c>, and the CHANNEL is what a <c>rejects</c> clause names —
/// the variant below is the KIND, which is what a <c>match</c> arm names.
/// </para>
/// <para>
/// The variant carries no payload. The kind IS the answer, and the date and
/// the span are the caller's own arguments.
/// </para>
/// <para>
/// A date the host cannot represent is not a kind here. It is the same
/// reachable defect an out-of-range <c>Instant + Duration</c> is (ADR-0009,
/// ADR-0029), and turning it into a rejection would put a channel on the one
/// case the language already classifies the other way.
/// </para>
/// </summary>
public abstract record CalendarShiftFault : IBuiltInVariant
{
    private CalendarShiftFault() { }

    /// <summary>
    /// Backing records for each variant. Nested so the public surface — the
    /// member below and <c>match</c> patterns — uses the declared variant name,
    /// matching the generated union/error layout.
    /// </summary>
    public static class Variants
    {
        /// <summary>The shifted month is shorter than the day the date names,
        /// so no date of that month reads as the answer.</summary>
        public sealed record NoSuchDayInMonth() : CalendarShiftFault;
    }

    /// <summary>31 January shifted by one month names 31 February, and no such
    /// day exists. <c>Date.plusClamping</c> is the total member that answers
    /// with the last day the month does have.</summary>
    public static CalendarShiftFault NoSuchDayInMonth { get; } =
        new Variants.NoSuchDayInMonth();
}
