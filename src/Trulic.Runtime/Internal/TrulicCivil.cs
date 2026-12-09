using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// The civil component projections a zoneless value carries (#795, ADR-0029).
/// <para>
/// Most components lower straight to a host member, because the host names
/// them the same way. One does not: the host reads a weekday as
/// <c>System.DayOfWeek</c>, and Trulic reads it as the built-in union
/// <see cref="DayOfWeek"/>. This class owns that one translation, so a
/// weekday reads the same in a rule, in a document and in a diagnostic.
/// </para>
/// <para>
/// <c>Trulic.Runtime</c> targets netstandard2.0 (ADR-0018), which carries
/// neither <c>DateOnly</c> nor <c>TimeOnly</c>. So the argument is the host
/// enumeration's number rather than a date.
/// </para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicCivil
{
    /// <summary>
    /// The Trulic weekday for a <c>System.DayOfWeek</c> number, which counts
    /// Sunday as zero.
    /// </summary>
    public static DayOfWeek DayOfWeekOf(int hostDayOfWeek) => hostDayOfWeek switch
    {
        0 => DayOfWeek.Sunday,
        1 => DayOfWeek.Monday,
        2 => DayOfWeek.Tuesday,
        3 => DayOfWeek.Wednesday,
        4 => DayOfWeek.Thursday,
        5 => DayOfWeek.Friday,
        6 => DayOfWeek.Saturday,
        _ => throw new System.ArgumentOutOfRangeException(
            nameof(hostDayOfWeek),
            hostDayOfWeek,
            "A week has seven days, numbered 0 to 6 from Sunday."),
    };
}
