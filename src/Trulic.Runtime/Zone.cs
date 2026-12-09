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
    /// writes <c>(0, 90)</c> meaning ninety minutes would otherwise get
    /// <c>+01:30</c> — a plausible wrong answer, which is worse than a refusal —
    /// and <c>(-3, 30)</c> would silently mean <c>-02:30</c>.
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
    /// <c>BuiltInConstructors</c> owns the three spellings a module may write,
    /// and <c>BuiltInConstructorAnalyzer</c> refuses every other member on the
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
    /// MemberSurfaceAnalyzer closes the value spelling too. A member such as
    /// <c>z.Id</c> is outside the Trulic surface and receives <c>TRULIC2123</c>.
    /// <c>probes/739-zone-value-receiver-reads-the-host</c> pins that boundary.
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
    /// <c>System.DateTime.MaxValue</c>, which brownfield code writes as a "no expiry"
    /// sentinel, and the label east of it does not exist — so an offset added
    /// there would throw through a rule that passed every gate. The label at
    /// the end of the representable range is the honest answer, and it keeps
    /// the totality three surfaces state.
    /// </para>
    /// </summary>
    public System.DateTime Project(DateTimeOffset instant)
    {
        // The offset is bounded by ±14 hours for a fixed zone and by the
        // release for a named one, so the multiplication cannot overflow; only
        // the sum can leave the representable range.
        var shifted = instant.UtcDateTime.Ticks
            + (OffsetSecondsAt(instant) * TimeSpan.TicksPerSecond);
        if (shifted < System.DateTime.MinValue.Ticks) shifted = System.DateTime.MinValue.Ticks;
        else if (shifted > System.DateTime.MaxValue.Ticks) shifted = System.DateTime.MaxValue.Ticks;
        return new System.DateTime(shifted, DateTimeKind.Unspecified);
    }

    /// <summary>
    /// The instant <paramref name="local"/> names here, or the reason it names
    /// no single one (#797, ADR-0029).
    /// <para>
    /// The label is the input and the timeline is the output, so this is the
    /// direction that can fail. A label inside a spring-forward gap never
    /// happened. A label inside an autumn overlap happened twice. Neither
    /// answer is a value this can invent, so each is a rejection the caller
    /// states a policy for.
    /// </para>
    /// <para>
    /// <see cref="AtEarlier"/> and <see cref="AtLater"/> are the two stated
    /// policies, and both are total.
    /// </para>
    /// </summary>
    public Result<DateTimeOffset, DaylightSavingFault> At(System.DateTime local)
    {
        var candidates = CandidatesFor(local, out var validCount);
        if (validCount == 1)
            return Result.Ok<DateTimeOffset, DaylightSavingFault>(candidates.Earliest);
        return Result.Error<DateTimeOffset, DaylightSavingFault>(
            validCount == 0
                ? DaylightSavingFault.SkippedByDaylightSaving
                : DaylightSavingFault.AmbiguousByDaylightSaving);
    }

    /// <summary>
    /// The EARLIER instant <paramref name="local"/> could name here. Total.
    /// <para>
    /// In an overlap it is the first of the two, before the clocks go back. In
    /// a gap no instant reads as the label at all, and this is the label read
    /// under the offset in force AFTER the jump — the instant a gap label is
    /// shifted BACK to. So a gap moves earlier and an overlap resolves earlier,
    /// which is one policy rather than two.
    /// </para>
    /// </summary>
    public DateTimeOffset AtEarlier(System.DateTime local) => CandidatesFor(local, out _).Earliest;

    /// <summary>
    /// The LATER instant <paramref name="local"/> could name here. Total, and
    /// the mirror of <see cref="AtEarlier"/>: in an overlap the second of the
    /// two, and in a gap the label shifted FORWARD past the jump.
    /// </summary>
    public DateTimeOffset AtLater(System.DateTime local) => CandidatesFor(local, out _).Latest;

    /// <summary>
    /// The instants <paramref name="local"/> could name, narrowed to the ones
    /// that actually read back as it when any do.
    /// <para>
    /// An offset is a candidate when it is in force within a day either side of
    /// the label. Two different facts make three samples enough, and
    /// <c>ZoneProbeBracketTests</c> re-takes both. An offset shifts by less than
    /// a day — NOT by at most fourteen hours, which a Local Mean Time offset
    /// exceeds — so a candidate instant falls inside the bracket. And no zone in
    /// the bundled release changes offset twice inside it, which is data about
    /// the release rather than an invariant of the format.
    /// </para>
    /// <para>
    /// A candidate instant is VALID when the offset in force there is the one
    /// that produced it — which is exactly what a gap label has none of, and an
    /// overlap label has two of.
    /// </para>
    /// </summary>
    private (DateTimeOffset Earliest, DateTimeOffset Latest) CandidatesFor(
        System.DateTime local, out int validCount)
    {
        var localTicks = local.Ticks - CivilEpoch.Utc.Ticks;
        var localSeconds = FloorSeconds(localTicks);
        var subSecondTicks = localTicks - (localSeconds * TimeSpan.TicksPerSecond);

        const long Day = 86400L;
        var probes = new[]
        {
            OffsetSecondsAtUtc(localSeconds - Day),
            OffsetSecondsAtUtc(localSeconds),
            OffsetSecondsAtUtc(localSeconds + Day),
        };

        long anyEarliest = long.MaxValue, anyLatest = long.MinValue;
        long validEarliest = long.MaxValue, validLatest = long.MinValue;
        var valid = 0;
        for (var i = 0; i < probes.Length; i++)
        {
            var duplicate = false;
            for (var j = 0; j < i; j++)
                if (probes[j] == probes[i]) duplicate = true;
            if (duplicate) continue;

            var utcSeconds = localSeconds - probes[i];
            if (utcSeconds < anyEarliest) anyEarliest = utcSeconds;
            if (utcSeconds > anyLatest) anyLatest = utcSeconds;

            if (OffsetSecondsAtUtc(utcSeconds) != probes[i]) continue;
            valid++;
            if (utcSeconds < validEarliest) validEarliest = utcSeconds;
            if (utcSeconds > validLatest) validLatest = utcSeconds;
        }

        validCount = valid;
        var earliest = valid > 0 ? validEarliest : anyEarliest;
        var latest = valid > 0 ? validLatest : anyLatest;
        return (Instant(earliest, subSecondTicks), Instant(latest, subSecondTicks));
    }

    /// <summary>
    /// The instant a UTC second count and a sub-second remainder name,
    /// saturating at the representable range for the reason
    /// <see cref="Project"/> gives: a label at either end of the timeline has
    /// no instant beyond it, and the honest answer there is the end itself.
    /// </summary>
    private static DateTimeOffset Instant(long utcSeconds, long subSecondTicks)
    {
        var ticks = utcSeconds > (long.MaxValue - CivilEpoch.Utc.Ticks) / TimeSpan.TicksPerSecond
            ? System.DateTime.MaxValue.Ticks
            : utcSeconds < long.MinValue / TimeSpan.TicksPerSecond
                ? System.DateTime.MinValue.Ticks
                : (utcSeconds * TimeSpan.TicksPerSecond) + CivilEpoch.Utc.Ticks + subSecondTicks;
        if (ticks < System.DateTime.MinValue.Ticks) ticks = System.DateTime.MinValue.Ticks;
        else if (ticks > System.DateTime.MaxValue.Ticks) ticks = System.DateTime.MaxValue.Ticks;
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    /// <summary>Seconds from the epoch, rounding towards the far past so a
    /// label before it keeps its sub-second remainder non-negative.</summary>
    private static long FloorSeconds(long ticks)
    {
        var seconds = ticks / TimeSpan.TicksPerSecond;
        return ticks < 0 && seconds * TimeSpan.TicksPerSecond != ticks ? seconds - 1 : seconds;
    }

    private int OffsetSecondsAtUtc(long utcSeconds) =>
        _rules is null ? _fixedOffsetSeconds : _rules.OffsetSecondsAt(utcSeconds);

    private int OffsetSecondsAt(DateTimeOffset instant) =>
        OffsetSecondsAtUtc(FloorSeconds(instant.UtcDateTime.Ticks - CivilEpoch.Utc.Ticks));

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
