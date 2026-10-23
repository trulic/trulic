using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Every row of <c>TemporalMembers</c>, run through the emitter rather than
/// restated (#795, ADR-0029).
/// <para>
/// The axis is DERIVED from the table itself, so a member added later is
/// executed here with no edit. Three rows — <c>Date.Month</c>,
/// <c>Time.Minute</c> and <c>Time.Second</c> — were reached by no test, probe,
/// example or doc snippet before this existed, and a row lowering to the wrong
/// host member would have shipped green.
/// </para>
/// <para>
/// Compiling is not enough. <c>.Date</c> on a host <c>System.DateTime</c> gives
/// another <c>System.DateTime</c>, so a wrong lowering can compile and answer
/// wrongly. Every row is EXECUTED against one instant whose components are all
/// distinct.
/// </para>
/// </summary>
public class TemporalMemberTableTests
{
    /// <summary>
    /// 2026-02-11T23:30:17Z read in Stockholm is 2026-02-12T00:30:17 — a
    /// Thursday, day 43 of a 28-day month. Every component differs from every
    /// other, so a row lowering to a NEIGHBOURING host member fails rather than
    /// coinciding.
    /// </summary>
    private const string Instant = "2026-02-11T23:30:17Z";

    private static readonly Dictionary<string, string> Expected = new(StringComparer.Ordinal)
    {
        ["Instant.in"] = "2026-02-12T00:30:17",
        ["Date.Year"] = "2026",
        ["Date.Month"] = "2",
        ["Date.Day"] = "12",
        ["Date.DayOfYear"] = "43",
        ["Date.DayOfWeek"] = "Thursday",
        ["Date.startOfMonth"] = "2026-02-01",
        ["Date.endOfMonth"] = "2026-02-28",
        ["Date.daysInMonth"] = "28",
        ["Date.daysUntil"] = "3",
        ["Time.Hour"] = "0",
        ["Time.Minute"] = "30",
        ["Time.Second"] = "17",
        ["LocalDateTime.Date"] = "2026-02-12",
        ["LocalDateTime.Time"] = "00:30:17",
        ["LocalDateTime.startOfDay"] = "2026-02-12T00:00:00",
        // The label 2026-02-12T00:30:17 is neither skipped nor ambiguous in
        // Stockholm, so all three conversions up agree on the instant the
        // projection started from — rendered as §3.12's invariant text, which
        // carries an instant's offset.
        ["LocalDateTime.at"] = "2026-02-11T23:30:17.0000000+00:00",
        ["LocalDateTime.atEarlier"] = "2026-02-11T23:30:17.0000000+00:00",
        ["LocalDateTime.atLater"] = "2026-02-11T23:30:17.0000000+00:00",
        // A calendar shift by `Span` — fourteen months and three days — from
        // 2026-02-12. Neither receiver's day is one a shifted month can miss,
        // so `plus` and `plusClamping` agree here and the day they DISAGREE on
        // is pinned by `probes/798-a-day-the-shifted-month-does-not-have/`.
        ["Date.plus"] = "2027-04-15",
        ["Date.plusClamping"] = "2027-04-15",
        ["Date.calendarDurationUntil"] = "P3D",
        ["LocalDateTime.plus"] = "2027-04-15T00:30:17",
        ["LocalDateTime.plusClamping"] = "2027-04-15T00:30:17",
        ["LocalDateTime.calendarDurationUntil"] = "P3D",
    };

    /// <summary>The span every calendar-shift row takes: fourteen months and
    /// three days, so a row that dropped either count answers differently from
    /// one that kept both.</summary>
    private const string Span = "CalendarDuration.Of(1, 2, 3)";

    /// <summary>The Trulic expression that reaches one row, from the projection
    /// outward. Derived from the row's RECEIVER, so nothing is hand-listed
    /// twice.</summary>
    private static string ExpressionFor(TemporalMembers.Member member)
    {
        var arguments = member.Arity == 0 ? "" : $"({ArgumentFor(member)})";
        return member.Receiver switch
        {
            "Instant" => "at.in(zone)",
            "LocalDateTime" => $"at.in(zone).{member.Name}{arguments}",
            "Date" => $"at.in(zone).Date.{member.Name}{arguments}",
            "Time" => $"at.in(zone).Time.{member.Name}{arguments}",
            _ => throw new ArgumentOutOfRangeException(
                nameof(member), member.Receiver, "no expression shape for this receiver"),
        };
    }

    /// <summary>
    /// The label <see cref="Instant"/> reads as in the harness zone, so a
    /// conversion UP starts from the value the projection produced and the two
    /// directions meet on one instant.
    /// </summary>
    private const string Label = "2026-02-12T00:30:17";

    /// <summary>Stockholm's gap and overlap labels, stated from the EU rule:
    /// forward on the last Sunday of March, back on the last Sunday of
    /// October.</summary>
    private const string GapLabel = "2026-03-29T02:30:00";

    private const string OverlapLabel = "2026-10-25T02:30:00";

    /// <summary>An argument of the type the row takes. It is derived from the
    /// row, so a member added later needs one edit for its own type
    /// alone.</summary>
    private static string ArgumentFor(TemporalMembers.Member member) => member.Argument switch
    {
        "Zone" => "zone",
        // Three days after the instant above. The count is then neither zero
        // nor a value another row already answers with.
        "Date" => $"Instant(\"{Later}\").in(zone).Date",
        "LocalDateTime" => $"Instant(\"{Later}\").in(zone)",
        "CalendarDuration" => Span,
        _ => throw new ArgumentOutOfRangeException(
            nameof(member), member.Argument, "no argument shape for this type"),
    };

    /// <summary>The second instant, three civil days after
    /// <see cref="Instant"/> in the same zone.</summary>
    private const string Later = "2026-02-14T23:30:17Z";

    public static TheoryData<string, string> Rows()
    {
        var data = new TheoryData<string, string>();
        foreach (var member in TemporalMembers.All)
            data.Add(member.Receiver, member.Name);
        return data;
    }

    /// <summary>
    /// Every row analyses clean, compiles, and answers. The expected value is
    /// written down in THIS file while the row list comes from the table, so
    /// the two sides come from different places.
    /// </summary>
    [Theory]
    [MemberData(nameof(Rows))]
    public void EveryRow_LowersAndAnswers(string receiver, string name)
    {
        var member = TemporalMembers.Of(receiver, name)!.Value;
        var key = $"{receiver}.{name}";

        Assert.True(Expected.ContainsKey(key), $"no expected value for the '{key}' row");

        Assert.Equal(
            Expected[key],
            member.Rejects is null
                ? Answer(ExpressionFor(member), Expected[key])
                : RejectingAnswer(member, Expected[key]));
    }

    /// <summary>
    /// The expectation table covers the row table EXACTLY. Without this a row
    /// added to the table and not here would fail one cell above with a
    /// message about a missing expectation, and a STALE expectation for a
    /// removed row would never be noticed at all.
    /// </summary>
    [Fact]
    public void TheExpectations_CoverTheTableExactly()
    {
        var rows = TemporalMembers.All
            .Select(m => $"{m.Receiver}.{m.Name}")
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(rows);
        Assert.Equal(rows, Expected.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// The receivers the table answers for are exactly the four time types, so
    /// <see cref="ExpressionFor"/> covers the axis rather than sampling it.
    /// </summary>
    [Fact]
    public void TheReceivers_AreTheFourTimeTypes()
    {
        Assert.Equal(
            ["Date", "Instant", "LocalDateTime", "Time"],
            TemporalMembers.ReceiverTypes.OrderBy(r => r, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// Runs one component through the whole pipeline and renders the answer as
    /// text, so one harness serves every result type the table produces.
    /// </summary>
    private static string Answer(string expression, string expected) =>
        (string)Run(
            "module Test.Components\n"
            + "pure Read(at: Instant, zone: Zone): String\n"
            + "  verify \"the component reads as stated\" {\n"
            + $"    (Instant(\"{Instant}\"), Zone.Of(\"Europe/Stockholm\")) == \"{expected}\"\n"
            + "  }\n"
            + "{\n"
            + $"  return ({expression}).text;\n"
            + "}",
            expression,
            [DateTimeOffset.Parse(Instant, System.Globalization.CultureInfo.InvariantCulture),
             Trulic.Runtime.Zone.Of("Europe/Stockholm")!]);

    /// <summary>
    /// A REJECTING row takes the second shape: the rule declares the channel
    /// and its <c>verify</c> block demonstrates every kind, because Contract
    /// Rejection Obligations will not let it ship otherwise (#797). The
    /// receiver, the argument and the channel come from the ROW; only the
    /// values that reach each kind are written here, because which input
    /// refuses is a fact about the domain rather than about the table.
    /// <para>
    /// The civil conversion takes its label directly rather than through a
    /// round trip, since no instant projects onto a gap label — that is what a
    /// gap means.
    /// </para>
    /// </summary>
    private static string RejectingAnswer(TemporalMembers.Member member, string expected)
    {
        var expression = $"subject.{member.Name}({ArgumentFor(member)})";
        var (second, happy, refusing, arguments) = RejectingInputs(member);

        var outcome = Run(
            "module Test.Components\n"
            + $"pure Read(subject: {member.Receiver}, {second}): String\n"
            + $"  rejects {member.Rejects}\n"
            + "  verify \"the conversion reads as stated\" {\n"
            + $"    ({happy}) == \"{expected}\"\n"
            + refusing
            + "  }\n"
            + "{\n"
            // The conversion is BOUND rather than rendered in place: a
            // rejecting call propagates where a statement can carry the
            // `Result`, and `.text` over the wrapper would render the wrapper.
            + $"  let up = {expression};\n"
            + "  return up.text;\n"
            + "}",
            expression,
            arguments);

        // Read through the `Result` shape rather than a named channel, so one
        // harness serves every error union the table rejects with.
        var shape = outcome.GetType();
        Assert.True(
            (bool)shape.GetProperty("IsOk")!.GetValue(outcome)!,
            $"'{expression}' refused an input the row says it answers");
        return (string)shape.GetProperty("Value")!.GetValue(outcome)!;
    }

    /// <summary>
    /// The second parameter, the row inputs that answer, the rows that refuse
    /// and the host arguments, for one rejecting channel.
    /// </summary>
    private static (string Second, string Happy, string Refusing, object[] Arguments)
        RejectingInputs(TemporalMembers.Member member) => member.Rejects switch
    {
        "DaylightSavingFault" => (
            "zone: Zone",
            $"LocalDateTime(\"{Label}\"), Zone.Of(\"Europe/Stockholm\")",
            $"    (LocalDateTime(\"{GapLabel}\"), Zone.Of(\"Europe/Stockholm\"))\n"
                + "      rejects DaylightSavingFault.SkippedByDaylightSaving\n"
                + $"    (LocalDateTime(\"{OverlapLabel}\"), Zone.Of(\"Europe/Stockholm\"))\n"
                + "      rejects DaylightSavingFault.AmbiguousByDaylightSaving\n",
            [System.DateTime.ParseExact(
                 Label, "yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
             Trulic.Runtime.Zone.Of("Europe/Stockholm")!]),

        // 31 January shifted by one month names 31 February, and the day that
        // month does not have is the whole of this channel.
        "CalendarShiftFault" when member.Receiver == "Date" => (
            "span: CalendarDuration",
            $"Date(\"{LabelDate}\"), {Span}",
            $"    (Date(\"{ShortMonthDate}\"), CalendarDuration.Months(1))\n"
                + "      rejects CalendarShiftFault.NoSuchDayInMonth\n",
            [DateOnly.ParseExact(
                 LabelDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
             Trulic.Runtime.CalendarDuration.Of(1, 2, 3)]),

        "CalendarShiftFault" => (
            "span: CalendarDuration",
            $"LocalDateTime(\"{Label}\"), {Span}",
            $"    (LocalDateTime(\"{ShortMonthDate}T00:30:17\"), CalendarDuration.Months(1))\n"
                + "      rejects CalendarShiftFault.NoSuchDayInMonth\n",
            [System.DateTime.ParseExact(
                 Label, "yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
             Trulic.Runtime.CalendarDuration.Of(1, 2, 3)]),

        _ => throw new ArgumentOutOfRangeException(
            nameof(member), member.Rejects, "no rejecting fixture for this channel"),
    };

    /// <summary>The calendar day <see cref="Label"/> falls on.</summary>
    private const string LabelDate = "2026-02-12";

    /// <summary>A day no shorter month has, so shifting it by one month names
    /// no date.</summary>
    private const string ShortMonthDate = "2026-01-31";

    /// <summary>
    /// Emits, compiles and RUNS one <c>Test.Components.Read</c>. Shared with
    /// <see cref="TemporalAddHostSemanticsTests"/>, which asks the same question
    /// of a member this table has no row for.
    /// </summary>
    internal static object Run(string source, string expression, object[] arguments)
    {
        var module = TrulicParser.Parse(source);

        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"  {d.Code}: {d.Message}")
            .ToList();
        Assert.True(
            errors.Count == 0,
            $"'{expression}' reported analysis errors:\n" + string.Join("\n", errors));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "Components_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(
            result.Success,
            $"'{expression}' emitted C# that does not compile:\n" + string.Join(
                "\n",
                result.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => "  " + d.GetMessage())));

        var read = Assembly.Load(stream.ToArray())
            .GetType("Test.Components.ComponentsFunctions")!
            .GetMethod("Read", BindingFlags.Public | BindingFlags.Static)!;

        return read.Invoke(null, arguments)!;
    }

    private const string BeginMarker =
        "<!-- BEGIN GENERATED: temporal-members (TemporalMemberTableTests) -->";

    private const string EndMarker = "<!-- END GENERATED: temporal-members -->";

    /// <summary>
    /// §3.1's per-receiver table is written from this one, not beside it. Hand
    /// written it omitted <c>Instant.in</c> and could not disagree with anything
    /// — the same shape §3.12's Receiver column had before #810 derived it.
    /// Regenerate with <c>UPDATE_GOLDENS=1</c>.
    /// </summary>
    [Fact]
    public void ReferenceDoc_TemporalTable_MatchesTheMemberTable()
    {
        var docPath = Path.Combine(GoldenFile.RepoRoot(), "docs", "language-reference.md");
        var doc = File.ReadAllText(docPath).Replace("\r\n", "\n");

        var begin = doc.IndexOf(BeginMarker, StringComparison.Ordinal);
        var end = doc.IndexOf(EndMarker, StringComparison.Ordinal);
        Assert.True(begin >= 0 && end > begin,
            $"Temporal-table markers not found in {docPath}.");

        var newRegion = BeginMarker + "\n\n" + BuildTable() + "\n\n" + EndMarker;
        var updated = doc[..begin] + newRegion + doc[(end + EndMarker.Length)..];

        if (GoldenFile.UpdateGoldens)
        {
            File.WriteAllText(docPath, updated);
            return;
        }

        Assert.True(doc == updated,
            "docs/language-reference.md §3.1's per-receiver time table is out of sync with "
            + "TemporalMembers. Regenerate with UPDATE_GOLDENS=1 dotnet test.");
    }

    private static string BuildTable()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("| Receiver | Members |\n");
        sb.Append("| :--- | :--- |\n");
        foreach (var receiver in TemporalMembers.ReceiverTypes.OrderBy(r => r, StringComparer.Ordinal))
        {
            var members = TemporalMembers.All
                .Where(m => string.Equals(m.Receiver, receiver, StringComparison.Ordinal))
                .Select(m => m.Argument is null ? $"`.{m.Name}`" : $"`.{m.Name}({m.Argument})`");
            sb.Append($"| `{receiver}` | {string.Join(" ", members)} |\n");
        }
        return sb.ToString().TrimEnd('\n');
    }
}
