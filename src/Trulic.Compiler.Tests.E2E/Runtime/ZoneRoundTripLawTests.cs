using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Runtime;
using Trulic.Runtime.Tzdb;

namespace Trulic.Compiler.Tests.E2E.Runtime;

/// <summary>
/// What <c>l.atEarlier(z).in(z)</c> gives back, and the two places it is not
/// <c>l</c> (#797, ADR-0029).
/// <para>
/// Both total conversions RELOCATE a label they cannot place, and they do it
/// without saying so — that is what being total costs. An author who reaches
/// for one instead of handling the rejection is owed the law in writing, so it
/// is measured here over the whole bundled release rather than described.
/// </para>
/// <para>
/// The law: projecting back gives the label itself, EXCEPT for a label the
/// clocks skipped, and except at the far end of the timeline. A gap label has
/// no instant at all, so both policies answer with the label shifted past the
/// jump — earlier for one, later for the other. A label before the first
/// instant the host can represent saturates, and the answer reads back as the
/// end of the range rather than as the label.
/// </para>
/// <para>
/// An OVERLAP label is not an exception. Both instants read back as it, so the
/// law holds for both policies there — which is the case a reader most expects
/// to break.
/// </para>
/// </summary>
public class ZoneRoundTripLawTests
{
    private const string Stockholm = "Europe/Stockholm";

    private static Zone Named(string id)
    {
        var zone = Zone.Of(id);
        Assert.True(zone is not null, $"the bundled release carries no zone '{id}'.");
        return zone!;
    }

    /// <summary>
    /// An ordinary label round-trips under both policies, in every zone the
    /// release carries. The label is one no zone has ever put a transition on,
    /// so this is the law's main case at full width.
    /// </summary>
    [Fact]
    public void AnOrdinaryLabel_ReadsBackAsItself_InEveryZone()
    {
        var label = new System.DateTime(2026, 6, 11, 2, 30, 0);
        var broken = new List<string>();

        foreach (var id in ZoneDatabase.Ids)
        {
            var zone = Named(id);
            if (zone.Project(zone.AtEarlier(label)) != label)
                broken.Add($"{id} atEarlier -> {zone.Project(zone.AtEarlier(label)):o}");
            if (zone.Project(zone.AtLater(label)) != label)
                broken.Add($"{id} atLater -> {zone.Project(zone.AtLater(label)):o}");
        }

        Assert.Empty(broken);
        Assert.Equal(598, ZoneDatabase.Ids.Count);
    }

    /// <summary>
    /// An OVERLAP label reads back as itself under both policies. The two
    /// instants differ; the label they carry does not.
    /// </summary>
    [Fact]
    public void AnAmbiguousLabel_ReadsBackAsItself_UnderBothPolicies()
    {
        var zone = Named(Stockholm);
        var label = new System.DateTime(2026, 10, 25, 2, 30, 0);

        Assert.NotEqual(zone.AtEarlier(label), zone.AtLater(label));
        Assert.Equal(label, zone.Project(zone.AtEarlier(label)));
        Assert.Equal(label, zone.Project(zone.AtLater(label)));
    }

    /// <summary>
    /// A GAP label is the exception, and it is the one an author must know
    /// about: the answer is the label moved past the jump, in opposite
    /// directions, and nothing in the value says it moved.
    /// </summary>
    [Fact]
    public void ASkippedLabel_ReadsBackShiftedPastTheJump()
    {
        var zone = Named(Stockholm);
        var label = new System.DateTime(2026, 3, 29, 2, 30, 0);
        var jump = TimeSpan.FromHours(1);

        Assert.Equal(label - jump, zone.Project(zone.AtEarlier(label)));
        Assert.Equal(label + jump, zone.Project(zone.AtLater(label)));
    }

    /// <summary>
    /// A label AT either end of the representable range does not read back as
    /// itself, because the instant it names lies past the end and the answer
    /// saturates there — the same trade <c>Zone.Project</c> already makes going
    /// the other way. Which end a zone loses depends on the sign of its offset,
    /// so both are swept and neither is empty.
    /// </summary>
    [Fact]
    public void ALabelAtEitherEndOfTheRange_Saturates()
    {
        var atMin = new List<string>();
        var atMax = new List<string>();

        foreach (var id in ZoneDatabase.Ids)
        {
            var zone = Named(id);
            if (zone.Project(zone.AtEarlier(System.DateTime.MinValue)) != System.DateTime.MinValue)
                atMin.Add(id);
            if (zone.Project(zone.AtEarlier(System.DateTime.MaxValue)) != System.DateTime.MaxValue)
                atMax.Add(id);
        }

        Assert.NotEmpty(atMin);
        Assert.NotEmpty(atMax);
        Assert.Contains("Africa/Addis_Ababa", atMin);
        // A zone loses the end its offset THERE pushes past, so one whose
        // offset changed sign across its history loses both. Juneau's Local
        // Mean Time is east of the meridian and its modern offset is west.
        Assert.Contains("America/Juneau", atMin.Intersect(atMax, StringComparer.Ordinal));
    }

    /// <summary>
    /// A label a day inside both ends round-trips in every zone, which is what
    /// bounds the exception above: it is the ends themselves, not a band of
    /// unreliable dates. A day is the widest an offset can shift by, measured
    /// in <see cref="ZoneProbeBracketTests"/>.
    /// </summary>
    [Fact]
    public void ALabelADayInsideBothEnds_ReadsBackAsItself()
    {
        var broken = new List<string>();
        var early = System.DateTime.MinValue.AddDays(1);
        var late = System.DateTime.MaxValue.AddDays(-1);

        foreach (var id in ZoneDatabase.Ids)
        {
            var zone = Named(id);
            foreach (var label in new[] { early, late })
                if (zone.Project(zone.AtEarlier(label)) != label)
                    broken.Add($"{id} {label:o} -> {zone.Project(zone.AtEarlier(label)):o}");
        }

        Assert.Empty(broken);
    }

    /// <summary>
    /// The one ordering that holds everywhere, so a rule choosing a policy
    /// knows which way it moves. Swept across every transition the release
    /// records for one zone with a long history.
    /// </summary>
    [Fact]
    public void TheEarlierPolicy_IsNeverAfterTheLater()
    {
        var zone = Named(Stockholm);
        var wrong = new List<string>();

        for (var day = 0; day < 366 * 6; day++)
        {
            var label = new System.DateTime(2020, 1, 1, 2, 30, 0).AddDays(day);
            if (zone.AtEarlier(label) > zone.AtLater(label))
                wrong.Add($"{label:o}");
        }

        Assert.Empty(wrong);
    }
}
