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
/// <see cref="ZoneDataProvenanceTests"/> pins that the data comes from this
/// assembly rather than from the operating system.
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
    /// A zone whose offset never changes. Total, machine-independent, and it
    /// reads no bundled data — so a rule that states an offset outright never
    /// depends on a release.
    /// <para>
    /// A negative zone states both parts negative: <c>FixedOffset(-3, -30)</c>
    /// is three hours and thirty minutes behind UTC.
    /// </para>
    /// </summary>
    public static Zone FixedOffset(long hours, long minutes)
    {
        var seconds = (hours * 3600) + (minutes * 60);
        if (seconds < -14 * 3600 || seconds > 14 * 3600)
        {
            throw new ArgumentOutOfRangeException(
                nameof(hours),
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
    /// established the release carries it.
    /// <para>
    /// Emitted code calls this one. A Trulic <c>Zone.Of("…")</c> takes a string
    /// LITERAL, and <c>ZoneConstructorAnalyzer</c> checks that literal against
    /// the bundled release at compile time. So the failure this throws on
    /// cannot arrive from a program that compiled.
    /// </para>
    /// </summary>
    public static Zone Named(string id) =>
        Of(id) ?? throw new ArgumentException(
            $"The bundled time zone database ({ZoneDatabase.Version}) carries no zone '{id}'.",
            nameof(id));

    /// <summary>The offset from UTC at <paramref name="instant"/>.</summary>
    public TimeSpan OffsetAt(DateTimeOffset instant) =>
        TimeSpan.FromSeconds(OffsetSecondsAt(instant));

    /// <summary>
    /// The civil label <paramref name="instant"/> carries here: a date and a
    /// time, with no zone. Total — every point on the timeline has one label
    /// in every zone.
    /// </summary>
    public DateTime Project(DateTimeOffset instant) =>
        DateTime.SpecifyKind(
            instant.UtcDateTime.AddSeconds(OffsetSecondsAt(instant)),
            DateTimeKind.Unspecified);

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
