using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Runtime.Tzdb;

namespace Trulic.Compiler.Tests.E2E.Runtime;

/// <summary>
/// What the three-probe bracket in <c>Zone.CandidatesFor</c> rests on (#797,
/// ADR-0029).
/// <para>
/// The conversion up samples the offset one day either side of the label and at
/// the label itself, and takes those three as every offset a candidate instant
/// could carry. Two facts make that complete, and they are different KINDS of
/// fact.
/// </para>
/// <para>
/// The first is an invariant of the format: an offset is a shift within a day,
/// so a candidate instant lies inside the bracket. The second is DATA — no zone
/// in the bundled release changes offset twice inside the bracket, which is
/// what keeps three samples enough to see every offset in it. A release that
/// added such a pair would not be refused by anything; it would silently make
/// the middle offset invisible. So both are measured here rather than argued,
/// and the second is measured against the release that ships.
/// </para>
/// </summary>
public class ZoneProbeBracketTests
{
    private const long Day = 86_400L;

    /// <summary>The bracket <c>Zone.CandidatesFor</c> spans: one day either
    /// side of the label.</summary>
    private const long BracketSeconds = 2 * Day;

    private static readonly FieldInfo Transitions =
        typeof(ZoneRules).GetField("_transitions", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static readonly FieldInfo Offsets =
        typeof(ZoneRules).GetField("_offsets", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static IEnumerable<(string Id, long[] Transitions, int[] Offsets)> Release()
    {
        foreach (var id in ZoneDatabase.Ids)
        {
            var rules = ZoneDatabase.Rules(id);
            Assert.True(rules is not null,
                $"the release lists '{id}' and then answers no rules for it, so the sweeps below "
                + "would skip it silently.");
            yield return (
                id, (long[])Transitions.GetValue(rules)!, (int[])Offsets.GetValue(rules)!);
        }
    }

    /// <summary>
    /// Every offset the release records is a shift of less than a day. That is
    /// the bound the bracket needs, and it is not fourteen hours: a Local Mean
    /// Time offset is whatever the meridian gave, and the extreme in the
    /// bundled release is far outside the modern range.
    /// </summary>
    [Fact]
    public void EveryOffsetInTheRelease_ShiftsByLessThanADay()
    {
        var worst = Release()
            .SelectMany(z => z.Offsets.Select(o => (z.Id, Offset: o)))
            .OrderByDescending(x => Math.Abs((long)x.Offset))
            .First();

        Assert.True(Math.Abs((long)worst.Offset) < Day,
            $"'{worst.Id}' records an offset of {worst.Offset}s, which is a day or more. A "
            + "candidate instant would then fall outside the bracket the conversion samples, and "
            + "the label's own offset would never be probed.");
    }

    /// <summary>
    /// No zone changes offset twice inside the bracket. With at most one
    /// transition in it, the two ends carry the offset before and the offset
    /// after, so three samples see every offset the bracket holds. This is the
    /// DATA half, and a release that broke it would break the conversion
    /// silently.
    /// </summary>
    [Fact]
    public void NoZone_ChangesOffsetTwiceInsideTheBracket()
    {
        var tight = new List<string>();
        foreach (var (id, transitions, _) in Release())
        {
            for (var i = 1; i < transitions.Length; i++)
            {
                if (transitions[i] == long.MinValue || transitions[i - 1] == long.MinValue)
                    continue;
                var gap = transitions[i] - transitions[i - 1];
                if (gap > 0 && gap <= BracketSeconds)
                    tight.Add($"{id}: {gap}s apart at {transitions[i - 1]}");
            }
        }

        Assert.True(tight.Count == 0,
            $"release {ZoneDatabase.Version} has {tight.Count} transition pairs inside the "
            + $"{BracketSeconds}s bracket, so a label between them can carry an offset none of "
            + "the three probes sample:\n  " + string.Join("\n  ", tight.Take(20)));
    }

    /// <summary>
    /// The two sweeps above are claims about a walk, and a walk that reads
    /// nothing passes both. Every zone must contribute an offset row, asserted
    /// per zone rather than as one total — an aggregate floor lets a zone go
    /// dark under a green run.
    /// </summary>
    [Fact]
    public void EveryZoneInTheRelease_ContributesRowsToTheSweeps()
    {
        var empty = Release().Where(z => z.Offsets.Length == 0).Select(z => z.Id).ToList();

        Assert.Empty(empty);
        Assert.Equal(ZoneDatabase.Ids.Count, Release().Count());
    }
}
