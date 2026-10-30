using System;
using System.Globalization;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// What `.add(Duration)` does at the edges of each receiver it hangs off
/// (#810, #979).
/// <para>
/// The shift is an INTRINSIC row in <see cref="IntrinsicReceivers"/>, not a
/// <c>TemporalMembers</c> row, so it carries no <c>Rejects</c> and no fault
/// channel. It lowers to the host's own <c>Add</c>, and the host's answer at
/// the edge is the answer the language gives: a <c>Time</c> wraps, and the
/// other three throw. No Trulic rule states either, so §3.1 cites this file
/// rather than describing behaviour nothing re-takes.
/// </para>
/// <para>
/// Both halves are pinned because they disagree with each other. A reader who
/// learns that the shift throws will write a guard the <c>Time</c> receiver
/// does not need, and a reader who learns that it wraps will not guard the
/// three that do.
/// </para>
/// </summary>
public class TemporalAddHostSemanticsTests
{
    private const string Hour = "Duration(\"PT1H\")";

    /// <summary>
    /// A value of each receiver far from its host type's edge, with the Trulic
    /// literal that spells it. The happy row of each probe is built from this
    /// pair rather than written out, so the row states what the host does
    /// instead of what the author remembers.
    /// </summary>
    private static (string Literal, object Value) Safe(string receiver) => receiver switch
    {
        "Instant" => ("Instant(\"2026-01-01T00:00:00Z\")",
            DateTimeOffset.Parse("2026-01-01T00:00:00Z", CultureInfo.InvariantCulture)),
        "LocalDateTime" => ("LocalDateTime(\"2026-01-01T00:00\")",
            System.DateTime.Parse("2026-01-01T00:00", CultureInfo.InvariantCulture)),
        "Time" => ("Time(\"23:30:00\")", new TimeOnly(23, 30, 0)),
        _ => (Hour, TimeSpan.FromHours(1)),
    };

    private static object HostShift(object subject, TimeSpan by) => subject switch
    {
        DateTimeOffset i => i.Add(by),
        System.DateTime d => d.Add(by),
        TimeOnly t => t.Add(by),
        _ => ((TimeSpan)subject).Add(by),
    };

    [Fact]
    public void AddingPastMidnight_WrapsATime()
    {
        var answer = Run("Time", new TimeOnly(23, 30, 0), TimeSpan.FromHours(1));

        Assert.Equal("00:30:00", answer);
    }

    [Fact]
    public void AddingPastTheEndOfTime_ThrowsForAnInstant() =>
        Throws("Instant", DateTimeOffset.MaxValue);

    [Fact]
    public void AddingPastTheEndOfTime_ThrowsForADateTime() =>
        Throws("LocalDateTime", System.DateTime.MaxValue);

    [Fact]
    public void AddingPastTheLongestWindow_ThrowsForADuration() =>
        Throws("Duration", TimeSpan.MaxValue);

    /// <summary>
    /// A real host exception reaches an adopter's call, with no Trulic
    /// diagnostic and no declared fault in front of it.
    /// </summary>
    private static void Throws(string receiver, object subject)
    {
        var thrown = Assert.Throws<TargetInvocationException>(
            () => Run(receiver, subject, TimeSpan.FromDays(1)));

        Assert.NotNull(thrown.InnerException);
    }

    private static string Run(string receiver, object subject, TimeSpan shift)
    {
        var (literal, safe) = Safe(receiver);
        var expected = TrulicText.Of(HostShift(safe, TimeSpan.FromHours(1)));

        return (string)TemporalMemberTableTests.Run(
            "module Test.Components\n"
            + $"pure Read(t: {receiver}, d: Duration): String\n"
            + "  verify \"a shift inside the host's range reads as the host gives it\" {\n"
            + $"    ({literal}, {Hour}) == \"{expected}\"\n"
            + "  }\n"
            + "{\n"
            + "  return (t.add(d)).Text;\n"
            + "}",
            "t.add(d)",
            [subject, shift]);
    }
}
