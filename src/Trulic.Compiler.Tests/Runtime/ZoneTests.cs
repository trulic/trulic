using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Runtime;
using Trulic.Runtime.Internal;
using Trulic.Runtime.Tzdb;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// The bundled zone data, and the projection it answers (#795, ADR-0029).
/// <para>
/// Every expected value here is stated from the IANA release, never read back
/// from the host. A test that asked <c>TimeZoneInfo</c> for the answer would
/// pass on a machine whose data disagrees, which is the hole the bundled
/// database closes.
/// </para>
/// </summary>
public class ZoneTests
{
    // -------------------------------------------------------------------------
    // The two constructors that need no database
    // -------------------------------------------------------------------------

    [Fact]
    public void Utc_ProjectsAnInstantUnchanged()
    {
        var at = new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero);

        Assert.Equal(new System.DateTime(2026, 3, 29, 1, 0, 0), Zone.Utc.Project(at));
        Assert.Equal(DateTimeKind.Unspecified, Zone.Utc.Project(at).Kind);
    }

    [Theory]
    [InlineData(0, 0, "+00:00", "2026-06-11T12:00:00")]
    [InlineData(2, 0, "+02:00", "2026-06-11T14:00:00")]
    [InlineData(5, 30, "+05:30", "2026-06-11T17:30:00")]
    [InlineData(-3, -30, "-03:30", "2026-06-11T08:30:00")]
    [InlineData(14, 0, "+14:00", "2026-06-12T02:00:00")]
    [InlineData(-12, 0, "-12:00", "2026-06-11T00:00:00")]
    public void FixedOffset_ShiftsByExactlyThatOffset(
        int hours, int minutes, string id, string expected)
    {
        var zone = Zone.FixedOffset(hours, minutes);
        var at = new DateTimeOffset(2026, 6, 11, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(id, zone.Id);
        Assert.Equal(
            System.DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            zone.Project(at));
        Assert.Equal(TimeSpan.FromMinutes((hours * 60) + minutes), zone.OffsetAt(at));
    }

    [Theory]
    [InlineData(15, 0)]
    [InlineData(-15, 0)]
    [InlineData(14, 1)]
    public void FixedOffset_OutsideTheOffsetRange_Throws(int hours, int minutes)
    {
        var thrown = Assert.Throws<ArgumentOutOfRangeException>(
            () => Zone.FixedOffset(hours, minutes));

        Assert.Contains($"{hours}h {minutes}m", thrown.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// `minutes` is the MINUTES PART, so it stays inside an hour. A caller who
    /// writes 90 meaning ninety minutes must not get +01:30 — a plausible wrong
    /// answer, which is worse than a refusal.
    /// </summary>
    [Theory]
    [InlineData(0, 60)]
    [InlineData(0, 90)]
    [InlineData(0, -60)]
    [InlineData(1, 120)]
    public void FixedOffset_WithAMinutesPartOutsideAnHour_Throws(int hours, int minutes)
    {
        var thrown = Assert.Throws<ArgumentOutOfRangeException>(
            () => Zone.FixedOffset(hours, minutes));

        Assert.Equal("minutes", thrown.ParamName);
        Assert.Contains("stays inside an hour", thrown.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A zone behind UTC states both parts negative. Mixed signs would mean
    /// something the documentation never promised: `(-3, 30)` as -02:30.
    /// </summary>
    [Theory]
    [InlineData(-3, 30)]
    [InlineData(3, -30)]
    [InlineData(-1, 1)]
    public void FixedOffset_WithMixedSigns_Throws(int hours, int minutes)
    {
        var thrown = Assert.Throws<ArgumentOutOfRangeException>(
            () => Zone.FixedOffset(hours, minutes));

        Assert.Equal("minutes", thrown.ParamName);
        Assert.Contains("mixes signs", thrown.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The range guard runs BEFORE the multiplication. Checking the product
    /// instead let `long` arithmetic wrap past it: `FixedOffset(long.MaxValue,
    /// 0)` read as -01:00 and answered, through a guard that reads sound.
    /// </summary>
    [Theory]
    [InlineData(long.MaxValue, 0)]
    [InlineData(long.MinValue, 0)]
    [InlineData(2562047788015215L, 0)]
    [InlineData(-2562047788015215L, 0)]
    public void FixedOffset_WhoseProductWouldOverflow_Throws(long hours, long minutes)
    {
        var thrown = Assert.Throws<ArgumentOutOfRangeException>(
            () => Zone.FixedOffset(hours, minutes));

        Assert.Equal("hours", thrown.ParamName);
        Assert.Contains("-14:00 to +14:00", thrown.Message, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // The projection is TOTAL, including at the ends of the timeline
    // -------------------------------------------------------------------------

    /// <summary>
    /// Every point on the timeline has one label in every zone, and the two
    /// ENDS are where that claim is hardest. A host `DateTimeOffset` reaches
    /// `MaxValue` — brownfield code writes it as a "no expiry" sentinel — and
    /// the label east of it does not exist, so a naive offset throws.
    /// </summary>
    [Theory]
    [InlineData("Pacific/Kiritimati")]
    [InlineData("America/New_York")]
    [InlineData("Etc/GMT-14")]
    [InlineData("Etc/GMT+12")]
    [InlineData("Europe/Stockholm")]
    public void Project_IsTotalAtBothEndsOfTheTimeline(string id)
    {
        var zone = Zone.Of(id)!;

        Assert.Equal(System.DateTime.MaxValue.Date, zone.Project(DateTimeOffset.MaxValue).Date);
        Assert.Equal(System.DateTime.MinValue.Date, zone.Project(DateTimeOffset.MinValue).Date);
    }

    /// <summary>
    /// A stated offset reaches the same ends, and so does every hour of the
    /// last and first representable day — the window the saturation covers is
    /// as wide as the offset.
    /// </summary>
    [Theory]
    [InlineData(14, 0)]
    [InlineData(-12, 0)]
    [InlineData(0, 0)]
    public void Project_IsTotalOverAStatedOffset(int hours, int minutes)
    {
        var zone = Zone.FixedOffset(hours, minutes);

        foreach (var hour in Enumerable.Range(0, 24))
        {
            var late = DateTimeOffset.MaxValue.AddHours(-hour);
            var early = DateTimeOffset.MinValue.AddHours(hour);

            Assert.InRange(zone.Project(late), System.DateTime.MinValue, System.DateTime.MaxValue);
            Assert.InRange(zone.Project(early), System.DateTime.MinValue, System.DateTime.MaxValue);
        }
    }

    /// <summary>
    /// Saturation applies ONLY where the label leaves the range. An instant one
    /// day inside each end still shifts by the whole offset, so saturation does not
    /// quietly clamp the ordinary case.
    /// </summary>
    [Fact]
    public void Project_AwayFromTheEnds_ShiftsByTheWholeOffset()
    {
        var zone = Zone.FixedOffset(14, 0);
        var at = new DateTimeOffset(9999, 12, 30, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal(new System.DateTime(9999, 12, 30, 14, 0, 0), zone.Project(at));
    }

    /// <summary>A zero part carries no sign, so it pairs with either.</summary>
    [Theory]
    [InlineData(0, -30, "-00:30")]
    [InlineData(-5, 0, "-05:00")]
    [InlineData(0, 30, "+00:30")]
    [InlineData(5, 0, "+05:00")]
    public void FixedOffset_WithAZeroPart_IsAccepted(int hours, int minutes, string id)
    {
        Assert.Equal(id, Zone.FixedOffset(hours, minutes).Id);
    }

    // -------------------------------------------------------------------------
    // The bundled release
    // -------------------------------------------------------------------------

    [Fact]
    public void TheBundledDatabase_StatesTheReleaseItComesFrom()
    {
        Assert.Matches(@"^\d{4}[a-z]$", ZoneDatabase.Version);
    }

    [Fact]
    public void TheBundledDatabase_CarriesTheZonesARuleNames()
    {
        Assert.Contains("Europe/Stockholm", ZoneDatabase.Ids);
        Assert.Contains("America/New_York", ZoneDatabase.Ids);
        Assert.Contains("Australia/Sydney", ZoneDatabase.Ids);
        Assert.Contains("UTC", ZoneDatabase.Ids);
        Assert.True(ZoneDatabase.Ids.Count > 400, $"only {ZoneDatabase.Ids.Count} zones");
    }

    /// <summary>
    /// The listing is process-wide state behind a `Lazy`, and every read hands
    /// back the same instance — so handing out the array itself lets one reader
    /// write a zone name every later reader sees. `README.md`: what crosses the
    /// host boundary, in either direction, is copied or read-only.
    /// </summary>
    [Fact]
    public void TheZoneListing_CannotBeWrittenThroughACastBack()
    {
        var ids = ZoneDatabase.Ids;
        var first = ids[0];

        Assert.Same(ids, ZoneDatabase.Ids);
        Assert.IsNotType<string[]>(ids);
        Assert.Throws<NotSupportedException>(
            () => ((IList<string>)ids)[0] = "Mars/Olympus");
        Assert.Throws<NotSupportedException>(() => ((IList<string>)ids).Add("Mars/Olympus"));

        Assert.Equal(first, ZoneDatabase.Ids[0]);
    }

    [Fact]
    public void AnUnknownZone_IsNotOffered()
    {
        Assert.False(ZoneDatabase.Contains("Europe/Stockholmm"));
        Assert.Null(Zone.Of("Europe/Stockholmm"));
    }

    // -------------------------------------------------------------------------
    // Daylight saving, in both directions
    // -------------------------------------------------------------------------

    /// <summary>
    /// Each row states one instant and the civil label the release gives it.
    /// The rows come in pairs one second apart across a transition, so a
    /// projection that ignored the transition fails on the second row of the
    /// pair.
    /// </summary>
    [Theory]
    // Europe/Stockholm, spring forward: 02:00 local becomes 03:00 local.
    [InlineData("Europe/Stockholm", "2026-03-29T00:59:59Z", "2026-03-29T01:59:59")]
    [InlineData("Europe/Stockholm", "2026-03-29T01:00:00Z", "2026-03-29T03:00:00")]
    // Europe/Stockholm, autumn back: 03:00 local becomes 02:00 local.
    [InlineData("Europe/Stockholm", "2026-10-25T00:59:59Z", "2026-10-25T02:59:59")]
    [InlineData("Europe/Stockholm", "2026-10-25T01:00:00Z", "2026-10-25T02:00:00")]
    // America/New_York, spring forward: 02:00 local becomes 03:00 local.
    [InlineData("America/New_York", "2026-03-08T06:59:59Z", "2026-03-08T01:59:59")]
    [InlineData("America/New_York", "2026-03-08T07:00:00Z", "2026-03-08T03:00:00")]
    // America/New_York, autumn back: 02:00 local becomes 01:00 local.
    [InlineData("America/New_York", "2026-11-01T05:59:59Z", "2026-11-01T01:59:59")]
    [InlineData("America/New_York", "2026-11-01T06:00:00Z", "2026-11-01T01:00:00")]
    // Australia/Sydney runs the year the other way round, so the same two
    // directions land in the opposite months.
    [InlineData("Australia/Sydney", "2026-04-04T15:59:59Z", "2026-04-05T02:59:59")]
    [InlineData("Australia/Sydney", "2026-04-04T16:00:00Z", "2026-04-05T02:00:00")]
    [InlineData("Australia/Sydney", "2026-10-03T15:59:59Z", "2026-10-04T01:59:59")]
    [InlineData("Australia/Sydney", "2026-10-03T16:00:00Z", "2026-10-04T03:00:00")]
    public void Project_FollowsTheReleaseAcrossADaylightSavingTransition(
        string id, string instant, string expected)
    {
        var zone = Zone.Of(id);
        Assert.NotNull(zone);

        var at = DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(
            System.DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            zone!.Project(at));
    }

    /// <summary>
    /// The release states a recurring rule for the years after its last
    /// recorded transition. A projection that stopped at the table would give
    /// standard time here all year.
    /// </summary>
    [Theory]
    [InlineData("2060-07-01T00:00:00Z", "2060-07-01T02:00:00")]
    [InlineData("2060-01-01T00:00:00Z", "2060-01-01T01:00:00")]
    public void Project_KeepsFollowingTheRuleAfterTheLastRecordedTransition(
        string instant, string expected)
    {
        var at = DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(
            System.DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            Zone.Of("Europe/Stockholm")!.Project(at));
    }

    /// <summary>A zone that never moved keeps one offset across the whole
    /// timeline, so a projection over it must not invent a transition.</summary>
    [Fact]
    public void AZoneWithNoDaylightSaving_KeepsOneOffset()
    {
        var zone = Zone.Of("Asia/Tokyo");

        foreach (var month in Enumerable.Range(1, 12))
        {
            var at = new DateTimeOffset(2026, month, 1, 0, 0, 0, TimeSpan.Zero);
            Assert.Equal(TimeSpan.FromHours(9), zone!.OffsetAt(at));
        }
    }

    // -------------------------------------------------------------------------
    // Identity
    // -------------------------------------------------------------------------

    [Fact]
    public void TwoZonesAreEqualExactlyWhenTheyNameTheSameRules()
    {
        Assert.Equal(Zone.FixedOffset(2, 0), Zone.FixedOffset(2, 0));
        Assert.Equal(Zone.Of("Europe/Stockholm"), Zone.Of("Europe/Stockholm"));
        Assert.NotEqual(Zone.Of("Europe/Stockholm"), Zone.Of("Europe/Oslo"));
        Assert.NotEqual(Zone.Utc, Zone.FixedOffset(0, 0));
        Assert.True(Zone.Utc != Zone.FixedOffset(0, 0));
        Assert.True(Zone.FixedOffset(2, 0) == Zone.FixedOffset(2, 0));
    }

    /// <summary>
    /// `.Text` renders a zone as the identifier it was built from, so a
    /// diagnostic and a domain string name the same zone.
    /// </summary>
    [Theory]
    [InlineData("Europe/Stockholm")]
    [InlineData("UTC")]
    public void AZoneRendersAsItsIdentifier(string id)
    {
        Assert.Equal(id, TrulicText.Of(Zone.Of(id)));
    }

    /// <summary>
    /// The three rows §3.1.2 gained for the built-in types that have no literal
    /// spelling. Each renders a DECISION rather than the host default: a record
    /// prints `Sunday { }` on its own, which is the shape §3.1.2 names as what
    /// must not happen.
    /// </summary>
    [Fact]
    public void AWeekdayAndALocaleRenderAsTheirVariantName()
    {
        Assert.Equal("Sunday", TrulicText.Of(Trulic.Runtime.DayOfWeek.Sunday));
        Assert.Equal("Wednesday", TrulicText.Of(Trulic.Runtime.DayOfWeek.Wednesday));
        Assert.Equal("Turkic", TrulicText.Of(Locale.Turkic));
        Assert.Equal("Invariant", TrulicText.Of(Locale.Invariant));
    }

    [Fact]
    public void AStatedOffsetRendersAsThatOffset()
    {
        Assert.Equal("+05:30", TrulicText.Of(Zone.FixedOffset(5, 30)));
        Assert.Equal("-03:30", TrulicText.Of(Zone.FixedOffset(-3, -30)));
        Assert.Equal("UTC", TrulicText.Of(Zone.Utc));
    }

    [Fact]
    public void TheSevenWeekdays_AreTheWholeUnion()
    {
        var variants = typeof(Trulic.Runtime.DayOfWeek).GetNestedType("Variants")!
            .GetNestedTypes()
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            ["Friday", "Monday", "Saturday", "Sunday", "Thursday", "Tuesday", "Wednesday"],
            variants);
    }

    [Theory]
    [InlineData(0, "Sunday")]
    [InlineData(1, "Monday")]
    [InlineData(2, "Tuesday")]
    [InlineData(3, "Wednesday")]
    [InlineData(4, "Thursday")]
    [InlineData(5, "Friday")]
    [InlineData(6, "Saturday")]
    public void EveryHostWeekdayNumber_MapsToItsOwnVariant(int host, string expected)
    {
        Assert.Equal(expected, TrulicCivil.DayOfWeekOf(host).GetType().Name);
    }

    [Fact]
    public void AWeekdayNumberOutsideTheWeek_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TrulicCivil.DayOfWeekOf(7));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrulicCivil.DayOfWeekOf(-1));
    }

    [Fact]
    public void OffsetAt_PreEpochSubSecondInstantBeforeTransition_UsesFloorSeconds()
    {
        // America/New_York sprang forward from EST (-05:00) to EDT (-04:00) at 1969-04-27T07:00:00Z.
        // 500ms before the transition is pre-epoch; truncating toward zero would land on 07:00:00Z.
        var zone = Zone.Of("America/New_York")!;
        var justBefore = new DateTimeOffset(1969, 4, 27, 6, 59, 59, 500, TimeSpan.Zero);
        var atTransition = new DateTimeOffset(1969, 4, 27, 7, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal(TimeSpan.FromHours(-5), zone.OffsetAt(justBefore));
        Assert.Equal(TimeSpan.FromHours(-4), zone.OffsetAt(atTransition));
    }
}
