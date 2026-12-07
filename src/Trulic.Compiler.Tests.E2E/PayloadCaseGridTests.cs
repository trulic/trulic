using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A payload is judged against the case the binder resolved, by its declaring
/// module, never against a namesake found by its spelling (#1374). Before,
/// the payload rules looked the case up by name: a bare case two unions share
/// had no case and its mistakes reached the host compiler, a qualified case
/// took the first module's namesake by import order, and a valid bare case
/// an alias reached was emitted unqualified. The cells are
/// <see cref="PayloadCaseGrid"/>'s products, the main grid and four
/// supplemental grids; each admitted cell pins every error of the consumer,
/// and a valid cell that resolves is compiled and its rows run, comparing the
/// value with one spelled through the import alias. The namesake grid's
/// module-qualified cases beside a local namesake are judged and run as the
/// others are (F6, fixed with `QualifiedCaseNamesakeGridTests`).
/// </summary>
public sealed class PayloadCaseGridTests
{
    public static IEnumerable<object[]> Cells() =>
        PayloadCaseGrid.Dims.SelectMany(PayloadCaseGrid.Of)
            .Where(cell => PayloadCaseGrid.Excluded(cell) is null)
            .Select(cell => new object[] { cell.Dim, cell.Spelling, cell.Owners, cell.Order, cell.Slot, cell.Payload, cell.Kind });

    /// <summary>The valid cells whose case resolves, run end to end.</summary>
    public static IEnumerable<object[]> RunCells() =>
        Cells().Where(row => Cell(row) is { Payload: "valid" } cell
            && PayloadCaseGrid.Expected(cell).Count == 0);

    /// <summary>
    /// The run's sample on a pull request (<see cref="GridSample"/>). The core is the
    /// grid and the spelling; the owners, the import order, the slot, the payload and the
    /// kind are contexts, so each spelling is emitted in every slot of each grid. The
    /// analysis theory above takes every cell.
    /// </summary>
    internal static readonly GridSample.Axes RunAxes = new([0, 1], 2, 3, 4, 5, 6);

    private static PayloadCaseGrid.Cell Cell(object[] row) =>
        new((string)row[1], (string)row[2], (string)row[3], (string)row[4], (string)row[5], (string)row[6], (string)row[0]);

    [Fact]
    public void TheGrid_HasItsDeclaredSize()
    {
        Assert.Equal(
            [5, 3, 2, 16, 4, 2, 3, 7],
            [PayloadCaseGrid.Spellings.Length, PayloadCaseGrid.Owners.Length, PayloadCaseGrid.Orders.Length,
                PayloadCaseGrid.Slots.Length, PayloadCaseGrid.Payloads.Length, PayloadCaseGrid.Kinds.Length,
                PayloadCaseGrid.PositionalPayloads.Length, PayloadCaseGrid.SupplementalSlots.Length]);

        // Each grid's raw product: main 5x3x2x16x4x2; generic 5x3x2x7x4 (unions
        // only); positional 5x3x2x7x3x2; owner-listed 5x2x2x7x4x2 (owners visible
        // by name); namesake 2x1x2x7x4x2 (module and import qualifiers, same name).
        Assert.Equal(
            [("", 3840), ("generic", 840), ("positional", 1260), ("owner-listed", 1120), ("namesake", 224)],
            PayloadCaseGrid.Dims.Select(dim => (dim, PayloadCaseGrid.Of(dim).Count())));
        var all = PayloadCaseGrid.Dims.SelectMany(PayloadCaseGrid.Of).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());

        // Each exclusion, with the number of cells it removes (main grid only).
        Assert.Equal(
            [
                ("a union is no rejection channel", 120),
                ("an error is no transition state: a transitions block runs on a union field", 240),
                ("in the same-name mode neither error is visible by name, and a `rejects` clause names its error by a "
                    + "visible name (a module-qualified clause is TRULIC2171); the listed mode admits these cells", 40),
                ("in the same-name mode neither union is visible by name, and a transitions block names its union "
                    + "by a visible name (an alias is no union there, TRULIC2065); the listed mode admits these cells", 80),
            ],
            all.Select(PayloadCaseGrid.Excluded).OfType<string>()
                .GroupBy(reason => reason).Select(g => (g.Key, g.Count()))
                .OrderBy(g => g.Key, StringComparer.Ordinal));

        // Each outcome family of each grid's admitted cells.
        var admitted = Cells().Select(Cell).ToList();
        Assert.Equal(6804, admitted.Count);
        Assert.Equal(
            Families,
            admitted.GroupBy(cell => cell.Dim)
                .SelectMany(grid => grid
                    .Select(cell => PayloadCaseGrid.Expected(cell) is { Count: > 0 } errors ? errors[^1].Code : "clean")
                    .GroupBy(code => code).Select(g => $"{grid.Key}:{g.Key}={g.Count()}"))
                .Order(StringComparer.Ordinal));
        Assert.Equal(RunSize, RunCells().Count());
    }

    private const int RunSize = 1616;

    /// <summary>Each grid's outcome families, keyed <c>grid:last code</c>
    /// (the main grid's key is empty), with their counts.</summary>
    private static readonly string[] Families =
    [
        ":TRULIC2001=80", ":TRULIC2002=192", ":TRULIC2010=756", ":TRULIC2070=1512", ":TRULIC2133=32", ":TRULIC2157=32",
        ":clean=756",
        "generic:TRULIC2001=40", "generic:TRULIC2002=48", "generic:TRULIC2010=140", "generic:TRULIC2070=280",
        "generic:TRULIC2133=16", "generic:TRULIC2157=136", "generic:clean=180",
        "namesake:TRULIC2001=32", "namesake:TRULIC2010=48", "namesake:TRULIC2070=96", "namesake:clean=48",
        "owner-listed:TRULIC2010=272", "owner-listed:TRULIC2070=544", "owner-listed:TRULIC2133=32", "owner-listed:clean=272",
        "positional:TRULIC2001=60", "positional:TRULIC2002=56", "positional:TRULIC2067=380", "positional:TRULIC2096=380",
        "positional:TRULIC2133=24", "positional:clean=360",
    ];

    [Theory]
    [MemberData(nameof(Cells))]
    public void ACell_GetsTheErrorsOfTheCaseItNames(
        string dim, string spelling, string owners, string order, string slot, string payload, string kind)
    {
        var cell = new PayloadCaseGrid.Cell(spelling, owners, order, slot, payload, kind, dim);
        var (source, at) = PayloadCaseGrid.Consumer(cell);
        var modules = new[] { PayloadCaseGrid.Left(cell), PayloadCaseGrid.Right(cell), source }
            .Select(TrulicParser.Parse).ToList();

        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}) {d.Message}")
            .Order(StringComparer.Ordinal)
            .ToList();
        var expected = PayloadCaseGrid.Expected(cell)
            .Select(e => $"{e.Code} {LocationOf(source, at + e.Offset)} {e.Message}")
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(expected, errors);
    }

    /// <summary>The positional cells refused for a two-field case written by
    /// position (TRULIC2067), beside any other error of the cell.</summary>
    public static IEnumerable<object[]> PositionalRefusals() =>
        Cells().Where(row => Cell(row) is { Dim: "positional", Payload: "two fields" } cell
            && PayloadCaseGrid.Expected(cell).Any(e => e.Code == DiagnosticCodes.PositionalVariantConstruction));

    /// <summary>
    /// TRULIC2067's help works when followed: on a refused grid cell it
    /// writes a record literal, and that literal written in place of the call
    /// removes the TRULIC2067 and adds no error. It writes none only for a
    /// case under an owner no import brings in by name.
    /// </summary>
    [Theory]
    [MemberData(nameof(PositionalRefusals))]
    public void TheHelpsLiteral_InPlaceOfTheCall_AddsNoError(
        string dim, string spelling, string owners, string order, string slot, string payload, string kind)
    {
        var cell = new PayloadCaseGrid.Cell(spelling, owners, order, slot, payload, kind, dim);
        var (source, at) = PayloadCaseGrid.Consumer(cell);
        var others = new[] { PayloadCaseGrid.Left(cell), PayloadCaseGrid.Right(cell) };
        var system = others.Append(source).Select(TrulicParser.Parse).ToList();
        var help = Assert.Single(SemanticAnalyzer.Analyze(system).Diagnostics,
            d => d.Code == DiagnosticCodes.PositionalVariantConstruction).Help;
        Assert.Equal(cell is { Hidden: true, Spelling: "owner" }, help is null);
        if (help is null)
            return;
        Assert.StartsWith("write `", help, StringComparison.Ordinal);
        var call = source[at..(source.IndexOf(')', at) + 1)];
        var followed = source.Replace(call, help["write `".Length..^1], StringComparison.Ordinal);
        var before = AnalysisErrors([.. others, source]).Select(WithoutPlace)
            .Where(e => !e.StartsWith(DiagnosticCodes.PositionalVariantConstruction, StringComparison.Ordinal));
        Assert.Equal(before, AnalysisErrors([.. others, followed]).Select(WithoutPlace));

        static string WithoutPlace(string error) => error[..error.IndexOf(' ')] + error[error.IndexOf(')')..];
    }

    public static IEnumerable<object[]> RepairCells() =>
        PayloadCaseGrid.RepairCells().Select(cell =>
            new object[] { cell.Spelling, cell.Declared, cell.Generic, cell.TypeArguments, cell.Shape, cell.Other, cell.Slot });

    /// <summary>
    /// TRULIC2067's help writes a record literal for a positional two-field
    /// case where that literal builds the same case
    /// (<see cref="PayloadCaseGrid.RepairCell.Repairs"/>): the case's fields,
    /// under the call's spelling or its owner's. Written in place of the call,
    /// it passes analysis. Everywhere else the diagnostic has no help.
    /// </summary>
    [Theory]
    [MemberData(nameof(RepairCells))]
    public void TheHelp_WritesALiteral_ExactlyForTheSafeSubset(
        string spelling, string declared, string generic, string typeArguments, string shape, bool other, string slot)
    {
        var cell = new PayloadCaseGrid.RepairCell(spelling, declared, generic, typeArguments, shape, other, slot);
        var system = cell.Files(cell.Consumer).Select(f => TrulicParser.Parse(f.Source)).ToList();
        var refusals = SemanticAnalyzer.Analyze(system).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.PositionalVariantConstruction).ToList();
        if (!cell.Refused)
        {
            Assert.Empty(refusals);
            return;
        }
        Assert.Equal(cell.Repairs ? $"write `{cell.Brace}`" : null, Assert.Single(refusals).Help);
        if (cell.Repairs)
            Assert.Empty(AnalysisErrors([.. cell.Files(cell.Followed).Select(f => f.Source)]));
    }

    /// <summary>The repair cells whose help writes a literal, compiled and
    /// run with the literal in place; the run's sample on a pull request
    /// (<see cref="GridSample"/>) covers each spelling and slot with every
    /// other axis.</summary>
    public static IEnumerable<object[]> RepairedCells() =>
        RepairCells().Where(row => new PayloadCaseGrid.RepairCell(
            (string)row[0], (string)row[1], (string)row[2], (string)row[3], (string)row[4], (bool)row[5], (string)row[6]).Repairs);

    internal static readonly GridSample.Axes RepairAxes = new([0, 6], 1, 2, 3, 4, 5);

    public static IEnumerable<object[]> SampledRepairedCells() => GridSample.Of(RepairedCells(), RepairAxes);

    /// <summary>A cell with the help's literal in place of the call
    /// compiles in the host and its rows run.</summary>
    [Theory]
    [MemberData(nameof(SampledRepairedCells))]
    public void ARepairedCell_CompilesAndItsRowsRun(
        string spelling, string declared, string generic, string typeArguments, string shape, bool other, string slot)
    {
        var cell = new PayloadCaseGrid.RepairCell(spelling, declared, generic, typeArguments, shape, other, slot);
        CompilesAndRuns([], cell.Files(cell.Followed).ToArray());
    }

    /// <summary>A well-formed payload takes the slot's own contract rule.
    /// A clause-free check accepts an error case as a throwing precondition.</summary>
    internal static void AValidCell_CompilesAndItsRowsRun(
        string dim, string spelling, string owners, string order, string slot, string payload, string kind)
    {
        var cell = new PayloadCaseGrid.Cell(spelling, owners, order, slot, payload, kind, dim);
        var root = Path.Combine(Path.GetTempPath(), "trulic-payload-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "Left.trulic"), PayloadCaseGrid.Left(cell));
            File.WriteAllText(Path.Combine(root, "Right.trulic"), PayloadCaseGrid.Right(cell));
            var (source, at) = PayloadCaseGrid.Consumer(cell);
            File.WriteAllText(Path.Combine(root, "Consumer.trulic"), source);

            var run = VerifyRunner.Run(root);
            if (cell is { Slot: "check unclosed", Union: true })
            {
                var refusal = Assert.Single(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
                Assert.Equal(("TRULIC3004", LocationOf(source, at)),
                    (refusal.Code, $"({refusal.Location.Line},{refusal.Location.Column})"));
                Assert.Contains("a clause-free check requires a declared error", refusal.Message, StringComparison.Ordinal);
                Assert.Empty(run.Results);
                return;
            }

            Assert.Equal(
                slot == "check unclosed" ? ["TRULIC3005 G"] : [],
                run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"{d.Code} {d.Message.Split(':')[0]}"));
            var rows = run.Results.ToList();
            Assert.NotEmpty(rows);
            Assert.Empty(rows.Where(r => r.State != VerificationState.Verified)
                .Select(r => $"{r.State} {r.EntryName}: {r.Message}"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private const string NamesakeRight = """
        module Probe.Right

        union Status {
          Pair(X: Integer, Y: Integer)
          Done
        }

        type SB: Status

        """;

    private static string NamesakeConsumer(string value) => $$"""
        module Probe.Consumer

        import Probe.Right as Right { SB }

        union Status {
          Pair(A: Integer, B: Integer)
          Done
        }

        pure F(): SB
          verify "builds" {
            () == Right.Status.Pair { X: 1, Y: 2 }
          }
        {
          return {{value}};
        }

        """;

    /// <summary>
    /// A module qualifier names that module's case beside a local union of
    /// the same name: the payload rules and the positional refusal judge
    /// <c>Right.Status.Pair</c> (fields <c>X</c>, <c>Y</c>), and the local
    /// <c>Status.Pair</c> keeps its own (<c>A</c>, <c>B</c>). The slot rule
    /// (TRULIC2099) still reads the owner by its last name here; its codes
    /// are left out of this assertion.
    /// </summary>
    [Theory]
    [InlineData("Right.Status.Pair { X: 1, Y: 2 }", new string[0])]
    [InlineData("Right.Status.Pair { A: 1, B: 2 }", new[]
    {
        "TRULIC2070 (15,10) Variant 'Status.Pair' construction is missing field 'X'.",
        "TRULIC2070 (15,10) Variant 'Status.Pair' construction is missing field 'Y'.",
        "TRULIC2070 (15,30) Variant 'Status.Pair' has no field 'A'. Declared fields: X, Y.",
        "TRULIC2070 (15,36) Variant 'Status.Pair' has no field 'B'. Declared fields: X, Y.",
    })]
    [InlineData("Right.Status.Pair(1, 2)", new[]
    {
        "TRULIC2067 (15,10) Variant 'Status.Pair' has 2 payload fields; write it by name, "
            + "with its fields X, Y, not positionally. A positional payload can silently swap two same-typed fields (ADR-0013).",
    })]
    [InlineData("Status.Pair { A: 1, B: 2 }", new string[0])]
    public void AModuleQualifiedCase_IsNeverALocalNamesake(string value, string[] expected)
    {
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(NamesakeRight), TrulicParser.Parse(NamesakeConsumer(value))])
            .Diagnostics
            .Where(d => d.Code is DiagnosticCodes.PositionalVariantConstruction or DiagnosticCodes.InvalidVariantConstructionField)
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}) {d.Message}")
            .Order(StringComparer.Ordinal);
        Assert.Equal(expected.Order(StringComparer.Ordinal), errors);
    }

    /// <summary>TRULIC2067's help writes a module-qualified positional case
    /// as its record literal under the same qualifier, with the field names
    /// of that module's case and never the local union's.</summary>
    [Fact]
    public void TheHelp_KeepsAModuleQualifiedPositionalCase_UnderItsModule()
    {
        var source = NamesakeConsumer("Right.Status.Pair(1, 2)");
        Assert.Equal("write `Right.Status.Pair { X: 1, Y: 2 }`", Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(NamesakeRight), TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.PositionalVariantConstruction).Help);
    }

    /// <summary>The errors of a system, as the analysis tests read them.</summary>
    private static List<string> AnalysisErrors(params string[] sources) =>
        SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}) {d.Message}")
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>A system compiles, every row it states passes, and its errors
    /// are exactly <paramref name="errors"/> (code and the message's head).</summary>
    private static void CompilesAndRuns(string[] errors, params (string Name, string Source)[] files)
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-payload-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var (name, source) in files)
                File.WriteAllText(Path.Combine(root, name), source);
            var run = VerifyRunner.Run(root);
            Assert.Equal(errors, run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} {d.Message.Split(':')[0]}"));
            Assert.NotEmpty(run.Results);
            Assert.Empty(run.Results.Where(r => r.State != VerificationState.Verified)
                .Select(r => $"{r.State} {r.EntryName}: {r.Message}"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private const string UnclosedLib = """
        module Probe.Lib

        error E {
          Bad(N: Integer)
          Zero
        }

        shape Other {
          X: Integer
        }

        """;

    private static string UnclosedConsumer(string declarers, string head) => $$"""
        module Probe.Unclosed

        {{(declarers == "hidden" ? "import Probe.Lib { Other }" : "")}}

        {{(declarers is "one" or "two" ? "error E {\n  Bad(N: Integer)\n  Zero\n}" : "")}}

        {{(declarers == "two" ? "error F {\n  Bad(N: Integer)\n  Zero\n}" : "")}}

        pure G(n: Integer): Integer
          check n > 0 rejects {{head}}
          verify "ok" {
            (1) == 1
          }
        {
          return n;
        }

        """;

    /// <summary>
    /// Every form of a check's head no clause closes names the one visible
    /// case that declares it, which the emitter builds from the typed slot:
    /// a bare name, a call and a brace alike. Two declarers are TRULIC2133; a
    /// declarer an import list hides, and no declarer, are TRULIC2001. The
    /// check's false side owes a row no row can state (TRULIC3005).
    /// </summary>
    [Theory]
    [InlineData("Zero")]
    [InlineData("Bad(1)")]
    [InlineData("Bad { N: 1 }")]
    public void AnUnclosedHead_InEveryForm_NamesTheOneVisibleCase(string head)
    {
        var name = head.Split('(', ' ')[0];
        string At(string mode) => HeadAt(UnclosedConsumer(mode, head), "rejects ");
        CompilesAndRuns(["TRULIC3005 G"], ("Unclosed.trulic", UnclosedConsumer("one", head)));
        Assert.Equal(
            [$"TRULIC2133 {At("two")} Variant '{name}' is written without its union, and its position does not give one union. "
                + $"'E' and 'F' each declare it; write the union: 'E.{name}' or 'F.{name}'."],
            AnalysisErrors(UnclosedConsumer("two", head)));
        Assert.Equal(
            [$"TRULIC2001 {At("hidden")} Rejection '{name}' in function 'G' names no visible declaration: "
                + "'Probe.Lib.E' declares it, and no import brings it in by name."],
            AnalysisErrors(UnclosedLib, UnclosedConsumer("hidden", head)));
        Assert.Equal(
            [head.Contains('{')
                ? $"TRULIC2001 {At("none")} Type '{name}' is not defined"
                : $"TRULIC2001 {At("none")} Rejection '{name}' in function 'G' names no union or error: "
                    + "no declaration the module can reach declares it."],
            AnalysisErrors(UnclosedConsumer("none", head)));
    }

    /// <summary>A module the consumer never imports is no hidden declarer:
    /// its case is out of reach, so the head names no union or error.</summary>
    [Fact]
    public void AnUnclosedHead_DeclaredOnlyInAModuleNeverImported_NamesNoUnionOrError()
    {
        var consumer = UnclosedConsumer("none", "NotPositive");
        Assert.Equal(
            [$"TRULIC2001 {HeadAt(consumer, "rejects ")} Rejection 'NotPositive' in function 'G' names no union or error: "
                + "no declaration the module can reach declares it."],
            AnalysisErrors(consumer, "module Probe.Sibling\n\nerror SE {\n  NotPositive\n}\n"));
    }

    /// <summary>The name of a constrained alias's own rejection, in a check no
    /// clause closes, names that rejection (language reference §4.2), and the
    /// emitter spells it under its alias. <c>RejectionOwnerSiteGridTests</c>
    /// crosses it with the other owners, forms and sites.</summary>
    [Fact]
    public void AnUnclosedHead_NamingAnAliasRejection_CompilesAndRuns()
    {
        var source = """
            module Probe.Wire

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")
              verify "w" {
                (1) == 1
                (-1) rejects OutOfRange
              }

            pure G(n: Integer): Integer
              check n > 0 rejects OutOfRange
              verify "ok" {
                (1) == 1
              }
            {
              return n;
            }

            """;
        CompilesAndRuns(["TRULIC3005 G"], ("Wire.trulic", source));
    }

    private const string ShapeRect = """
        module Probe.Rect

        union Shape {
          Rect(W: Integer, H: Integer)
          Circle(R: Integer)
        }

        shape Rect {
          W: Integer
          H: Integer
        }

        pure Make(n: Integer): Shape
          verify "builds" {
            (2) == Shape.Rect { W: 2, H: 2 }
          }
        {
          return {{V}};
        }

        """;

    /// <summary>The TRULIC2067 message for a two-field case: the case and its
    /// fields in prose. A record literal to write is the help's.</summary>
    private static string Prose(string source, string marker, string variant, string fields) =>
        $"TRULIC2067 {HeadAt(source, marker)} Variant '{variant}' has 2 payload fields; write it by name, "
        + $"with its fields {fields}, not positionally. A positional payload can silently swap two same-typed fields (ADR-0013).";

    /// <summary>TRULIC2067 has no help over <paramref name="source"/>, read
    /// in the system of <paramref name="others"/> and the source.</summary>
    private static void TheHelpWritesNone(string source, params string[] others)
    {
        var system = others.Append(source).Select(TrulicParser.Parse).ToList();
        Assert.All(SemanticAnalyzer.Analyze(system).Diagnostics.Where(d => d.Code == DiagnosticCodes.PositionalVariantConstruction),
            refusal => Assert.Null(refusal.Help));
    }

    /// <summary>TRULIC2067's help writes <paramref name="brace"/>, and the
    /// system with it in place of <paramref name="value"/> analyzes with no
    /// error.</summary>
    private static void TheHelpWrites(string source, string value, string brace, params string[] others)
    {
        var system = others.Append(source).Select(TrulicParser.Parse).ToList();
        Assert.Equal($"write `{brace}`", Assert.Single(SemanticAnalyzer.Analyze(system).Diagnostics,
            d => d.Code == DiagnosticCodes.PositionalVariantConstruction).Help);
        Assert.Empty(AnalysisErrors([.. others, source.Replace(value, brace, StringComparison.Ordinal)]));
    }

    /// <summary>
    /// A positional case beside a shape of its name: a bare brace would build
    /// the shape, so the record literal names the case under its owner,
    /// whether the call is written bare or under its owner.
    /// </summary>
    [Theory]
    [InlineData("Rect(n, n)")]
    [InlineData("Shape.Rect(n, n)")]
    public void APositionalCaseBesideASameNamedShape_IsWrittenUnderItsOwner(string value)
    {
        var source = ShapeRect.Replace("{{V}}", value);
        Assert.Equal([Prose(source, "return ", "Shape.Rect", "W, H")], AnalysisErrors(source));
        TheHelpWrites(source, value, "Shape.Rect { W: n, H: n }");
    }

    private const string SharedRight = """
        module Probe.Right

        union RS {
          Pair(X: Integer, Y: Integer)
          Done
        }

        type SB: RS

        """;

    private const string SharedLeft = """
        module Probe.Left

        union LS {
          Pair(A: Integer, B: Integer)
          Done
        }

        """;

    private static string SharedConsumer(string imports, string value) => $$"""
        module Probe.Consumer

        {{imports}}

        pure F(): SB
          verify "builds" {
            () == Probe.Right.RS.Pair { X: 1, Y: 2 }
          }
        {
          return {{value}};
        }

        """;

    /// <summary>
    /// A positional case another module declares, which a second visible
    /// union also declares: the message names the slot's case in prose, and
    /// the help writes the record literal the slot or the owner names. A
    /// hidden owner's name spells no case value: that call is also
    /// TRULIC2002, naming the alias, and the help writes none.
    /// </summary>
    [Theory]
    [InlineData("import Probe.Left\nimport Probe.Right", "Pair(1, 2)", "Pair { X: 1, Y: 2 }")]
    [InlineData("import Probe.Left\nimport Probe.Right", "RS.Pair(1, 2)", "RS.Pair { X: 1, Y: 2 }")]
    [InlineData("import Probe.Left\nimport Probe.Right { SB }", "Pair(1, 2)", "Pair { X: 1, Y: 2 }")]
    [InlineData("import Probe.Left\nimport Probe.Right as Right { SB }", "RS.Pair(1, 2)", null)]
    public void ASharedPositionalCase_IsNamedInProse_AndRepairedThroughAVisibleOwner(string imports, string value, string? brace)
    {
        var consumer = SharedConsumer(imports, value);
        List<string> expected = [Prose(consumer, "return ", "RS.Pair", "X, Y")];
        if (brace is null)
            expected.Insert(0, $"TRULIC2002 {HeadAt(consumer, "return ")} Qualified name 'RS.Pair' is not defined: 'RS' is "
                + "not visible here; it is the union the imported alias 'SB' renames. Write 'SB.Pair', or import 'RS' from 'Probe.Right'");
        Assert.Equal(expected, AnalysisErrors(SharedLeft, SharedRight, consumer));
        if (brace is null)
            TheHelpWritesNone(consumer, SharedLeft, SharedRight);
        else
            TheHelpWrites(consumer, value, brace, SharedLeft, SharedRight);
    }

    private const string HiddenShapeRight = """
        module Probe.Right

        union Shape {
          Rect(W: Integer, H: Integer)
          Circle(R: Integer)
        }

        type SB: Shape

        """;

    private const string HiddenShapeConsumer = """
        module Probe.Consumer

        import Probe.Right as Right { SB }

        shape Rect {
          W: Integer
          H: Integer
        }

        pure Make(n: Integer): SB
          verify "builds" {
            (2) == Right.Shape.Rect { W: 2, H: 2 }
          }
        {
          return Rect(n, n);
        }

        """;

    /// <summary>An owner no import names, beside a shape of the case's name:
    /// the bare brace is the shape and the owner's name names nothing, so the
    /// message names the case in prose and the help writes no record
    /// literal.</summary>
    [Fact]
    public void AHiddenOwnerBesideASameNamedShape_IsNamedInProse_WithNoLiteral()
    {
        Assert.Equal([Prose(HiddenShapeConsumer, "return ", "Shape.Rect", "W, H")], AnalysisErrors(HiddenShapeRight, HiddenShapeConsumer));
        TheHelpWritesNone(HiddenShapeConsumer, HiddenShapeRight);
    }

    private const string TransitiveRight = """
        module Probe.Right

        union Status {
          Pair(X: Integer, Y: Integer)
          Done
        }

        """;

    private const string TransitiveMid = """
        module Probe.Mid

        import Probe.Right { Status }

        type SB: Status

        """;

    private static string TransitiveConsumer(string value) => $$"""
        module Probe.Consumer

        import Probe.Mid { SB }

        pure F(n: Integer): SB
          verify "builds" {
            (1) == Pair { X: 1, Y: 1 }
          }
        {
          return {{value}};
        }

        """;

    /// <summary>
    /// An owner the consumer reaches only through another module's alias
    /// (R-R14, the review's t1). The message names the case in prose, and
    /// the help writes the bare brace, which builds the slot's case; with it
    /// in place, the row passes.
    /// </summary>
    [Fact]
    public void AnOwnerReachedThroughAnotherModulesAlias_IsNamedInProse_AndRepairedBare()
    {
        var consumer = TransitiveConsumer("Pair(n, n)");
        Assert.Equal([Prose(consumer, "return ", "Status.Pair", "X, Y")], AnalysisErrors(TransitiveRight, TransitiveMid, consumer));
        TheHelpWrites(consumer, "Pair(n, n)", "Pair { X: n, Y: n }", TransitiveRight, TransitiveMid);

        CompilesAndRuns([],
            ("Right.trulic", TransitiveRight), ("Mid.trulic", TransitiveMid), ("Consumer.trulic", TransitiveConsumer("Pair { X: n, Y: n }")));
    }

    private static string GenericBox(string value) => $$"""
        module Probe.G

        union Box<T> {
          Pair(X: Integer, Y: Integer)
          Empty
        }

        pure F(): Integer
          verify "ok" {
            () == 1
          }
        {
          let p = {{value}};
          return 1;
        }

        """;

    /// <summary>
    /// A positional case under a generic owner with explicit type arguments
    /// (R-R13, the review's Probe.G), with no slot and no field that uses the
    /// parameter: a literal without the arguments cannot infer it, so the
    /// message names the case in prose and the help writes no record literal.
    /// </summary>
    [Theory]
    [InlineData("Box<Integer>.Pair(1, 2)")]
    public void AGenericCaseWithTypeArguments_IsNamedInProse(string value)
    {
        var source = GenericBox(value);
        Assert.Equal([Prose(source, "let p = ", "Box.Pair", "X, Y")], AnalysisErrors(source));
        TheHelpWritesNone(source);
    }

    private static string BareGeneric(string cases, string value) => $$"""
        module Probe.G

        union Box<T> {
          {{cases}}
        }

        pure F(): Integer
          verify "ok" {
            () == 1
          }
        {
          let p = {{value}};
          return 1;
        }

        """;

    /// <summary>
    /// A bare call of a generic union's case with no slot (R-R17, the review's
    /// gph and gmix): the call and the brace infer the parameter differently,
    /// so the bare brace is another error, TRULIC2157 where no field uses the
    /// parameter and TRULIC2115 where the brace takes it from the first
    /// field. The message names the case in prose, and the help writes no
    /// record literal.
    /// </summary>
    [Theory]
    [InlineData("Pair(X: Integer, Y: Integer)\n  Full(V: T)", "Pair(1, 2)", "Pair { X: 1, Y: 2 }", "TRULIC2157")]
    [InlineData("Pair(X: T, Y: T)\n  Empty", "Pair(1, 2.5)", "Pair { X: 1, Y: 2.5 }", "TRULIC2115")]
    public void ABareCallOfAGenericCase_IsNamedInProse(string cases, string value, string brace, string braceCode)
    {
        var source = BareGeneric(cases, value);
        Assert.Equal([Prose(source, "let p = ", "Box.Pair", "X, Y")], AnalysisErrors(source));
        TheHelpWritesNone(source);

        Assert.Contains(AnalysisErrors(BareGeneric(cases, brace)), error => error.StartsWith(braceCode, StringComparison.Ordinal));
    }

    private static string RowHead(string head) => $$"""
        module Probe.Rows

        error MyErr {
          Boom(X: Integer, Y: Integer)
        }

        shape Boom {
          X: Integer
          Y: Integer
        }

        pure G(n: Integer): Integer
          rejects MyErr
          check n > 0 rejects MyErr.Boom { X: n, Y: n }
          verify "rows" {
            (0) rejects {{head}}
            (1) == 1
          }
        {
          return n;
        }

        """;

    /// <summary>
    /// A verify row's positional <c>rejects</c> head beside a shape of the
    /// case's name (R-R15, the review's r9 and r10), bare and under its owner:
    /// the row rule states the same prose as the construction rule, and its
    /// help writes the record literal. The row reads its
    /// head against the function's error, so the bare literal is the case,
    /// not the shape.
    /// </summary>
    [Theory]
    [InlineData("Boom(1, 2)", "Boom { X: 1, Y: 2 }")]
    [InlineData("MyErr.Boom(1, 2)", "MyErr.Boom { X: 1, Y: 2 }")]
    public void ARowsPositionalHeadBesideASameNamedShape_IsNamedInProse_AndRepaired(string head, string record)
    {
        var source = RowHead(head);
        Assert.Contains(Prose(source, "(0) rejects ", "MyErr.Boom", "X, Y"), AnalysisErrors(source));
        TheHelpWrites(source, head, record);
    }

    private const string FixRight = """
        module Probe.Right

        union Status {
          Pair(X: Integer, Y: Integer)
          Done
        }

        type SB: Status

        """;

    private const string FixConsumer = """
        module Probe.Consumer

        import Probe.Right { SB }

        union Local {
          Pair(A: Integer, B: Integer)
          Empty
        }

        pure F(): SB
          verify "builds" {
            () == Probe.Right.Status.Pair { X: 1, Y: 2 }
          }
        {
          return Pair(1, 2);
        }

        """;

    /// <summary>
    /// A bare positional case at an imported union's slot, beside a local
    /// namesake: the binder resolves the imported case, so the help writes
    /// its fields <c>X</c>, <c>Y</c>, never the local namesake's <c>A</c>,
    /// <c>B</c>.
    /// </summary>
    [Fact]
    public void APositionalRefusalNamesTheFieldsOfTheResolvedCase()
    {
        Assert.Equal([Prose(FixConsumer, "return ", "Status.Pair", "X, Y")], AnalysisErrors(FixRight, FixConsumer));
        TheHelpWrites(FixConsumer, "Pair(1, 2)", "Pair { X: 1, Y: 2 }", FixRight);
    }

    /// <summary>
    /// A bare positional case at an imported union's slot, beside a local
    /// shape of the case's name and a local union of the owner's name: the
    /// bare brace is the shape and <c>Status.Pair</c> is the local union's
    /// case, so neither names the binder's case. The message names its fields
    /// <c>X</c>, <c>Y</c>, and the help writes no record literal.
    /// </summary>
    [Fact]
    public void ANamesakeOfTheCaseAndOfItsOwner_IsNamedInProse_WithNoLiteral()
    {
        var consumer = FixConsumer.Replace(
            "union Local {", "shape Pair {\n  X: Integer\n  Y: Integer\n}\n\nunion Status {", StringComparison.Ordinal);
        Assert.Equal([Prose(consumer, "return ", "Status.Pair", "X, Y")], AnalysisErrors(FixRight, consumer));
        TheHelpWritesNone(consumer, FixRight);
    }

    private const string TransitionRight = """
        module Probe.Right

        shape RInner {
          B: Integer
        }

        error Fault {
          Bad(N: RInner)
          Spent
        }

        shape Holder {
          Kind: Fault
        }

        """;

    private static string TransitionConsumer(string bad) => $$"""
        module Probe.Consumer

        import Probe.Right { Fault, RInner, Holder }

        union Local {
          Bad(Q: Integer)
          Done
        }

        union Phase {
          Draft
          Paid

          transitions {
            init Draft
            Pay(k: Holder, at: Integer): Draft => Paid
              check at > 0 rejects {{bad}}
              check at < 100 rejects k.Kind

            verify "pay" {
              Pay(Draft, Holder { Kind: Fault.Spent }, 1) is Paid
              Pay(Draft, Holder { Kind: Fault.Spent }, 0) rejects Fault.Bad { N: RInner { B: 1 } }
              Pay(Draft, Holder { Kind: Fault.Spent }, 100) rejects Fault.Spent
            }
          }
        }

        """;

    /// <summary>
    /// A transition that rejects with a field's value of an imported error
    /// and with a payload case of that error, beside a local union that
    /// declares a case of the same name holding another field (#1419 composed
    /// with #1374). The block's one typed error
    /// (<see cref="TransitionRejections.BlockErrors"/>: the value's type and
    /// the written owner) and the payload's case
    /// (<see cref="VariantConstructionAnalyzer.PayloadCases"/>, read from the
    /// binder) are both <c>Fault</c>'s: the valid payload compiles, its rows
    /// run and the block is no TRULIC2056, and the local case's field
    /// <c>Q</c> is judged against <c>Fault.Bad</c>, which declares <c>N</c>.
    /// </summary>
    [Fact]
    public void ATransitionsTypedErrorAndItsPayloadsCase_AreTheSameDeclaration()
    {
        CompilesAndRuns([],
            ("Right.trulic", TransitionRight),
            ("Consumer.trulic", TransitionConsumer("Fault.Bad { N: RInner { B: 1 } }")));

        var refused = TransitionConsumer("Fault.Bad { Q: 1 }");
        Assert.Equal(
            [
                $"TRULIC2070 {LocationOf(refused, refused.IndexOf("Fault.Bad { Q", StringComparison.Ordinal))} Variant 'Fault.Bad' construction is missing field 'N'.",
                $"TRULIC2070 {LocationOf(refused, refused.IndexOf("Q: 1", StringComparison.Ordinal))} Variant 'Fault.Bad' has no field 'Q'. Declared fields: N.",
            ],
            AnalysisErrors(TransitionRight, refused));
    }

    private static string MixedMatch(string arms) => $$"""
        module Probe.Mixed

        shape Box {
          In: Integer
        }

        union Hold(Box) {
          Pair(X: Integer, Y: Integer)
          Done
        }

        pure F(h: Hold): Integer {
          return match h {
            {{arms}}
          };
        }

        """;

    /// <summary>
    /// A union that holds a type case and a payload case, matched by
    /// positional patterns of both, live and after an arm that makes them
    /// unreachable (#1421). Each rule owns its own kind of case: the type
    /// case's positional pattern is the typing pass's one TRULIC2096 (#1424),
    /// at any arity, and the two-field payload case's is TRULIC2067 in prose,
    /// reachable or not. <c>compile fix</c> rewrites the payload pattern alone,
    /// with or without a system, and the rewrite leaves only the TRULIC2096.
    /// </summary>
    [Theory]
    [InlineData("live", "Box(b) => b.In\n    Pair(x, y) => x\n    Done => 0")]
    [InlineData("payload arm dead", "Box(b) => b.In\n    _ => 0\n    Pair(x, y) => x")]
    [InlineData("type arm dead", "Pair(x, y) => x\n    _ => 0\n    Box(b) => b.In")]
    [InlineData("type case at two", "Box(b, c) => 1\n    Pair(x, y) => x\n    Done => 0")]
    public void ATypeCaseAndAPayloadCase_EachKeepTheirOwnPositionalRule(string id, string arms)
    {
        var source = MixedMatch(arms);
        var box = source.IndexOf("Box(b", StringComparison.Ordinal);
        var pair = source.IndexOf("Pair(x, y)", StringComparison.Ordinal);
        var errors = AnalysisErrors(source);
        Assert.True(errors.Count == 2, $"{id}: {string.Join("\n", errors)}");
        Assert.Contains($"TRULIC2067 {LocationOf(source, pair)} Variant 'Hold.Pair' has 2 payload fields; write it by name, "
            + "with its fields X, Y, not positionally. A positional payload can silently swap two same-typed fields (ADR-0013).", errors);
        Assert.Single(errors, e => e.StartsWith($"TRULIC2096 {LocationOf(source, box)} ", StringComparison.Ordinal));

        var rewritten = source.Replace("Pair(x, y)", "Pair { X: x, Y: y }", StringComparison.Ordinal);
        var after = AnalysisErrors(rewritten);
        Assert.True(after.Count == 1 && after[0].StartsWith($"TRULIC2096 {LocationOf(rewritten, rewritten.IndexOf("Box(b", StringComparison.Ordinal))} ", StringComparison.Ordinal),
            $"{id}: {string.Join("\n", after)}");
    }

    /// <summary>The location of the text that follows the one
    /// <paramref name="marker"/> the source writes.</summary>
    private static string HeadAt(string source, string marker)
    {
        var at = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0 && at == source.LastIndexOf(marker, StringComparison.Ordinal), $"'{marker}' is written once.");
        return LocationOf(source, at + marker.Length);
    }

    private static string LocationOf(string source, int at) =>
        $"({source[..at].Count(c => c == '\n') + 1},{at - source.LastIndexOf('\n', at - 1)})";

    [GridPart]
    public sealed class AValidCell_CompilesAndItsRowsRun_Part0
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GridSample.Of(RunCells(), RunAxes), 0);

        [Theory]
        [MemberData(nameof(Cells))]
        public void AValidCell_CompilesAndItsRowsRun(string dim, string spelling, string owners, string order, string slot, string payload, string kind) =>
            PayloadCaseGridTests.AValidCell_CompilesAndItsRowsRun(dim, spelling, owners, order, slot, payload, kind);
    }

    [GridPart]
    public sealed class AValidCell_CompilesAndItsRowsRun_Part1
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GridSample.Of(RunCells(), RunAxes), 1);

        [Theory]
        [MemberData(nameof(Cells))]
        public void AValidCell_CompilesAndItsRowsRun(string dim, string spelling, string owners, string order, string slot, string payload, string kind) =>
            PayloadCaseGridTests.AValidCell_CompilesAndItsRowsRun(dim, spelling, owners, order, slot, payload, kind);
    }

    [GridPart]
    public sealed class AValidCell_CompilesAndItsRowsRun_Part2
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GridSample.Of(RunCells(), RunAxes), 2);

        [Theory]
        [MemberData(nameof(Cells))]
        public void AValidCell_CompilesAndItsRowsRun(string dim, string spelling, string owners, string order, string slot, string payload, string kind) =>
            PayloadCaseGridTests.AValidCell_CompilesAndItsRowsRun(dim, spelling, owners, order, slot, payload, kind);
    }

    [GridPart]
    public sealed class AValidCell_CompilesAndItsRowsRun_Part3
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GridSample.Of(RunCells(), RunAxes), 3);

        [Theory]
        [MemberData(nameof(Cells))]
        public void AValidCell_CompilesAndItsRowsRun(string dim, string spelling, string owners, string order, string slot, string payload, string kind) =>
            PayloadCaseGridTests.AValidCell_CompilesAndItsRowsRun(dim, spelling, owners, order, slot, payload, kind);
    }
}
