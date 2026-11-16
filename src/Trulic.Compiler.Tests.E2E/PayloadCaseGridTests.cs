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
/// <see cref="PayloadCaseGrid"/>'s product; each admitted cell pins every
/// error of the consumer, and a valid cell that resolves is compiled and its
/// rows run, comparing the value with one spelled through the import alias.
/// </summary>
public sealed class PayloadCaseGridTests
{
    public static IEnumerable<object[]> Cells() =>
        PayloadCaseGrid.All()
            .Where(cell => PayloadCaseGrid.Excluded(cell) is null)
            .Select(cell => new object[] { cell.Spelling, cell.Owners, cell.Order, cell.Slot, cell.Payload, cell.Kind });

    /// <summary>The valid cells whose case resolves, run end to end.</summary>
    public static IEnumerable<object[]> RunCells() =>
        Cells().Where(row => Cell(row) is { Payload: "valid" } cell && PayloadCaseGrid.Expected(cell).Count == 0);

    /// <summary>
    /// The run's sample on a pull request (<see cref="GridSample"/>). The core is the
    /// spelling; the owners, the import order, the slot and the kind are contexts, so each
    /// spelling is emitted in every slot. The analysis theory above takes every cell.
    /// </summary>
    internal static readonly GridSample.Axes RunAxes = new([0], 1, 2, 3, 4, 5);

    private static PayloadCaseGrid.Cell Cell(object[] row) =>
        new((string)row[0], (string)row[1], (string)row[2], (string)row[3], (string)row[4], (string)row[5]);

    [Fact]
    public void TheGrid_HasItsDeclaredSize()
    {
        Assert.Equal(
            [5, 2, 2, 16, 4, 2],
            [PayloadCaseGrid.Spellings.Length, PayloadCaseGrid.Owners.Length, PayloadCaseGrid.Orders.Length,
                PayloadCaseGrid.Slots.Length, PayloadCaseGrid.Payloads.Length, PayloadCaseGrid.Kinds.Length]);
        var all = PayloadCaseGrid.All().ToList();
        Assert.Equal(2560, all.Count);
        Assert.Equal(all.Count, all.Distinct().Count());

        // Each exclusion, with the number of cells it removes.
        Assert.Equal(
            [
                ("a `rejects` clause names its error by a visible name (a module-qualified clause is TRULIC2171), "
                    + "and the selective imports that keep two same-named errors legal leave both out", 40),
                ("a transitions block names its union by a visible name (an alias is no union there, TRULIC2065), "
                    + "and the selective imports that keep two same-named unions legal leave both out", 80),
                ("a union is no rejection channel", 80),
                ("an error is no transition state: a transitions block runs on a union field", 160),
            ],
            all.Select(PayloadCaseGrid.Excluded).OfType<string>()
                .GroupBy(reason => reason).Select(g => (g.Key, g.Count()))
                .OrderBy(g => g.Key, StringComparer.Ordinal));

        // Each outcome family of the admitted cells.
        var admitted = Cells().Select(Cell).ToList();
        Assert.Equal(2200, admitted.Count);
        Assert.Equal(
            [("TRULIC2001", 80), ("TRULIC2010", 466), ("TRULIC2070", 932), ("TRULIC2133", 32), ("TRULIC2157", 224), ("clean", 466)],
            admitted.Select(cell => PayloadCaseGrid.Expected(cell) is { Count: > 0 } errors ? errors[^1].Code : "clean")
                .GroupBy(code => code).Select(g => (g.Key, g.Count()))
                .OrderBy(g => g.Key, StringComparer.Ordinal));
        Assert.Equal(466, RunCells().Count());
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void ACell_GetsTheErrorsOfTheCaseItNames(
        string spelling, string owners, string order, string slot, string payload, string kind)
    {
        var cell = new PayloadCaseGrid.Cell(spelling, owners, order, slot, payload, kind);
        var (source, at) = PayloadCaseGrid.Consumer(cell);
        var modules = new[] { PayloadCaseGrid.Left(cell), PayloadCaseGrid.Right(cell), source }
            .Select(TrulicParser.Parse).ToList();

        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}) {d.Message}")
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            PayloadCaseGrid.Expected(cell)
                .Select(e => $"{e.Code} {LocationOf(source, at + e.Offset)} {e.Message}")
                .Order(StringComparer.Ordinal),
            errors);
    }

    /// <summary>A valid cell compiles and each row runs. A check no clause
    /// closes owes a row for its false side that no row can state, so its
    /// one error there is TRULIC3005.</summary>
    internal static void AValidCell_CompilesAndItsRowsRun(
        string spelling, string owners, string order, string slot, string payload, string kind)
    {
        var cell = new PayloadCaseGrid.Cell(spelling, owners, order, slot, payload, kind);
        var root = Path.Combine(Path.GetTempPath(), "trulic-payload-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "Left.trulic"), PayloadCaseGrid.Left(cell));
            File.WriteAllText(Path.Combine(root, "Right.trulic"), PayloadCaseGrid.Right(cell));
            File.WriteAllText(Path.Combine(root, "Consumer.trulic"), PayloadCaseGrid.Consumer(cell).Source);

            var run = VerifyRunner.Run(root);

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
        "TRULIC2067 (15,10) Variant 'Status.Pair' has 2 payload fields and must be written by name: "
            + "'Pair { X: …, Y: … }', not positionally. A positional payload can silently swap two same-typed fields (ADR-0013).",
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

    /// <summary><c>compile fix</c> reads one module by name, so it cannot
    /// tell which module's <c>Status</c> a qualifier names: it leaves a
    /// module-qualified positional case alone rather than write the local
    /// union's field names into it.</summary>
    [Fact]
    public void CompileFix_LeavesAModuleQualifiedPositionalCase_ToItsAuthor()
    {
        var source = NamesakeConsumer("Right.Status.Pair(1, 2)");
        var fixedSource = VerifyGrammarRewriter.Rewrite(source).Output ?? source;
        Assert.Contains("return Right.Status.Pair(1, 2);", fixedSource, StringComparison.Ordinal);
    }

    private static string LocationOf(string source, int at) =>
        $"({source[..at].Count(c => c == '\n') + 1},{at - source.LastIndexOf('\n', at - 1)})";

    [GridPart]
    public sealed class AValidCell_CompilesAndItsRowsRun_Part0
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GridSample.Of(RunCells(), RunAxes), 0);

        [Theory]
        [MemberData(nameof(Cells))]
        public void AValidCell_CompilesAndItsRowsRun(string spelling, string owners, string order, string slot, string payload, string kind) =>
            PayloadCaseGridTests.AValidCell_CompilesAndItsRowsRun(spelling, owners, order, slot, payload, kind);
    }

    [GridPart]
    public sealed class AValidCell_CompilesAndItsRowsRun_Part1
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GridSample.Of(RunCells(), RunAxes), 1);

        [Theory]
        [MemberData(nameof(Cells))]
        public void AValidCell_CompilesAndItsRowsRun(string spelling, string owners, string order, string slot, string payload, string kind) =>
            PayloadCaseGridTests.AValidCell_CompilesAndItsRowsRun(spelling, owners, order, slot, payload, kind);
    }

    [GridPart]
    public sealed class AValidCell_CompilesAndItsRowsRun_Part2
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GridSample.Of(RunCells(), RunAxes), 2);

        [Theory]
        [MemberData(nameof(Cells))]
        public void AValidCell_CompilesAndItsRowsRun(string spelling, string owners, string order, string slot, string payload, string kind) =>
            PayloadCaseGridTests.AValidCell_CompilesAndItsRowsRun(spelling, owners, order, slot, payload, kind);
    }

    [GridPart]
    public sealed class AValidCell_CompilesAndItsRowsRun_Part3
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(GridSample.Of(RunCells(), RunAxes), 3);

        [Theory]
        [MemberData(nameof(Cells))]
        public void AValidCell_CompilesAndItsRowsRun(string spelling, string owners, string order, string slot, string payload, string kind) =>
            PayloadCaseGridTests.AValidCell_CompilesAndItsRowsRun(spelling, owners, order, slot, payload, kind);
    }
}
