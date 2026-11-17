using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A subject application past a row's leading inputs takes the capabilities of
/// a <c>contextual</c> function as the leading inputs take them (language
/// reference §6.1.2): a value past the parameters pairs with the capability
/// list in <c>using</c> order and is checked and converted at that
/// capability's type, and a capability left out takes the canonical default
/// the run supplies. Each mistake is refused as the same value is refused in
/// the leading inputs. Before, analysis passed all of these, and the host
/// compiler refused the generated call (<c>TRULIC0001</c>).
/// <para>
/// The grid crosses the capability shape with the position the application
/// sits in. The hosts are <c>One(n)</c> over <c>Moment</c>, <c>Two(n)</c> over
/// <c>Moment</c> and <c>CauseId</c>, the zero-parameter <c>Zero()</c> over
/// <c>Moment</c>, <c>Ranked(n)</c> over <c>Collation</c>, whose value a locale
/// text spells, and the <c>pure</c> <c>At(t: Instant)</c>, whose parameter
/// takes the instant rules too. Each host returns more when every capability
/// holds the value the leading row passes than when it holds the canonical
/// default, so a clean cell's row passes only when the application receives
/// the capability the cell names. A host whose parameter is not its result's
/// type has no input cell.
/// </para>
/// <para>
/// <b>The two axes are hand-kept.</b>
/// </para>
/// </summary>
public class SubjectApplicationCapabilityGridTests
{
    private const string HostMarker = "/// The host of the row.";
    private const string March = "2026-03-01T00:00:00Z";
    private const string Cause = "00000000-0000-0000-0000-000000000002";
    private const string Later = "Moment > Instant(\"2026-02-01T00:00:00Z\")";

    /// <param name="Lead">The leading application of the host's first row, which returns 3.</param>
    /// <param name="Defaults">Rows that reach each other branch of the host.</param>
    /// <param name="Input">A row with the application as an input, or null where the host takes none.</param>
    public sealed record Host(string Header, string Body, string Lead, string[] Defaults, Func<int, string>? Input);

    private static readonly Host One = new(
        "contextual One(n: Integer): Integer\n  using [Moment]",
        $"return if ({Later}) {{ n + 2 }} else {{ n }};",
        $"(1, \"{March}\")", ["(1) == 1"],
        value => $"(X, \"{March}\") == {value + 2}");

    private static readonly Host Two = new(
        "contextual Two(n: Integer): Integer\n  using [Moment, CauseId]",
        $"return if ({Later} && CauseId == Uuid(\"{Cause}\")) {{ n + 2 }} else {{ n }};",
        $"(1, \"{March}\", \"{Cause}\")", ["(1) == 1", $"(1, \"{March}\") == 1"],
        value => $"(X, \"{March}\", \"{Cause}\") == {value + 2}");

    private static readonly Host Zero = new(
        "contextual Zero(): Integer\n  using [Moment]",
        $"return if ({Later}) {{ 3 }} else {{ 1 }};",
        $"(\"{March}\")", ["() == 1"],
        Input: null);

    /// <summary>A linguistic order puts <c>a</c> before <c>B</c>; the default
    /// code-point order does not.</summary>
    private static readonly Host Ranked = new(
        "contextual Ranked(n: Integer): Integer\n  using [Collation]",
        "return if ([\"B\", \"a\"].sort(x => x, Collation) == [\"a\", \"B\"]) { n + 2 } else { n };",
        "(1, \"en\")", ["(1) == 1"],
        value => $"(X, \"en\") == {value + 2}");

    private static readonly Host At = new(
        "pure At(t: Instant): Integer",
        "return if (t > Instant(\"2026-02-01T00:00:00Z\")) { 3 } else { 1 };",
        $"(\"{March}\")", ["(\"2026-01-01T00:00:00Z\") == 1"],
        Input: null);

    /// <param name="Value">What the application returns, or null for a mistake.</param>
    /// <param name="Arguments">For a mistake, the arguments the leading inputs refuse in the same way.</param>
    public sealed record Shape(string Id, Host Host, string Text, int? Value, string? Arguments = null);

    private static readonly Shape[] Shapes =
    [
        new("left-out", One, "it(1)", 1),
        new("one-of-two-left-out", Two, $"it(1, Instant(\"{March}\"))", 1),
        new("both-left-out", Two, "it(1)", 1),
        new("bare-over-zero", Zero, "it", 1),
        new("empty-over-zero", Zero, "it()", 1),
        new("literal", One, $"it(1, \"{March}\")", 3),
        new("literals", Two, $"it(1, \"{March}\", \"{Cause}\")", 3),
        new("literal-over-zero", Zero, $"it(\"{March}\")", 3),
        new("typed", One, $"it(1, Instant(\"{March}\"))", 3),
        new("typed-two", Two, $"it(1, Instant(\"{March}\"), Uuid(\"{Cause}\"))", 3),
        new("typed-over-zero", Zero, $"it(Instant(\"{March}\"))", 3),
        new("wrong-type", One, "it(1, 5)", null, "1, 5"),
        new("wrong-order", Two, $"it(1, Uuid(\"{Cause}\"), Instant(\"{March}\"))", null,
            $"1, Uuid(\"{Cause}\"), Instant(\"{March}\")"),
        new("unreadable-literal", One, "it(1, \"2026-01-20T12:00:00\")", null, "1, \"2026-01-20T12:00:00\""),
        new("wrong-parameter", One, $"it(\"x\", Instant(\"{March}\"))", null, $"\"x\", Instant(\"{March}\")"),
        new("declared-value", One, "it(1, R { N: 0 })", null, "1, R { N: 0 }"),
        new("unreadable-parameter", At, "it(\"2026-01-20T12:00:00\")", null, "\"2026-01-20T12:00:00\""),
        new("collation-left-out", Ranked, "it(1)", 1),
        new("collation-text", Ranked, "it(1, \"en\")", 3),
    ];

    /// <summary>A row position: the row with <c>X</c> for the application, given
    /// what it returns, or null where the host has no such row.</summary>
    public sealed record Position(string Id, Func<Host, int, string?> Row);

    private static readonly Position[] Positions =
    [
        new("expected", (h, v) => $"{h.Lead} == X + {3 - v}"),
        new("input", (h, v) => h.Input?.Invoke(v)),
        new("match-subject", (h, v) => $"{h.Lead} == match X {{ r => r + {3 - v} }}"),
        new("lambda", (h, v) => $"{h.Lead} == [0].fold({3 - v}, acc => x => acc + X)"),
        new("is-predicate", (h, v) => $"{h.Lead} is {{ X + {3 - v} == 3 }}"),
    ];

    public static TheoryData<string, string> Cells()
    {
        var cells = new TheoryData<string, string>();
        foreach (var shape in Shapes)
            foreach (var position in Positions)
                if (position.Row(shape.Host, shape.Value ?? 3) is not null)
                    cells.Add(shape.Id, position.Id);
        return cells;
    }

    /// <summary>
    /// A clean cell compiles and its rows pass. A mistake has the errors the
    /// leading inputs give the same arguments: the same codes and messages, at
    /// the same values, and nothing else.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_HasItsExactOutcome(string shapeId, string positionId)
    {
        var shape = Shapes.Single(s => s.Id == shapeId);
        var position = Positions.Single(p => p.Id == positionId);
        var row = position.Row(shape.Host, shape.Value ?? 3)!.Replace("X", shape.Text, StringComparison.Ordinal);
        var source = Program(shape.Host, row);

        if (shape.Value is not null)
        {
            VerifyPredicateEmitGridTests.AssertCleanAndEveryRowPasses(source);
            return;
        }

        var leadingRow = $"({shape.Arguments}) == 3";
        var leadingSource = Program(shape.Host, leadingRow);
        var leading = Errors(leadingSource);
        Assert.NotEmpty(leading);
        var nested = Errors(source);
        var leadingArguments = ArgumentsAt(leadingSource, leadingRow, "(");
        var nestedArguments = ArgumentsAt(source, row, shape.Text.Replace(shape.Arguments!, "", StringComparison.Ordinal)[..^1]);
        Assert.Equal(
            leading.Select(d => (d.Code, d.Message, Offset(leadingSource, leadingArguments, d.Location))),
            nested.Select(d => (d.Code, d.Message, Offset(source, nestedArguments, d.Location))));
    }

    /// <summary>The cell counts, by outcome, so a cell that moves bucket fails here as well as in its own row.</summary>
    [Fact]
    public void TheGrid_HasThisManyCellsInEachOutcome()
    {
        var outcomes = Shapes
            .SelectMany(shape => Positions
                .Where(position => position.Row(shape.Host, shape.Value ?? 3) is not null)
                .Select(_ => shape.Value is null ? "refused" : "clean"))
            .GroupBy(outcome => outcome)
            .ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(19, Shapes.Length);
        Assert.Equal(5, Positions.Length);
        Assert.Equal(new Dictionary<string, int> { ["clean"] = 61, ["refused"] = 29 }, outcomes);
    }

    /// <summary>
    /// A failing <c>is { … }</c> predicate names itself as the author wrote it:
    /// the capability an application leaves out is not shown as a value it
    /// never had, and the one it passes keeps its position.
    /// </summary>
    [Theory]
    [InlineData("One", "it(1) == 3")]
    [InlineData("Ranked", "it(1) == 4")]
    [InlineData("Ranked", "it(1, \"en\") == 4")]
    public void AFailingPredicate_NamesTheApplicationAsWritten(string hostName, string predicate)
    {
        var host = hostName == "One" ? One : Ranked;
        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(Program(host, $"{host.Lead} is {{ {predicate} }}"));

        var failed = Assert.Single(rows, row => row.Outcome != VerifyOutcome.Pass);
        Assert.Equal(VerifyOutcome.Fail, failed.Outcome);
        Assert.Equal($"mismatch at {predicate}", failed.Context.Actual);
        Assert.Equal("<pattern>", failed.Context.Expected);
    }

    /// <summary>
    /// The capability value an application passes reaches the call: with
    /// January in place of March, or the default cause in place of the row's,
    /// the host takes its other branch and exactly that row fails.
    /// </summary>
    [Theory]
    [InlineData("expected", "it(1, Instant(\"2026-01-01T00:00:00Z\"))", "One")]
    [InlineData("input", "it(1, \"2026-01-01T00:00:00Z\")", "One")]
    [InlineData("match-subject", "it(Instant(\"2026-01-01T00:00:00Z\"))", "Zero")]
    [InlineData("lambda", $"it(1, Instant(\"{March}\"), Uuid(\"00000000-0000-0000-0000-000000000001\"))", "Two")]
    public void AnotherCapabilityValue_FailsTheRow(string positionId, string application, string hostName)
    {
        var host = hostName switch { "One" => One, "Two" => Two, _ => Zero };
        var row = Positions.Single(p => p.Id == positionId).Row(host, 3)!.Replace("X", application, StringComparison.Ordinal);
        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(Program(host, row));
        Assert.Equal(
            new Dictionary<VerifyOutcome, int> { [VerifyOutcome.Pass] = 1 + host.Defaults.Length, [VerifyOutcome.Fail] = 1 },
            rows.GroupBy(r => r.Outcome).ToDictionary(group => group.Key, group => group.Count()));
    }

    private static string Program(Host host, string row)
    {
        var rows = string.Concat(host.Defaults.Select(d => $"    {d}\n"));
        return "module Rows.Capabilities\n\n/// A record of a number.\nshape R {\n  N: Integer\n}\n\n"
            + $"{HostMarker}\n{host.Header}\n  verify \"rows\" {{\n    {host.Lead} == 3\n{rows}    {row}\n  }}\n"
            + $"{{\n  {host.Body}\n}}\n";
    }

    /// <summary>Where the arguments of the application in <paramref name="row"/> start.</summary>
    private static int ArgumentsAt(string source, string row, string opening)
    {
        var at = source.IndexOf(row, source.IndexOf(HostMarker, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(at >= 0, "the row is not in the host");
        var head = source.IndexOf(opening, at, StringComparison.Ordinal);
        Assert.True(head >= 0, "the application is not in the row");
        return head + opening.Length;
    }

    private static int Offset(string source, int arguments, SourceLocation location)
    {
        var index = 0;
        for (var line = 1; line < location.Line; line++)
            index = source.IndexOf('\n', index) + 1;
        return index + location.Column - 1 - arguments;
    }

    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
}
