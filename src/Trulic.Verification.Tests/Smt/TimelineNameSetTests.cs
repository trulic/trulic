using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// <see cref="SmtTypeMapping.IsTimelineName"/> must stay the UNION of the two
/// tables its consumers read (#796, ADR-0029).
/// <para>
/// The two disagree by construction. <see cref="SmtTypeMapping.TemporalDomain"/>
/// has no `Duration` row, because a `TimeSpan` spans the whole 64-bit range that the
/// width bound already asserts. `ClassifyTemporalArithmetic` DENOTES a value on
/// a scale for `Instant` and `Duration` only; since #793 it also answers for
/// the three civil names, but by refusing, or by ordering two values of one
/// name to a `Boolean`. Neither of those puts a term on a tick line.
/// </para>
/// <para>
/// A slot rule keyed on the RANGE passed a `LocalDateTime` into an `Instant` slot,
/// since the two ranges are equal. The arithmetic table then had no `LocalDateTime`
/// row, the obligation fell back to the 64-bit `Integer` range, and an overflowing shift reported
/// `Verified`. These rows fail if either table gains a name the union does not
/// carry.
/// </para>
/// </summary>
public class TimelineNameSetTests
{
    /// <summary>Every name ADR-0029 puts on the timeline.</summary>
    public static TheoryData<string> TimelineNames() =>
        new() { "Instant", "Duration", "Date", "Time" };

    /// <summary>Names that must stay OFF it, so ordinary integers still meet.</summary>
    public static TheoryData<string> OffTimelineNames() =>
        new()
        {
            "Integer", "Decimal", "String", "Boolean", "Zone",
            "CalendarDuration",
            // Off the timeline because it is off the Int sort. C# converts a
            // `System.DateTime` to a `DateTimeOffset` through
            // `TimeZoneInfo.Local`, so the two names never shared a tick line
            // (#831).
            "LocalDateTime",
        };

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
    /// Every name temporal arithmetic DENOTES A VALUE ON A SCALE from is on the
    /// timeline — the temporal operands and the result alike. A row added to
    /// `ClassifyTemporalArithmetic` that produces a temporal value over a name
    /// off the timeline fails here.
    /// <para>
    /// The question is the RESULT, not the operand set. `IsTemporalBase` names
    /// the bases the table ANSWERS for, and since #793 that includes `Date`,
    /// `Time` and `LocalDateTime` — which it answers for by REFUSING every operator
    /// but ordering, and ordering denotes a `Boolean`. A refusal and a Boolean
    /// both leave the Int sort untouched, so neither needs a timeline rule, and
    /// `LocalDateTime` stays off the timeline where #831 put it. Its ordering is
    /// refused one tier down, which
    /// <c>ProofRowTypeTests.AnOrderingOverAnUninterpretedName_NamesTheOrdering</c>
    /// holds.
    /// </para>
    /// <para>
    /// A non-temporal operand is exempt on purpose: `Duration * Integer`
    /// denotes a `Duration`, and the whole COUNT is an ordinary integer that
    /// belongs on no timeline.
    /// </para>
    /// <para>
    /// This invariant CHANGED SHAPE with #793; it did not get stronger, and
    /// saying which is the point. The earlier form asked <i>no off-timeline
    /// name may enter <c>IsTemporalBase</c></i>, and it catches a case this one
    /// CANNOT SEE — a name admitted to the predicate while off the timeline,
    /// which is exactly how <c>LocalDateTime</c> arrived. This form catches a case
    /// that one could not — a row that PRODUCES a temporal value over an
    /// off-timeline operand, such as a hypothetical
    /// <c>LocalDateTime + Duration =&gt; LocalDateTime</c>. Neither dominates, and this
    /// form also skips a result name outside <c>IsTemporalBase</c> altogether.
    /// </para>
    /// <para>
    /// The trade was taken because #793 has to widen <c>IsTemporalBase</c> to
    /// the three civil names — a name is in that predicate so the table is
    /// ASKED, and leaving them out is what let <c>Time - Time</c> reach the
    /// host — so the earlier form had to go or be given an exception list. The
    /// half it covered is not lost: <c>LocalDateTime</c>'s ordering is refused one
    /// tier down, which
    /// <c>ProofRowTypeTests.AnOrderingOverAnUninterpretedName_NamesTheOrdering</c>
    /// holds.
    /// </para>
    /// <para>
    /// The name takes the LEFT position only, and both orders are still
    /// covered. <see cref="AllNames"/> and the loop below read one vocabulary,
    /// so the case for <c>other</c> puts the reversed pair through the table;
    /// asserting it here as well would run every ordered pair twice for no row
    /// the class does not already reach.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(AllNames))]
    public void AnyNameTemporalArithmeticDefines_IsOnTheTimeline(string name)
    {
        foreach (var other in SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true))
        {
            foreach (var op in TemporalOperators)
            {
                AssertAScaleRowStaysOnTheTimeline(op, name, other);
            }
        }
    }

    /// <summary>The operators <c>TemporalArithmeticAnalyzer</c> answers for.</summary>
    private static readonly string[] TemporalOperators =
        ["+", "-", "*", "/", "%", "<", "<=", ">", ">="];

    private static void AssertAScaleRowStaysOnTheTimeline(string op, string left, string right)
    {
        var result = ExpressionTypes.ClassifyTemporalArithmetic(op, left, right).Result;
        if (result is null || !ExpressionTypes.IsTemporalBase(result))
            return;

        Assert.True(SmtTypeMapping.IsTimelineName(result),
            $"`{left} {op} {right}` denotes a `{result}`, which is off the timeline");
        foreach (var operand in new[] { left, right })
        {
            if (!ExpressionTypes.IsTemporalBase(operand)) continue;
            Assert.True(SmtTypeMapping.IsTimelineName(operand),
                $"`{left} {op} {right}` denotes a value on a scale, and its `{operand}` "
                + "operand is off the timeline");
        }
    }

    /// <summary>
    /// The axis is DERIVED, not enumerated. A hand-written list cannot fail on
    /// the case it omits: a name added to <see cref="SmtTypeMapping.TemporalDomain"/>
    /// or to `ClassifyTemporalArithmetic` but missing from the list escapes both
    /// theories below, which is the failure AGENTS.md names — "a convergence
    /// gate must DERIVE its axis, not enumerate it".
    /// <para>
    /// <c>SymbolTable.AllBuiltInTypeNames</c> owns "which names are built in",
    /// so it is the domain. Only ONE side of each theory comes from here; the
    /// two tables under test supply the other.
    /// </para>
    /// </summary>
    public static TheoryData<string> AllNames()
    {
        var data = new TheoryData<string>();
        foreach (var n in SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true))
        {
            data.Add(n);
        }
        return data;
    }

    /// <summary>
    /// The derived axis must actually reach the names in question. A domain that
    /// silently stopped covering the timeline would make both theories above
    /// vacuous, and a vacuous gate certifies whatever is already there.
    /// </summary>
    [Fact]
    public void TheDerivedAxis_CoversEveryTimelineName()
    {
        var offered = new HashSet<string>(
            SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true),
            StringComparer.Ordinal);

        foreach (var name in new[] { "Instant", "Duration", "Date", "Time", "LocalDateTime" })
        {
            Assert.True(offered.Contains(name), $"the derived axis omits `{name}`");
        }
    }
}
