using System;
using System.Globalization;
using Trulic.Runtime.Tzdb;

namespace Trulic.Runtime;

/// <summary>
/// The zone rules a projection from the timeline to a civil label is taken
/// under (#795, ADR-0029).
/// <para>
/// <c>Zone</c> mirrors <see cref="Locale"/> in intent: the caller names the
/// value, and the machine never supplies it. It does not mirror its shape.
/// Unicode closes the locale set, so <see cref="Locale"/> is a union. Nothing
/// closes the zone set, so <c>Zone</c> is a scalar and no <c>match</c> is
/// written over it.
/// </para>
/// <para>
/// Three constructors carry the whole surface. <see cref="Utc"/> and
/// <see cref="FixedOffset"/> are total, and neither reads the bundled
/// database. <see cref="Of"/> names a release zone, and
/// <c>ZoneDataProvenanceTests</c> pins that the data comes from this assembly
/// rather than from the operating system.
/// </para>
/// </summary>
public sealed class Zone : IEquatable<Zone>
{
    private readonly ZoneRules? _rules;
    private readonly int _fixedOffsetSeconds;

    private Zone(string id, ZoneRules? rules, int fixedOffsetSeconds)
    {
        Id = id;
        _rules = rules;
        _fixedOffsetSeconds = fixedOffsetSeconds;
    }

    /// <summary>The identifier this zone was built from — a release zone name
    /// such as <c>Europe/Stockholm</c>, or a fixed offset such as
    /// <c>+02:00</c>.</summary>
    public string Id { get; }

    /// <summary>Coordinated Universal Time. Total, and it reads no bundled
    /// data.</summary>
    public static Zone Utc { get; } = new("UTC", null, 0);

    /// <summary>
    /// A zone whose offset never changes. Total over the offsets it accepts,
    /// machine-independent, and it reads no bundled data — so a rule that
    /// states an offset outright never depends on a release.
    /// <para>
    /// <paramref name="minutes"/> is the MINUTES PART, so it stays inside an
    /// hour. A negative zone states both parts negative:
    /// <c>FixedOffset(-3, -30)</c> is three hours and thirty minutes behind
    /// UTC.
    /// </para>
    /// <para>
    /// Each rule below is enforced rather than only written down. A caller who
    /// wrote <c>(0, 90)</c> meaning ninety minutes used to get <c>+01:30</c> —
    /// a plausible wrong answer, which is worse than a refusal — and
    /// <c>(-3, 30)</c> silently meant <c>-02:30</c>.
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The minutes part is outside an hour, the two parts disagree in sign, or
    /// the offset is outside the range -14:00 to +14:00.
    /// </exception>
    public static Zone FixedOffset(long hours, long minutes)
    {
        if (minutes <= -60 || minutes >= 60)
        {
            throw new ArgumentOutOfRangeException(
                nameof(minutes),
                minutes,
                $"A zone offset of {hours}h {minutes}m states {minutes} for the minutes part, "
                + "and a minutes part stays inside an hour.");
        }
        if ((hours > 0 && minutes < 0) || (hours < 0 && minutes > 0))
        {
            throw new ArgumentOutOfRangeException(
                nameof(minutes),
                minutes,
                $"A zone offset of {hours}h {minutes}m mixes signs. A zone behind UTC states "
                + "both parts negative, as in -3h -30m.");
        }

        // The HOURS are range-checked before anything is multiplied. Checking
        // the product instead let `long` arithmetic wrap past the guard:
        // measured, `FixedOffset(long.MaxValue, 0)` read as -01:00 and answered
        // — a silently wrong zone through a guard that reads sound.
        if (hours < -14 || hours > 14)
        {
            throw new ArgumentOutOfRangeException(
                nameof(hours),
                hours,
                $"A zone offset of {hours}h {minutes}m is outside the range -14:00 to +14:00.");
        }

        var seconds = (hours * 3600) + (minutes * 60);
        if (seconds < -14 * 3600 || seconds > 14 * 3600)
        {
            throw new ArgumentOutOfRangeException(
                nameof(hours),
                hours,
                $"A zone offset of {hours}h {minutes}m is outside the range -14:00 to +14:00.");
        }
        return new Zone(FormatOffset((int)seconds), null, (int)seconds);
    }

    /// <summary>The zone <paramref name="id"/> names in the bundled release,
    /// or null when the release carries no such zone.</summary>
    public static Zone? Of(string id)
    {
        var rules = ZoneDatabase.Rules(id);
        return rules is null ? null : new Zone(id, rules, 0);
    }

    /// <summary>
    /// The zone <paramref name="id"/> names, for a caller that has already
    /// established the release carries it. Throws when it does not.
    /// <para>
    /// This member is part of the HOST ABI, not of the Trulic surface. Emitted
    /// code calls it, and it is public only because that code lives in another
    /// assembly. A Trulic module reaches it through neither spelling.
    /// <c>ZoneConstructors</c> owns the three spellings a module may write, and
    /// <c>ZoneConstructorAnalyzer</c> refuses every other member on the
    /// <c>Zone.</c> spelling. On a <c>Zone</c>-typed VALUE receiver,
    /// <c>z.Named("…")</c> is <c>TRULIC2002</c> instead. That name is neither
    /// an intrinsic nor a known function.
    /// </para>
    /// <para>
    /// Those two refusals keep the throw unreachable from Trulic. They are
    /// load-bearing rather than tidiness. <c>Zone</c> is a built-in type name,
    /// so no other analyzer reports a member of it. A module writing
    /// <c>Zone.Named("Not/AZone")</c> would otherwise pass analysis, pass
    /// Roslyn, and throw at run time.
    /// <c>ZoneSurfaceRefusalTests.TheRuntimeEntryPoint_IsUnreachableFromTrulic</c>
    /// executes that case.
    /// </para>
    /// <para>
    /// The value spelling stays OPEN for a member the runtime answers, such as
    /// <c>z.Id</c>. That route is #739, and
    /// <c>probes/739-zone-value-receiver-reads-the-host</c> pins it.
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentException">The bundled release carries no such
    /// zone.</exception>
    public static Zone Named(string id) =>
        Of(id) ?? throw new ArgumentException(
            $"The bundled time zone database ({ZoneDatabase.Version}) carries no zone '{id}'.",
            nameof(id));

    /// <summary>The offset from UTC at <paramref name="instant"/>.</summary>
    public TimeSpan OffsetAt(DateTimeOffset instant) =>
        TimeSpan.FromSeconds(OffsetSecondsAt(instant));

    /// <summary>
    /// The civil label <paramref name="instant"/> carries here: a date and a
    /// time, with no zone. TOTAL — every point on the timeline has one label in
    /// every zone, and this throws for none of them.
    /// <para>
    /// The two ends of the timeline are why the arithmetic saturates rather
    /// than adding. A host <c>DateTimeOffset</c> reaches
    /// <c>DateTime.MaxValue</c>, which brownfield code writes as a "no expiry"
    /// sentinel, and the label east of it does not exist — so an offset added
    /// there used to throw through a rule that passed every gate. The label at
    /// the end of the representable range is the honest answer, and it keeps
    /// the totality three surfaces state.
    /// </para>
    /// </summary>
    public DateTime Project(DateTimeOffset instant)
    {
        // The offset is bounded by ±14 hours for a fixed zone and by the
        // release for a named one, so the multiplication cannot overflow; only
        // the sum can leave the representable range.
        var shifted = instant.UtcDateTime.Ticks
            + (OffsetSecondsAt(instant) * TimeSpan.TicksPerSecond);
        if (shifted < DateTime.MinValue.Ticks) shifted = DateTime.MinValue.Ticks;
        else if (shifted > DateTime.MaxValue.Ticks) shifted = DateTime.MaxValue.Ticks;
        return new DateTime(shifted, DateTimeKind.Unspecified);
    }

    private int OffsetSecondsAt(DateTimeOffset instant) =>
        _rules is null
            ? _fixedOffsetSeconds
            : _rules.OffsetSecondsAt(
                (long)(instant.UtcDateTime - CivilEpoch.Utc).TotalSeconds);

    private static string FormatOffset(int seconds)
    {
        var sign = seconds < 0 ? '-' : '+';
        var magnitude = Math.Abs(seconds);
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}{1:00}:{2:00}",
            sign,
            magnitude / 3600,
            magnitude % 3600 / 60);
    }

    /// <inheritdoc/>
    public bool Equals(Zone? other) =>
        other is not null && string.Equals(Id, other.Id, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as Zone);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);

    /// <inheritdoc/>
    public override string ToString() => Id;

    /// <summary>Whether two zones name the same rules.</summary>
    public static bool operator ==(Zone? left, Zone? right) =>
        left is null ? right is null : left.Equals(right);

    /// <summary>Whether two zones name different rules.</summary>
    public static bool operator !=(Zone? left, Zone? right) => !(left == right);
}
