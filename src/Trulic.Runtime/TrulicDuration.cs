using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Trulic.Runtime;

/// <summary>
/// The closed format set that decides whether a text names a <c>Duration</c> —
/// the single owner for both sides of the rule, exactly as
/// <c>HostInstantFormats</c> owns the <c>DateTime</c> sets.
/// <para>
/// The compiler matches this table at compile time (a string literal in a
/// <c>Duration</c> position), and the generated boundary parser calls the SAME
/// methods at run time. One table and one implementation, so a text the boundary
/// would refuse cannot compile as a literal and neither side can drift.
/// </para>
/// <para>
/// Two spellings are accepted and a leading <c>P</c> separates them: ISO 8601
/// (<c>P180D</c>, <c>PT1H30M</c>, <c>P1DT2H</c>) and .NET <c>TimeSpan</c> text
/// (<c>180.00:00:00</c>, <c>01:30:00</c>). Everything else is refused.
/// </para>
/// </summary>
public static class TrulicDuration
{
    /// <summary>
    /// The ISO 8601 durations that denote a FIXED number of ticks: days, hours,
    /// minutes and seconds, with at least one component present, and a
    /// fractional second no finer than a tick.
    /// <para>
    /// The year and month designators are absent by design. <c>P1M</c> is one
    /// month, whose length depends on which month it starts in, so no
    /// <c>TimeSpan</c> denotes it and any value this parser returned would be
    /// invented. The week designator is absent because ISO 8601 lets it combine
    /// with nothing else, so it would widen the set without widening what an
    /// author can say: <c>P2W</c> and <c>P14D</c> denote the same value.
    /// </para>
    /// </summary>
    internal const string IsoFixedPattern =
        @"^P(?!$)(?:(?<d>\d+)D)?(?:T(?!$)(?:(?<h>\d+)H)?(?:(?<m>\d+)M)?(?:(?<s>\d+)(?:\.(?<f>\d{1,7}))?S)?)?$";

    /// <summary>
    /// An ISO 8601 duration whose DATE part carries a year or a month
    /// designator. Matching this separates "this length is not fixed" from
    /// "this is not a duration at all", so the refusal names the reason. The
    /// date part ends at the <c>T</c>, so the minutes in <c>PT1M</c> are not
    /// matched here.
    /// </summary>
    internal const string IsoCalendarPattern = @"^P[^T]*[YM]";

    /// <summary>
    /// The .NET <c>TimeSpan</c> format. <c>c</c> is the invariant round-trip
    /// spelling <c>[-][d'.']hh':'mm':'ss['.'fffffff]</c>, and it is what
    /// <see cref="TrulicText"/> renders a <c>Duration</c> as, so
    /// <c>.text</c> output parses back to the same value.
    /// </summary>
    private static readonly string[] DotNetFormats = { "c" };

    private static readonly Regex IsoFixed =
        new Regex(IsoFixedPattern, RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

    private static readonly Regex IsoCalendar =
        new Regex(IsoCalendarPattern, RegexOptions.CultureInvariant);

    /// <summary>How a text answers the question "does this name a duration?".</summary>
    public enum Verdict
    {
        /// <summary>An ISO 8601 duration of fixed length.</summary>
        Iso,

        /// <summary>.NET <c>TimeSpan</c> text.</summary>
        DotNet,

        /// <summary>
        /// An ISO 8601 duration in years, months or weeks. It names a calendar
        /// span rather than a fixed number of ticks, so no <c>TimeSpan</c>
        /// denotes it. That is what earns the separate verdict: the refusal can
        /// say why, instead of calling the text malformed.
        /// </summary>
        CalendarSpan,

        /// <summary>Outside both accepted sets.</summary>
        NotADuration,
    }

    /// <summary>
    /// Classifies <paramref name="text"/>. A leading <c>P</c> selects the ISO
    /// reading and anything else selects the .NET one, so the two sets cannot
    /// overlap and no text has two readings.
    /// </summary>
    public static Verdict Classify(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return Verdict.NotADuration;
        if (text![0] == 'P')
        {
            if (TryIso(text, out _))
                return Verdict.Iso;
            return IsoCalendar.IsMatch(text) ? Verdict.CalendarSpan : Verdict.NotADuration;
        }
        return TryDotNet(text, out _) ? Verdict.DotNet : Verdict.NotADuration;
    }

    /// <summary>
    /// <paramref name="text"/> as a <see cref="TimeSpan"/>, in either accepted
    /// spelling.
    /// </summary>
    public static bool TryParse(string? text, out TimeSpan value)
    {
        if (string.IsNullOrEmpty(text))
        {
            value = default;
            return false;
        }
        return text![0] == 'P' ? TryIso(text, out value) : TryDotNet(text, out value);
    }

    /// <summary>
    /// <paramref name="text"/> as a <see cref="TimeSpan"/>. Analysis refuses
    /// every literal this would throw on, so a throw here reports a host value
    /// that never passed a boundary parser.
    /// </summary>
    /// <exception cref="FormatException"><paramref name="text"/> is outside both
    /// accepted format sets.</exception>
    public static TimeSpan Parse(string text) =>
        TryParse(text, out var value)
            ? value
            : throw new FormatException(
                "'" + text + "' is not a Duration. Write an ISO 8601 duration such as 'P180D' "
                + "or 'PT1H30M', or .NET TimeSpan text such as '180.00:00:00'.");

    private static bool TryIso(string text, out TimeSpan value)
    {
        value = default;
        var match = IsoFixed.Match(text);
        if (!match.Success)
            return false;

        // Composed in ticks so the whole value overflows at the same point a
        // TimeSpan does, rather than each component overflowing on its own.
        try
        {
            checked
            {
                var ticks =
                    Component(match, "d") * TimeSpan.TicksPerDay
                    + Component(match, "h") * TimeSpan.TicksPerHour
                    + Component(match, "m") * TimeSpan.TicksPerMinute
                    + Component(match, "s") * TimeSpan.TicksPerSecond
                    + Fraction(match);
                value = TimeSpan.FromTicks(ticks);
                return true;
            }
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static long Component(Match match, string group)
    {
        var g = match.Groups[group];
        return g.Success ? long.Parse(g.Value, CultureInfo.InvariantCulture) : 0L;
    }

    // A fractional second is written to tick resolution at most, so the digits
    // are right-padded to seven and read as a tick count. No rounding happens:
    // the pattern refuses an eighth digit rather than dropping it.
    private static long Fraction(Match match)
    {
        var g = match.Groups["f"];
        if (!g.Success) return 0L;
        return long.Parse(g.Value.PadRight(7, '0'), CultureInfo.InvariantCulture);
    }

    // The colon is required on top of the format. `TimeSpan.TryParseExact("5",
    // "c", …)` succeeds and reads 5 as FIVE DAYS, which no author writing a
    // bare number intends, so a text with no time of day is refused here.
    private static bool TryDotNet(string text, out TimeSpan value)
    {
        value = default;
        return text.IndexOf(':') >= 0
               && TimeSpan.TryParseExact(
                   text, DotNetFormats, CultureInfo.InvariantCulture, TimeSpanStyles.None, out value);
    }
}
