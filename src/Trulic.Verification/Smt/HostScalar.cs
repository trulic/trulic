using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Trulic.Compiler.Analysis;
using Trulic.Runtime;
using Trulic.Runtime.Internal;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Verification.Smt;

/// <summary>A built-in scalar whose sampled value is the runtime's own value. The search, the replay record, the
/// reduction and the draft row all read its values and spellings here.</summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Verification inputs must reproduce from a seed.")]
internal sealed record HostScalar(string Name, Type Host, object[] Values, Func<Random, object>? Draw,
    Func<object, string> Text, Func<string, object?> Read, Func<object, string> Literal)
{
    /// <summary>The values on each side of a limit that a rule compares with.</summary>
    internal Func<object, object[]> Near { get; private init; } = static _ => [];

    private Func<object, object[]> Shorter { get; init; } = static _ => [];

    internal bool Holds(object? value) => Host.IsInstanceOfType(value);

    /// <summary>Each candidate is nearer to the first listed value, so that a reduction ends.</summary>
    internal IEnumerable<object> Smaller(object value) =>
        value.Equals(Values[0]) ? [] : Shorter(value).Prepend(Values[0]).Distinct().Where(smaller => !smaller.Equals(value));

    // The search stays away from the ends of the host range, where any addition overflows (ADR-0103).
    private const int NearDays = 400;
    private const long FarSeconds = 70L * 366 * 24 * 3600;
    private static readonly DateTimeOffset Start = CanonicalCapabilityDefaults.Moment;
    private static readonly DateTime LocalStart = DateTime.SpecifyKind(Start.UtcDateTime, DateTimeKind.Unspecified);
    private static readonly DateTime LeapDay = new(2024, 2, 29);
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    private static TimeSpan Distance(Random random) => random.Next(2) == 0
        ? TimeSpan.FromDays(random.Next(-NearDays, NearDays + 1))
        : TimeSpan.FromSeconds(random.NextInt64(-FarSeconds, FarSeconds + 1));

    internal static readonly HostScalar Instant = Of("Instant",
        [Start, Start - Second, Start + Second, Start + Day, new DateTimeOffset(LeapDay, TimeSpan.Zero), DateTimeOffset.UnixEpoch],
        random => Start + Distance(random),
        value => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture),
        text => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, HostInstantFormats.ParseStyles)) with
    {
        Near = value => Around((DateTimeOffset)value, static (at, step) => at + step, Second),
        Shorter = value => Nearer((DateTimeOffset)value - Start, distance => Start + distance),
    };

    internal static readonly HostScalar Uuid = Of("Uuid",
        [CanonicalCapabilityDefaults.CauseId, new Guid("00000000-0000-0000-0000-000000000002"), Guid.Empty],
        random =>
        {
            Span<byte> bytes = stackalloc byte[16];
            random.NextBytes(bytes);
            return new Guid(bytes);
        },
        value => value.ToString("D"), text => new Guid(text));

    internal static IReadOnlyList<HostScalar> All { get; } =
    [
        Instant,
        Uuid,
        Of("Date",
            [DateOnly.FromDateTime(LocalStart), new DateOnly(2025, 12, 31), new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 31),
                DateOnly.FromDateTime(LeapDay), new DateOnly(1970, 1, 1)],
            random => DateOnly.FromDateTime(LocalStart + Distance(random)),
            value => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            text => DateOnly.Parse(text, CultureInfo.InvariantCulture)) with
        {
            Near = value => Around((DateOnly)value, static (day, step) => day.AddDays(step.Days), Day),
            Shorter = value => Nearer(TimeSpan.FromDays(((DateOnly)value).DayNumber - DateOnly.FromDateTime(LocalStart).DayNumber),
                distance => DateOnly.FromDateTime(LocalStart + distance)),
        },
        Of("Time",
            [TimeOnly.MinValue, new TimeOnly(0, 0, 1), new TimeOnly(23, 59, 59), new TimeOnly(12, 0)],
            random => random.Next(2) == 0 ? new TimeOnly(random.Next(24), 0) : TimeOnly.FromTimeSpan(random.Next(86_400) * Second),
            value => value.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            text => TimeOnly.Parse(text, CultureInfo.InvariantCulture)) with
        {
            Near = value => Around((TimeOnly)value, static (at, step) => at.Add(step), Second),
            Shorter = value => [new TimeOnly(((TimeOnly)value).Hour, 0)],
        },
        Of("LocalDateTime",
            [LocalStart, LocalStart - Second, LocalStart + Second, LocalStart + Day, LeapDay],
            random => LocalStart + Distance(random),
            value => value.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            text => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.None)) with
        {
            Near = value => Around((DateTime)value, static (at, step) => at + step, Second),
            Shorter = value => Nearer((DateTime)value - LocalStart, distance => LocalStart + distance),
        },
        Of("Duration",
            [TimeSpan.Zero, Second, -Second, Day, -Day, 30 * Day, 365 * Day],
            random => random.Next(2) == 0 ? TimeSpan.FromSeconds(random.Next(-172_800, 172_801)) : TimeSpan.FromDays(random.Next(-3650, 3651)),
            value => value.ToString("c", CultureInfo.InvariantCulture), text => TrulicDuration.Parse(text)) with
        {
            Near = value => Around((TimeSpan)value, static (length, step) => length + step, Second),
            Shorter = value => Nearer((TimeSpan)value, distance => distance),
        },
        Of("CalendarDuration",
            [CalendarDuration.OfDays(0), CalendarDuration.OfDays(1), CalendarDuration.OfMonths(1), CalendarDuration.OfYears(1),
                CalendarDuration.OfDays(-1), CalendarDuration.OfMonths(-1), CalendarDuration.Of(0, 1, 1)],
            random => CalendarDuration.Of(0, random.Next(-120, 121), random.Next(-NearDays, NearDays + 1)),
            value => FormattableString.Invariant($"{value.Months},{value.Days}"),
            text => text.Split(',') is [var months, var days]
                ? CalendarDuration.Of(0, long.Parse(months, CultureInfo.InvariantCulture), long.Parse(days, CultureInfo.InvariantCulture))
                : throw new FormatException(),
            value => FormattableString.Invariant($"CalendarDuration.Of(0, {value.Months}, {value.Days})")) with
        {
            Shorter = value => (CalendarDuration)value is { Months: not 0, Days: not 0 } both
                ? [CalendarDuration.OfMonths(both.Months), CalendarDuration.OfDays(both.Days)] : [],
        },
        Of("Zone",
            // A host without time zone data knows no named zone.
            [.. new[] { Zone.Utc, Zone.FixedOffset(1, 0), Zone.FixedOffset(-3, -30), Zone.Of("Europe/Stockholm"), Zone.Of("America/New_York"),
                Zone.FixedOffset(14, 0), Zone.FixedOffset(-12, 0) }.OfType<Zone>()],
            null, value => value.Id, ReadZone,
            value => value == Zone.Utc ? "Zone.Utc" : Offset(value.Id) is { } offset
                ? FormattableString.Invariant($"Zone.FixedOffset({offset.Hours}, {offset.Minutes})") : $"Zone.Of(\"{value.Id}\")"),
        Of("Bytes",
            [TrulicBytes.Empty, TrulicBytes.From([0]), TrulicBytes.From([0xff]), TrulicBytes.From([1, 2, 3, 4])],
            random =>
            {
                var bytes = new byte[random.Next(17)];
                random.NextBytes(bytes);
                return TrulicBytes.From(bytes);
            },
            value => Convert.ToHexStringLower(value.AsSpan()), text => TrulicBytes.From(Convert.FromHexString(text)),
            value => "[" + string.Join(", ", value.ToArray().Select(b => "0x" + b.ToString("x2", CultureInfo.InvariantCulture))) + "]") with
        {
            Shorter = value => (TrulicBytes)value is { Length: > 1 } bytes ? [bytes.Take(bytes.Length / 2), bytes.Drop(bytes.Length / 2)] : [],
        },
        Members<Trulic.Runtime.DayOfWeek>("DayOfWeek", Trulic.Runtime.DayOfWeek.Monday, Trulic.Runtime.DayOfWeek.Tuesday,
            Trulic.Runtime.DayOfWeek.Wednesday, Trulic.Runtime.DayOfWeek.Thursday, Trulic.Runtime.DayOfWeek.Friday,
            Trulic.Runtime.DayOfWeek.Saturday, Trulic.Runtime.DayOfWeek.Sunday),
        Members<Locale>("Locale", Locale.Invariant, Locale.Turkic, Locale.Lithuanian),
    ];

    /// <summary>Whether <see cref="Values"/> holds every value of the type.</summary>
    internal bool Finite { get; private init; }

    internal static HostScalar? Named(string name) => All.FirstOrDefault(scalar => scalar.Name == name);

    internal static HostScalar? Of(object? value) => value is null ? null : All.FirstOrDefault(scalar => scalar.Holds(value));

    /// <summary>The value that <paramref name="text"/> spells, or null when the text spells none.</summary>
    internal object? TryRead(string text)
    {
        try { return Read(text); }
        catch (Exception error) when (error is FormatException or ArgumentException or OverflowException) { return null; }
    }

    private static HostScalar Of<T>(string name, T[] values, Func<Random, T>? draw, Func<T, string> text, Func<string, T?> read,
        Func<T, string>? literal = null) where T : notnull =>
        new(name, typeof(T), [.. values.Cast<object>()], draw is null ? null : random => draw(random),
            value => text((T)value), written => read(written), value => literal is null ? $"\"{text((T)value)}\"" : literal((T)value));

    private static HostScalar Members<T>(string name, params T[] members) where T : class =>
        Of(name, members, null, member => member.GetType().Name, text => members.FirstOrDefault(m => m.GetType().Name == text),
            member => name + "." + member.GetType().Name) with { Finite = true };

    private static object[] Around<T>(T value, Func<T, TimeSpan, T> shift, TimeSpan step) where T : notnull
    {
        try { return [shift(value, -step), shift(value, step)]; }
        catch (Exception end) when (end is ArgumentOutOfRangeException or OverflowException) { return []; }
    }

    // First drop the time of day, then halve the number of days.
    private static object[] Nearer<T>(TimeSpan distance, Func<TimeSpan, T> at) where T : notnull =>
        [at(TimeSpan.FromDays(distance.Days)), at(TimeSpan.FromDays(distance.Days / 2))];

    private static (int Hours, int Minutes)? Offset(string id) =>
        id is [('+' or '-') and var sign, var h1, var h2, ':', var m1, var m2]
            && int.TryParse([h1, h2], out var hours) && int.TryParse([m1, m2], out var minutes)
            ? sign == '-' ? (-hours, -minutes) : (hours, minutes) : null;

    private static Zone? ReadZone(string id) => id == Zone.Utc.Id ? Zone.Utc
        : Offset(id) is { } offset ? Zone.FixedOffset(offset.Hours, offset.Minutes) : Zone.Of(id);
}
