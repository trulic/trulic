using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A value that lands at a typed slot of a <c>verify</c> row answers to the
/// same two rules wherever the row writes it: its text must name a value of
/// the slot (<c>TRULIC2105</c>, <c>TRULIC2114</c>), and its type must fill the
/// slot (<c>TRULIC2115</c>). A <c>Collation</c> slot takes a literal locale
/// text, or an <c>if</c> or <c>match</c> whose every result is one, and nothing
/// else (language reference, "Available Capabilities").
/// <para>
/// The grid crosses the slot with the site the value is written at and the
/// value. A site is the row's leading inputs, or an application on the
/// expected side, in an <c>is { … }</c> predicate, or in a lambda there. An
/// application is <c>it(…)</c>, or, over a <c>pure</c> host, the call of the
/// host by name; a call by name takes no capability, so a capability slot has
/// no call cell. The outcome is a function of the slot and the value alone
/// (<see cref="Outcome"/>), so a site that judges a value differently from the
/// leading inputs fails its cell. Before, an instant text with no offset on
/// the expected side or in a predicate built and read the machine's offset,
/// and any value passed analysis at a <c>Collation</c> slot and failed in the
/// host compiler (<c>TRULIC0001</c>).
/// </para>
/// <para>
/// A clean cell compiles and every row passes. Each host returns 3 only when
/// the slot holds the value the cell writes, and 1 otherwise, so a clean row
/// passes only when the value reaches the call.
/// </para>
/// </summary>
public class RowSlotValueGridTests
{
    private const string HostMarker = "/// The host of the row.";

    /// <param name="Name">The host function.</param>
    /// <param name="SlotName">How a refusal names the slot.</param>
    /// <param name="Before">The arguments before the slot's value.</param>
    /// <param name="ByName">Whether a call of the host by name fills the slot.</param>
    public sealed record Slot(
        string Id, string Name, string Header, string Body, string Default, string Before, string SlotName, bool ByName,
        IReadOnlyDictionary<string, string> Values);

    private static readonly Slot InstantParameter = new(
        "instant-parameter", "At", "pure At(t: Instant): Integer",
        "return if (t > Instant(\"2026-02-01T00:00:00Z\")) { 3 } else { 1 };",
        "(\"2026-01-01T00:00:00Z\") == 1", "", "parameter 't'", ByName: true,
        new Dictionary<string, string>
        {
            ["valid"] = "\"2026-03-01T00:00:00Z\"",
            ["unreadable"] = "\"2026-03-01T00:00:00\"",
            ["wrong-type"] = "5",
            ["computed"] = "\"2026-03-01T00:00:00\" + \"Z\"",
            ["none"] = "None",
        });

    private static readonly Slot IntegerParameter = new(
        "integer-parameter", "Inc", "pure Inc(n: Integer): Integer",
        "return if (n > 1) { 3 } else { 1 };",
        "(1) == 1", "", "parameter 'n'", ByName: true,
        new Dictionary<string, string>
        {
            ["valid"] = "2",
            ["wrong-type"] = "\"2\"",
            ["computed"] = "1 + 1",
            ["none"] = "None",
        });

    /// <summary>A zoneless label: a text that states a zone is no
    /// <c>LocalDateTime</c>, and the host would read it in the machine's
    /// zone.</summary>
    private static readonly Slot LocalDateTimeParameter = new(
        "local-date-time-parameter", "Wall", "pure Wall(t: LocalDateTime): Integer",
        "return if (t > LocalDateTime(\"2026-02-01T00:00:00\")) { 3 } else { 1 };",
        "(\"2026-01-01T00:00:00\") == 1", "", "parameter 't'", ByName: true,
        new Dictionary<string, string>
        {
            ["valid"] = "\"2026-03-01T09:30:00\"",
            ["unreadable"] = "\"2026-03-01T09:30:00Z\"",
            ["wrong-type"] = "5",
            ["computed"] = "\"2026-03-01T09:30\" + \":00\"",
            ["none"] = "None",
        });

    private static readonly Slot UuidParameter = new(
        "uuid-parameter", "Known", "pure Known(u: Uuid): Integer",
        "return if (u == Uuid(\"00000000-0000-0000-0000-000000000002\")) { 3 } else { 1 };",
        "(\"00000000-0000-0000-0000-000000000001\") == 1", "", "parameter 'u'", ByName: true,
        new Dictionary<string, string>
        {
            ["valid"] = "\"00000000-0000-0000-0000-000000000002\"",
            ["unreadable"] = "\"not-a-uuid\"",
            ["wrong-type"] = "5",
            ["computed"] = "\"00000000-0000-0000-0000-00000000000\" + \"2\"",
            ["none"] = "None",
        });

    private static readonly Slot Moment = new(
        "moment", "One", "contextual One(n: Integer): Integer\n  using [Moment]",
        "return if (Moment > Instant(\"2026-02-01T00:00:00Z\")) { n + 2 } else { n };",
        "(1) == 1", "1, ", "capability 'Moment'", ByName: false,
        new Dictionary<string, string>
        {
            ["valid"] = "\"2026-03-01T00:00:00Z\"",
            ["unreadable"] = "\"2026-03-01T00:00:00\"",
            ["wrong-type"] = "5",
            ["computed"] = "\"2026-03-01T00:00:00\" + \"Z\"",
            ["none"] = "None",
        });

    private static readonly Slot CauseId = new(
        "cause-id", "Caused", "contextual Caused(n: Integer): Integer\n  using [CauseId]",
        "return if (CauseId == Uuid(\"00000000-0000-0000-0000-000000000002\")) { n + 2 } else { n };",
        "(1) == 1", "1, ", "capability 'CauseId'", ByName: false,
        new Dictionary<string, string>
        {
            ["valid"] = "\"00000000-0000-0000-0000-000000000002\"",
            ["unreadable"] = "\"not-a-uuid\"",
            ["wrong-type"] = "5",
            ["computed"] = "\"00000000-0000-0000-0000-00000000000\" + \"2\"",
            ["none"] = "None",
        });

    /// <summary>A linguistic order puts <c>a</c> before <c>B</c>; the default
    /// code-point order does not.</summary>
    private static readonly Slot Collation = new(
        "collation", "Ranked", "contextual Ranked(n: Integer): Integer\n  using [Collation]",
        "return if ([\"B\", \"a\"].sort(x => x, Collation) == [\"a\", \"B\"]) { n + 2 } else { n };",
        "(1) == 1", "1, ", "capability 'Collation'", ByName: false,
        new Dictionary<string, string>
        {
            ["valid"] = "\"en\"",
            ["unreadable"] = "\"xx-XX\"",
            ["wrong-type"] = "5",
            ["computed"] = "\"e\" + \"n\"",
            ["none"] = "None",
        });

    private static readonly Slot[] Slots =
        [InstantParameter, IntegerParameter, LocalDateTimeParameter, UuidParameter, Moment, CauseId, Collation];

    /// <summary>
    /// The one outcome of a value at a slot: null for clean, else the code of
    /// the one error, at the value. A text that names no value of the slot is
    /// the literal-text rule's; any other value whose type is not the slot's
    /// is <c>TRULIC2115</c>, a computed <c>String</c> at a <c>Collation</c>
    /// slot among them. A <c>None</c> is the typing pass's at every slot.
    /// </summary>
    private static string? Outcome(Slot slot, string value) => (slot.Id, value) switch
    {
        (_, "valid") => null,
        (_, "none") => DiagnosticCodes.TypeNotInferred,
        ("integer-parameter", "computed") => null,
        ("instant-parameter" or "moment", "unreadable") => DiagnosticCodes.InstantLiteralWithoutOffset,
        ("local-date-time-parameter", "unreadable") => DiagnosticCodes.ZonedDateTimeLiteral,
        (_, "unreadable") => DiagnosticCodes.ScalarLiteralNamesNoValue,
        _ => DiagnosticCodes.ScalarSlotTypeMismatch,
    };

    /// <summary>A site: the row, given the valid leading inputs and the
    /// application <c>X</c>.</summary>
    public sealed record Site(string Id, bool ByName, Func<string, string> Row);

    private static readonly Site[] Sites =
    [
        new("leading", ByName: false, _ => "X == 3"),
        new("expected", ByName: false, lead => $"{lead} == X"),
        new("predicate", ByName: false, lead => $"{lead} is {{ X == 3 }}"),
        new("lambda", ByName: false, lead => $"{lead} == [0].fold(0, acc => x => acc + X)"),
        new("expected-by-name", ByName: true, lead => $"{lead} == X"),
        new("predicate-by-name", ByName: true, lead => $"{lead} is {{ X == 3 }}"),
        new("lambda-by-name", ByName: true, lead => $"{lead} == [0].fold(0, acc => x => acc + X)"),
    ];

    public static TheoryData<string, string, string> Cells()
    {
        var cells = new TheoryData<string, string, string>();
        foreach (var slot in Slots)
            foreach (var site in Sites.Where(site => !site.ByName || slot.ByName))
                foreach (var value in slot.Values.Keys)
                    cells.Add(slot.Id, site.Id, value);
        return cells;
    }

    /// <summary>
    /// A clean cell compiles and its rows pass. A refused cell has exactly one
    /// error: the cell's code, at the value, naming the slot where the code is
    /// a slot rule's (a <c>None</c>'s message names no slot).
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_HasItsExactOutcome(string slotId, string siteId, string valueId)
    {
        var slot = Slots.Single(s => s.Id == slotId);
        var site = Sites.Single(s => s.Id == siteId);
        var value = slot.Values[valueId];
        var (source, valueAt) = Program(slot, site, value);

        if (Outcome(slot, valueId) is not { } code)
        {
            VerifyPredicateEmitGridTests.AssertCleanAndEveryRowPasses(source);
            return;
        }

        var error = Assert.Single(Errors(source));
        Assert.Equal(code, error.Code);
        Assert.Equal(valueAt, error.Location);
        if (code == DiagnosticCodes.TypeNotInferred)
            return;
        Assert.Contains(slot.SlotName, error.Message, StringComparison.Ordinal);
        Assert.Contains($"function '{slot.Name}'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>The cell counts, by outcome, so a cell that moves bucket fails here as well as in its own row.</summary>
    [Fact]
    public void TheGrid_HasThisManyCellsInEachOutcome()
    {
        var outcomes = Slots
            .SelectMany(slot => Sites
                .Where(site => !site.ByName || slot.ByName)
                .SelectMany(_ => slot.Values.Keys.Select(value => Outcome(slot, value) ?? "clean")))
            .GroupBy(outcome => outcome)
            .ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(7, Slots.Length);
        Assert.Equal(7, Sites.Length);
        Assert.Equal(
            new Dictionary<string, int>
            {
                ["clean"] = 47,
                [DiagnosticCodes.InstantLiteralWithoutOffset] = 11,
                [DiagnosticCodes.ZonedDateTimeLiteral] = 7,
                [DiagnosticCodes.ScalarLiteralNamesNoValue] = 15,
                [DiagnosticCodes.ScalarSlotTypeMismatch] = 73,
                [DiagnosticCodes.TypeNotInferred] = 40,
            },
            outcomes);
    }

    /// <summary>
    /// The expected side holds typed slots that are no call's: a field an
    /// <c>is { … }</c> item names and a field of the member a <c>rejects</c>
    /// row names. An instant text there takes its offset from the text too.
    /// </summary>
    [Theory]
    [InlineData("2026-03-01T00:00:00", "is { At: TEXT }")]
    [InlineData("2026-01-20T12:00:00", "rejects TooEarly { At: TEXT }")]
    [InlineData("2026-01-20T12:00:00", "rejects TimeError.TooEarly { At: TEXT }")]
    [InlineData("2026-01-20T12:00:00", "rejects TimeError.TooEarly(TEXT)")]
    public void AnExpectedField_RefusesAnInstantTextWithNoOffset(string moment, string expectation)
    {
        string Source(string text) =>
            "module Rows.ExpectedFields\n\n"
            + "/// A moment.\nshape Box {\n  At: Instant\n}\n\n"
            + "/// Why a moment is refused.\nerror TimeError {\n  TooEarly(At: Instant)\n}\n\n"
            + "pure Wrap(t: Instant): Box\n  rejects TimeError\n  verify \"rows\" {\n"
            + "    (\"2026-03-01T00:00:00Z\") == Box { At: \"2026-03-01T00:00:00Z\" }\n"
            + "    (\"2026-01-01T00:00:00Z\") rejects TooEarly\n"
            + $"    (\"{moment}Z\") {expectation.Replace("TEXT", text, StringComparison.Ordinal)}\n"
            + "  }\n{\n  if (t < Instant(\"2026-02-01T00:00:00Z\")) {\n    reject TooEarly { At: t };\n  }\n"
            + "  return Box { At: t };\n}\n";

        VerifyPredicateEmitGridTests.AssertCleanAndEveryRowPasses(Source($"\"{moment}Z\""));

        var source = Source($"\"{moment}\"");
        var error = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.InstantLiteralWithoutOffset, error.Code);
        Assert.Equal(LocationOf(source, source.IndexOf($"\"{moment}\"", StringComparison.Ordinal)), error.Location);
        Assert.Contains("field 'At'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A transition row's <c>rejects</c> payload is judged once, in
    /// each spelling of the member.</summary>
    [Theory]
    [InlineData("Err.Late { At: TEXT }")]
    [InlineData("Err.Late(TEXT)")]
    [InlineData("Late { At: TEXT }")]
    public void ATransitionRejectsPayload_RefusesAnInstantTextWithNoOffset(string member)
    {
        string Source(string text) =>
            "module Rows.TransitionPayloads\n\n"
            + "/// Why a document is refused.\nerror Err {\n  Late(At: Instant)\n}\n\n"
            + "/// A document.\nunion Doc {\n  Draft\n  Full\n\n  transitions {\n    init Draft\n"
            + "    Go(at: Instant): [Draft, Full] => Full\n"
            + "      check at < Instant(\"2026-06-01T00:00:00Z\") rejects Err.Late { At: at }\n\n"
            + "    verify \"rows\" {\n      Go(Draft, \"2026-03-01T00:00:00Z\") is Full\n"
            + $"      Go(Full, \"2026-07-01T00:00:00Z\") rejects {member.Replace("TEXT", text, StringComparison.Ordinal)}\n"
            + "    }\n  }\n}\n";

        VerifyPredicateEmitGridTests.AssertCleanAndEveryRowPasses(Source("\"2026-07-01T00:00:00Z\""));

        var source = Source("\"2026-07-01T00:00:00\"");
        var error = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.InstantLiteralWithoutOffset, error.Code);
        Assert.Equal(LocationOf(source, source.IndexOf("\"2026-07-01T00:00:00\"", StringComparison.Ordinal)), error.Location);
        Assert.Contains("field 'At' of variant 'Err.Late'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// An event an <c>emits</c> expectation names is a value at the event's
    /// payload fields, and a call nested in it fills that call's parameters:
    /// an instant text takes its offset from the text there too.
    /// </summary>
    [Theory]
    [InlineData("Ev.Seen { At: TEXT }", "payload field 'At' of variant 'Ev.Seen'")]
    [InlineData("Ev.Seen(TEXT)", "payload field 'At' of variant 'Ev.Seen'")]
    [InlineData("Ev.Seen { At: Hold(TEXT) }", "parameter 't' of function 'Hold'")]
    public void AnEmittedEvent_RefusesAnInstantTextWithNoOffset(string emitted, string slot)
    {
        string Source(string text) =>
            "module Rows.EmittedEvents\n\n"
            + "/// What a stamp emits.\nunion Ev {\n  Seen(At: Instant)\n}\n\n"
            + "pure Hold(t: Instant): Instant\n  verify \"rows\" {\n"
            + "    (\"2026-01-01T00:00:00Z\") == \"2026-01-01T00:00:00Z\"\n  }\n{\n  return t;\n}\n\n"
            + "contextual Stamp(t: Instant): Integer\n  using [Moment]\n  verify \"rows\" {\n"
            + $"    (\"2026-03-01T00:00:00Z\") == 0 emits [{emitted.Replace("TEXT", text, StringComparison.Ordinal)}]\n"
            + "  }\n{\n  emit Ev.Seen { At: t };\n  return 0;\n}\n";

        VerifyPredicateEmitGridTests.AssertCleanAndEveryRowPasses(Source("\"2026-03-01T00:00:00Z\""));

        var source = Source("\"2026-03-01T00:00:00\"");
        var error = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.InstantLiteralWithoutOffset, error.Code);
        Assert.Equal(LocationOf(source, source.IndexOf("\"2026-03-01T00:00:00\"", StringComparison.Ordinal)), error.Location);
        Assert.Contains(slot, error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A <c>Collation</c> slot takes a value whose every result is a literal
    /// locale text: the literal, or an <c>if</c> or <c>match</c> of them, which
    /// is judged result by result. A name bound to a text, a lambda's binder
    /// among them, and a result that is no text are <c>TRULIC2115</c>, at that
    /// value. <paramref name="refusedAt"/> is where the refused value starts,
    /// or null for a clean row, which compiles and passes.
    /// </summary>
    [Theory]
    [InlineData("(1, if (1 > 0) { \"en\" } else { \"sv\" }) == 3", null)]
    [InlineData("(1, match 1 { 1 => \"en\", _ => \"sv\" }) == 3", null)]
    [InlineData("(1, \"en\") == it(1, if (1 > 0) { \"en\" } else { \"sv\" })", null)]
    [InlineData("(1, \"en\") == [\"en\"].fold(0, acc => l => acc + it(1, l))", "l))")]
    [InlineData("(1, if (1 > 0) { \"en\" } else { 5 }) == 3", "5 }")]
    public void ACollationSlot_TakesOnlyResultsThatAreLiteralTexts(string row, string? refusedAt)
    {
        var source = "module Rows.CollationBranches\n\n"
            + $"{HostMarker}\n{Collation.Header}\n  verify \"rows\" {{\n"
            + $"    (1, \"en\") == 3\n    {Collation.Default}\n    {row}\n  }}\n{{\n  {Collation.Body}\n}}\n";

        if (refusedAt is null)
        {
            VerifyPredicateEmitGridTests.AssertCleanAndEveryRowPasses(source);
            return;
        }

        var error = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.Equal(LocationOf(source, source.IndexOf(row, StringComparison.Ordinal) + row.IndexOf(refusedAt, StringComparison.Ordinal)), error.Location);
        Assert.Contains("cannot fill the `Collation` slot required here by capability 'Collation' of function 'Ranked'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>The program with the cell's row, and where the cell's value starts.</summary>
    private static (string Source, SourceLocation ValueAt) Program(Slot slot, Site site, string value)
    {
        var valid = slot.Values["valid"];
        var lead = $"({slot.Before}{valid})";
        var head = site.ByName ? slot.Name : site.Id == "leading" ? "" : "it";
        var application = $"{head}({slot.Before}{value})";
        var row = site.Row(lead);
        var marker = row.IndexOf('X', StringComparison.Ordinal);
        row = row[..marker] + application + row[(marker + 1)..];
        var prefix = "module Rows.SlotValues\n\n"
            + $"{HostMarker}\n{slot.Header}\n  verify \"rows\" {{\n    {lead} == 3\n    {slot.Default}\n    ";
        var source = prefix + row + $"\n  }}\n{{\n  {slot.Body}\n}}\n";
        var valueIndex = prefix.Length + marker + head.Length + 1 + slot.Before.Length;
        return (source, LocationOf(source, valueIndex));
    }

    private static SourceLocation LocationOf(string source, int index)
    {
        var line = 1;
        var lineStart = 0;
        for (var i = 0; i < index; i++)
            if (source[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        return new SourceLocation(line, index - lineStart + 1);
    }

    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
}
