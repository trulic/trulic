using System;

namespace Trulic.Runtime.Tzdb;

/// <summary>
/// The offset rules of one zone, read from the bundled database (ADR-0029).
/// <para>
/// Two parts answer one question. A transition table covers every offset
/// change the release records. A POSIX rule covers the time after the last
/// transition, which is how the release states a recurring daylight-saving
/// rule that has no end date.
/// </para>
/// </summary>
public sealed class ZoneRules
{
    private readonly long[] _transitions;
    private readonly int[] _offsets;
    private readonly bool[] _daylight;
    private readonly PosixRule? _posix;

    internal ZoneRules(long[] transitions, int[] offsets, bool[] daylight, PosixRule? posix)
    {
        _transitions = transitions;
        _offsets = offsets;
        _daylight = daylight;
        _posix = posix;
    }

    /// <summary>The offset from UTC at <paramref name="utcSeconds"/>, in
    /// seconds. Total: every point on the timeline has one offset.</summary>
    public int OffsetSecondsAt(long utcSeconds)
    {
        var index = IndexAt(utcSeconds);
        if (_posix is { } rule && index == _transitions.Length - 1)
            return rule.OffsetSecondsAt(utcSeconds);
        return _offsets[index];
    }

    /// <summary>Whether daylight saving applies at
    /// <paramref name="utcSeconds"/>.</summary>
    internal bool IsDaylightAt(long utcSeconds)
    {
        var index = IndexAt(utcSeconds);
        if (_posix is { } rule && index == _transitions.Length - 1)
            return rule.IsDaylightAt(utcSeconds);
        return _daylight[index];
    }

    private int IndexAt(long utcSeconds)
    {
        // The first row starts at the far past, so the search always lands.
        var low = 0;
        var high = _transitions.Length - 1;
        while (low < high)
        {
            var middle = low + ((high - low + 1) / 2);
            if (_transitions[middle] <= utcSeconds) low = middle;
            else high = middle - 1;
        }
        return low;
    }
}

/// <summary>
/// The recurring rule a zone follows after its last recorded transition. It
/// is the POSIX <c>TZ</c> string of the release, decoded at vendor time.
/// </summary>
internal sealed class PosixRule
{
    private readonly int _standardOffset;
    private readonly int _daylightOffset;
    private readonly PosixDate _start;
    private readonly PosixDate _end;

    internal PosixRule(int standardOffset, int daylightOffset, PosixDate start, PosixDate end)
    {
        _standardOffset = standardOffset;
        _daylightOffset = daylightOffset;
        _start = start;
        _end = end;
    }

    private bool HasDaylight => _standardOffset != _daylightOffset;

    internal int OffsetSecondsAt(long utcSeconds) =>
        IsDaylightAt(utcSeconds) ? _daylightOffset : _standardOffset;

    internal bool IsDaylightAt(long utcSeconds)
    {
        if (!HasDaylight) return false;

        // Both boundaries are stated in LOCAL time: the start in standard
        // time, the end in daylight time. A southern-hemisphere zone starts
        // daylight saving later in the year than it ends it, so the window
        // wraps and the test inverts.
        var year = YearOf(utcSeconds + _standardOffset);
        var start = _start.UtcSecondsIn(year, _standardOffset);
        var end = _end.UtcSecondsIn(year, _daylightOffset);
        return start <= end
            ? utcSeconds >= start && utcSeconds < end
            : utcSeconds >= start || utcSeconds < end;
    }

    /// <summary>
    /// The year a local count falls in, saturating at the representable range.
    /// The transition table's first row starts at the far past, so a count
    /// outside `System.DateTime` arrives here on the timeline's own ends and must not
    /// throw — the projection is total.
    /// </summary>
    private static int YearOf(long localSeconds)
    {
        const long MinSeconds = -62135596800;   // 0001-01-01T00:00:00Z
        const long MaxSeconds = 253402300799;   // 9999-12-31T23:59:59Z
        if (localSeconds <= MinSeconds) return 1;
        if (localSeconds >= MaxSeconds) return 9999;
        return CivilEpoch.Utc.AddSeconds(localSeconds).Year;
    }
}

/// <summary>One boundary of a POSIX rule: which day of a year, and at what
/// local time.</summary>
internal readonly struct PosixDate
{
    private readonly byte _kind;
    private readonly short _value;
    private readonly byte _week;
    private readonly byte _weekday;
    private readonly int _localSeconds;

    internal PosixDate(byte kind, short value, byte week, byte weekday, int localSeconds)
    {
        _kind = kind;
        _value = value;
        _week = week;
        _weekday = weekday;
        _localSeconds = localSeconds;
    }

    /// <summary>The instant this boundary falls at in
    /// <paramref name="year"/>, given the offset in force just before it.</summary>
    internal long UtcSecondsIn(int year, int offsetBefore)
    {
        var day = _kind switch
        {
            // `Mm.w.d`: the w-th weekday d of month m, with week 5 meaning the
            // last one.
            0 => NthWeekday(year, _value, _week, _weekday),
            // `Jn`: day n of the year, counting from 1 and never counting 29
            // February.
            1 => JulianWithoutLeapDay(year, _value),
            // `n`: day n of the year, counting from 0 and counting every day.
            _ => new System.DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(_value),
        };
        var seconds = (long)(day - CivilEpoch.Utc).TotalSeconds;
        return seconds + _localSeconds - offsetBefore;
    }

    private static System.DateTime NthWeekday(int year, int month, int week, int weekday)
    {
        var first = new System.DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var shift = (weekday - (int)first.DayOfWeek + 7) % 7;
        var day = first.AddDays(shift + ((week - 1) * 7));
        if (day.Month != month) day = day.AddDays(-7);
        return day;
    }

    private static System.DateTime JulianWithoutLeapDay(int year, int dayOfYear)
    {
        var day = new System.DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(dayOfYear - 1);
        if (System.DateTime.IsLeapYear(year) && dayOfYear >= 60) day = day.AddDays(1);
        return day;
    }
}

/// <summary>The epoch every count in this namespace is taken from.
/// <c>System.DateTime.UnixEpoch</c> arrived after netstandard2.0, which
/// <c>Trulic.Runtime</c> targets (ADR-0018).</summary>
internal static class CivilEpoch
{
    internal static readonly System.DateTime Utc = new(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
}
