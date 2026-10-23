using System;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// The conversion UP from a civil label to the timeline (#797, ADR-0029).
/// <para>
/// The projection down is total: every instant has one label in every zone.
/// This direction is not. A label inside a spring-forward gap never happened,
/// and a label inside an autumn overlap happened twice — so
/// <see cref="Zone.At"/> rejects, and the two stated policies
/// (<see cref="Zone.AtEarlier"/>, <see cref="Zone.AtLater"/>) stay total.
/// </para>
/// <para>
/// Every expected value here is stated from the IANA rules, never read back
/// from the host. Every case names its zone, so no answer moves with the
/// machine's — which is the whole point of the type taking a <c>Zone</c>.
/// </para>
/// </summary>
public class ZoneConversionTests
{
    // Europe/Stockholm follows the EU rule: forward on the last Sunday of
    // March at 01:00 UTC, back on the last Sunday of October at 01:00 UTC.
    private const string Stockholm = "Europe/Stockholm";

    // Pacific/Auckland runs the year the other way round: forward on the last
    // Sunday of September, back on the first Sunday of April. The two zones
    // cross the hemisphere axis against the gap/overlap axis.
    private const string Auckland = "Pacific/Auckland";

    private static System.DateTime Local(string text) =>
        System.DateTime.ParseExact(
            text, "yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private static DateTimeOffset Utc(string text) =>
        DateTimeOffset.ParseExact(
            text,
            "yyyy-MM-dd'T'HH:mm:ss'Z'",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal
                | System.Globalization.DateTimeStyles.AdjustToUniversal);

    // -----------------------------------------------------------------------
    // A label one instant answers for
    // -----------------------------------------------------------------------

    [Theory]
    // Stockholm keeps +02:00 through the summer.
    [InlineData(Stockholm, "2026-06-11T02:30:00", "2026-06-11T00:30:00Z")]
    // ...and +01:00 through the winter.
    [InlineData(Stockholm, "2026-01-15T08:00:00", "2026-01-15T07:00:00Z")]
    // Auckland is +12:00 in its winter and +13:00 in its summer.
    [InlineData(Auckland, "2026-06-11T12:00:00", "2026-06-11T00:00:00Z")]
    [InlineData(Auckland, "2026-01-15T13:00:00", "2026-01-15T00:00:00Z")]
    // The hour after a spring-forward jump exists exactly once.
    [InlineData(Stockholm, "2026-03-29T03:30:00", "2026-03-29T01:30:00Z")]
    // So does the hour before it.
    [InlineData(Stockholm, "2026-03-29T01:30:00", "2026-03-29T00:30:00Z")]
    public void AnOrdinaryLabel_NamesExactlyOneInstant(string zone, string local, string expected)
    {
        var at = Zone.Named(zone).At(Local(local));

        Assert.True(at.IsOk, $"'{local}' in {zone} was refused");
        Assert.Equal(Utc(expected), at.Value);
    }

    /// <summary>An ordinary label leaves the two policies nothing to choose
    /// between, so both give the one instant.</summary>
    [Theory]
    [InlineData(Stockholm, "2026-06-11T02:30:00", "2026-06-11T00:30:00Z")]
    [InlineData(Auckland, "2026-06-11T12:00:00", "2026-06-11T00:00:00Z")]
    public void AnOrdinaryLabel_MakesTheTwoPoliciesAgree(
        string zone, string local, string expected)
    {
        var z = Zone.Named(zone);

        Assert.Equal(Utc(expected), z.AtEarlier(Local(local)));
        Assert.Equal(Utc(expected), z.AtLater(Local(local)));
    }

    // -----------------------------------------------------------------------
    // A label no instant answers for
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(Stockholm, "2026-03-29T02:00:00")]
    [InlineData(Stockholm, "2026-03-29T02:30:00")]
    [InlineData(Stockholm, "2026-03-29T02:59:59")]
    [InlineData(Auckland, "2026-09-27T02:30:00")]
    public void ALabelInsideAGap_IsSkippedByDaylightSaving(string zone, string local)
    {
        var at = Zone.Named(zone).At(Local(local));

        Assert.True(at.IsError, $"'{local}' in {zone} was accepted");
        Assert.Equal(DaylightSavingFault.SkippedByDaylightSaving, at.Error);
    }

    /// <summary>
    /// The two policies keep answering across a gap, and they DISAGREE — the
    /// label shifted back and the label shifted forward. A test that only
    /// asserted totality would pass with both giving the same instant, which
    /// would be a policy that states nothing.
    /// </summary>
    [Theory]
    [InlineData(Stockholm, "2026-03-29T02:30:00", "2026-03-29T00:30:00Z", "2026-03-29T01:30:00Z")]
    [InlineData(Auckland, "2026-09-27T02:30:00", "2026-09-26T13:30:00Z", "2026-09-26T14:30:00Z")]
    public void ALabelInsideAGap_StillHasBothPolicies(
        string zone, string local, string earlier, string later)
    {
        var z = Zone.Named(zone);

        Assert.Equal(Utc(earlier), z.AtEarlier(Local(local)));
        Assert.Equal(Utc(later), z.AtLater(Local(local)));
        Assert.NotEqual(z.AtEarlier(Local(local)), z.AtLater(Local(local)));
    }

    // -----------------------------------------------------------------------
    // A label two instants answer for
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(Stockholm, "2026-10-25T02:00:00")]
    [InlineData(Stockholm, "2026-10-25T02:30:00")]
    [InlineData(Stockholm, "2026-10-25T02:59:59")]
    [InlineData(Auckland, "2026-04-05T02:30:00")]
    public void ALabelInsideAnOverlap_IsAmbiguousByDaylightSaving(string zone, string local)
    {
        var at = Zone.Named(zone).At(Local(local));

        Assert.True(at.IsError, $"'{local}' in {zone} was accepted");
        Assert.Equal(DaylightSavingFault.AmbiguousByDaylightSaving, at.Error);
    }

    /// <summary>
    /// Both instants an overlap label names read BACK as that label, which is
    /// what makes it ambiguous rather than merely two candidates. The
    /// round-trip is asserted through the projection, so the two directions
    /// answer about one value.
    /// </summary>
    [Theory]
    [InlineData(Stockholm, "2026-10-25T02:30:00", "2026-10-25T00:30:00Z", "2026-10-25T01:30:00Z")]
    [InlineData(Auckland, "2026-04-05T02:30:00", "2026-04-04T13:30:00Z", "2026-04-04T14:30:00Z")]
    public void ALabelInsideAnOverlap_NamesTwoInstantsThatBothReadBack(
        string zone, string local, string earlier, string later)
    {
        var z = Zone.Named(zone);

        Assert.Equal(Utc(earlier), z.AtEarlier(Local(local)));
        Assert.Equal(Utc(later), z.AtLater(Local(local)));
        Assert.Equal(Local(local), z.Project(z.AtEarlier(Local(local))));
        Assert.Equal(Local(local), z.Project(z.AtLater(Local(local))));
    }

    // -----------------------------------------------------------------------
    // The zones that need no database
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("2026-03-29T02:30:00", "2026-03-29T02:30:00Z")]
    [InlineData("2026-10-25T02:30:00", "2026-10-25T02:30:00Z")]
    public void UtcHasNoGapAndNoOverlap(string local, string expected)
    {
        var at = Zone.Utc.At(Local(local));

        Assert.True(at.IsOk);
        Assert.Equal(Utc(expected), at.Value);
        Assert.Equal(Utc(expected), Zone.Utc.AtEarlier(Local(local)));
        Assert.Equal(Utc(expected), Zone.Utc.AtLater(Local(local)));
    }

    [Fact]
    public void AStatedOffsetHasNoGapAndNoOverlap()
    {
        var zone = Zone.FixedOffset(5, 30);
        var local = Local("2026-03-29T02:30:00");

        Assert.True(zone.At(local).IsOk);
        Assert.Equal(Utc("2026-03-28T21:00:00Z"), zone.At(local).Value);
        Assert.Equal(zone.At(local).Value, zone.AtEarlier(local));
        Assert.Equal(zone.At(local).Value, zone.AtLater(local));
    }

    // -----------------------------------------------------------------------
    // The ends of the timeline, and the sub-second part
    // -----------------------------------------------------------------------

    /// <summary>
    /// The conversion saturates rather than throwing, exactly as
    /// <see cref="Zone.Project"/> does. The instant a label at the end of the
    /// range names can fall OUTSIDE the range, and which end depends on which
    /// side of UTC the zone sits — so both sides are crossed against both
    /// ends.
    /// </summary>
    [Theory]
    [InlineData(Stockholm)]
    [InlineData(Auckland)]
    [InlineData("UTC")]
    [InlineData("Pacific/Midway")]
    [InlineData("Pacific/Kiritimati")]
    public void TheEndsOfTheTimeline_AreTotal(string zone)
    {
        var z = Zone.Named(zone);

        foreach (var end in new[] { System.DateTime.MinValue, System.DateTime.MaxValue })
        {
            foreach (var instant in new[] { z.AtEarlier(end), z.AtLater(end) })
            {
                Assert.InRange(
                    instant.UtcTicks, System.DateTime.MinValue.Ticks, System.DateTime.MaxValue.Ticks);
            }

            // `At` is the same walk with a different answer, so it must reach
            // an answer at the ends too rather than throwing on the way.
            var at = z.At(end);
            Assert.True(at.IsOk || at.IsError);
        }
    }

    /// <summary>
    /// The saturating ends, stated rather than sampled. A zone AHEAD of UTC
    /// puts the instant of the FIRST representable label before the start of
    /// the range, and a zone BEHIND UTC puts the instant of the LAST one past
    /// its end. The range itself is the honest answer at each.
    /// </summary>
    [Fact]
    public void ALabelAtEitherEndOfTheRange_Saturates()
    {
        Assert.Equal(
            System.DateTime.MinValue.Ticks,
            Zone.FixedOffset(11, 0).AtEarlier(System.DateTime.MinValue).UtcTicks);
        Assert.Equal(
            System.DateTime.MaxValue.Ticks,
            Zone.FixedOffset(-11, 0).AtLater(System.DateTime.MaxValue).UtcTicks);
    }

    /// <summary>The sub-second part of a label survives the conversion. A
    /// second-resolution round-trip would lose it silently.</summary>
    [Fact]
    public void TheSubSecondPartOfALabel_Survives()
    {
        var local = Local("2026-06-11T02:30:00").AddTicks(1234567);

        var at = Zone.Named(Stockholm).At(local);

        Assert.True(at.IsOk);
        Assert.Equal(Utc("2026-06-11T00:30:00Z").UtcTicks + 1234567, at.Value.UtcTicks);
    }

    /// <summary>A label before the epoch keeps its sub-second part too — the
    /// second count there rounds towards the far past, not towards zero.</summary>
    [Fact]
    public void ALabelBeforeTheEpoch_KeepsItsSubSecondPart()
    {
        var local = Local("1965-06-11T02:30:00").AddTicks(1234567);

        var at = Zone.Utc.At(local);

        Assert.True(at.IsOk);
        Assert.Equal(local.Ticks, at.Value.UtcTicks);
    }
}
