using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// <see cref="SmtTypeMapping.IsTimelineName"/> must stay the UNION of the two
/// tables its consumers read (#796, ADR-0029).
/// <para>
/// The two disagree by construction. <see cref="SmtTypeMapping.TemporalDomain"/>
/// has no `Duration` row, because a `TimeSpan` spans the whole `Int64` that the
/// width bound already asserts. `ClassifyTemporalArithmetic` has rows for
/// `Instant` and `Duration` only, because those are the bases temporal
/// arithmetic is defined over.
/// </para>
/// <para>
/// A slot rule keyed on the RANGE passed a `DateTime` into an `Instant` slot,
/// since the two ranges are equal. The arithmetic table then had no `DateTime`
/// row, the obligation fell back to `Int64`, and an overflowing shift reported
/// `Verified`. These rows fail if either table gains a name the union does not
/// carry.
/// </para>
/// </summary>
public class TimelineNameSetTests
{
    /// <summary>Every name ADR-0029 puts on the timeline.</summary>
    public static TheoryData<string> TimelineNames() =>
        new() { "Instant", "DateTime", "Duration", "Date", "Time" };

    /// <summary>Names that must stay OFF it, so ordinary integers still meet.</summary>
    public static TheoryData<string> OffTimelineNames() =>
        new() { "Integer", "Int32", "Int64", "Decimal", "String", "Boolean", "Zone", "CalendarDuration" };

    [Theory]
    [MemberData(nameof(TimelineNames))]
    public void EveryTimelineName_IsOnTheTimeline(string name)
        => Assert.True(SmtTypeMapping.IsTimelineName(name));

    [Theory]
    [MemberData(nameof(OffTimelineNames))]
    public void EveryOtherName_IsNot(string name)
        => Assert.False(SmtTypeMapping.IsTimelineName(name));

    /// <summary>
    /// Every name with a host RANGE is on the timeline. A row added to
    /// <see cref="SmtTypeMapping.TemporalDomain"/> alone fails here.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllNames))]
    public void AnyNameCarryingAHostRange_IsOnTheTimeline(string name)
    {
        if (SmtTypeMapping.TemporalDomain(name) is not null)
        {
            Assert.True(SmtTypeMapping.IsTimelineName(name), $"`{name}` carries a host range");
        }
    }

    /// <summary>
    /// Every name temporal ARITHMETIC is defined over is on the timeline. A row
    /// added to `ClassifyTemporalArithmetic`'s base set alone fails here.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllNames))]
    public void AnyNameTemporalArithmeticReads_IsOnTheTimeline(string name)
    {
        if (ExpressionTypes.IsTemporalBase(name))
        {
            Assert.True(SmtTypeMapping.IsTimelineName(name), $"`{name}` bears temporal arithmetic");
        }
    }

    private static readonly string[] EveryName =
    [
        "Instant", "DateTime", "Duration", "Date", "Time",
        "Integer", "Int32", "Int64", "Decimal", "String", "Boolean", "Zone",
        "CalendarDuration",
    ];

    public static TheoryData<string> AllNames()
    {
        var data = new TheoryData<string>();
        foreach (var n in EveryName) data.Add(n);
        return data;
    }
}
