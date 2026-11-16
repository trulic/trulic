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
/// value with one spelled through the import alias.
/// <para>
/// One finding stays counted rather than fixed here. The namesake grid leaves
/// TRULIC2099 out of its assertion: the slot rule reads the owner by its last
/// name and refuses a module-qualified case beside a local namesake (F6).
/// </para>
/// </summary>
public sealed class PayloadCaseGridTests
{
    public static IEnumerable<object[]> Cells() =>
        PayloadCaseGrid.Dims.SelectMany(PayloadCaseGrid.Of)
            .Where(cell => PayloadCaseGrid.Excluded(cell) is null)
            .Select(cell => new object[] { cell.Dim, cell.Spelling, cell.Owners, cell.Order, cell.Slot, cell.Payload, cell.Kind });

    /// <summary>The valid cells whose case resolves, run end to end. The
    /// namesake grid's valid cells stop at F6.</summary>
    public static IEnumerable<object[]> RunCells() =>
        Cells().Where(row => Cell(row) is { Payload: "valid", Dim: not "namesake" } cell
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

    private const int RunSize = 1588;

    /// <summary>Each grid's outcome families, keyed <c>grid:last code</c>
    /// (the main grid's key is empty), with their counts.</summary>
    private static readonly string[] Families =
    [
        ":TRULIC2001=80", ":TRULIC2010=756", ":TRULIC2070=1512", ":TRULIC2133=32", ":TRULIC2157=224", ":clean=756",
        "generic:TRULIC2001=40", "generic:TRULIC2010=140", "generic:TRULIC2070=280", "generic:TRULIC2133=16",
        "generic:TRULIC2157=184", "generic:clean=180",
        "namesake:TRULIC2001=32", "namesake:TRULIC2010=48", "namesake:TRULIC2070=96", "namesake:clean=48",
        "owner-listed:TRULIC2010=272", "owner-listed:TRULIC2070=544", "owner-listed:TRULIC2133=32", "owner-listed:clean=272",
        "positional:TRULIC2001=60", "positional:TRULIC2002=24", "positional:TRULIC2067=380", "positional:TRULIC2096=380",
        "positional:TRULIC2133=24", "positional:TRULIC2157=12", "positional:clean=380",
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
            .Where(d => dim != "namesake" || d.Code != DiagnosticCodes.ForeignUnionVariantValue)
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
    /// position (TRULIC2067), whose message names a remedy.</summary>
    public static IEnumerable<object[]> RemedyCells() =>
        Cells().Where(row => Cell(row) is { Dim: "positional", Payload: "two fields" } cell
            && PayloadCaseGrid.Expected(cell) is [{ Code: "TRULIC2067" }]);

    /// <summary>The remedy each TRULIC2067 names, written in the cell's place,
    /// compiles: a qualified call keeps its qualifier, a bare one beside a
    /// visible namesake takes its owner, and a hidden owner is reached through
    /// the import's qualifier, with or without a slot.</summary>
    [Theory]
    [MemberData(nameof(RemedyCells))]
    public void APositionalCasesRemedy_Compiles(
        string dim, string spelling, string owners, string order, string slot, string payload, string kind)
    {
        var cell = new PayloadCaseGrid.Cell(spelling, owners, order, slot, payload, kind, dim);
        var (source, _) = PayloadCaseGrid.Consumer(cell, $"{PayloadCaseGrid.RemedyHead(cell)} {{ N: RInner {{ B: 7 }}, M: 1 }}");
        Assert.Empty(AnalysisErrors(PayloadCaseGrid.Left(cell), PayloadCaseGrid.Right(cell), source));
    }

    /// <summary>A valid cell compiles and each row runs. A check no clause
    /// closes owes a row for its false side that no row can state, so its
    /// one error there is TRULIC3005.</summary>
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
            + "'Right.Status.Pair { X: …, Y: … }', not positionally. A positional payload can silently swap two same-typed fields (ADR-0013).",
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
            [$"TRULIC2001 {At("hidden")} Rejection '{name}' in function 'G' names no visible union or error: "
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

    /// <summary>The name of a constrained alias's own rejection keeps its
    /// spelling in a check no clause closes (#751): the unclosed judgment
    /// leaves it out for the typing pass and the refusals alike.</summary>
    [Fact]
    public void AnUnclosedHead_NamingAnAliasRejection_IsNotJudgedAsACase()
    {
        var source = """
            module Probe.Wire

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure G(n: Integer): Integer
              check n > 0 rejects OutOfRange
              verify "ok" {
                (1) == 1
              }
            {
              return n;
            }

            """;
        Assert.DoesNotContain(AnalysisErrors(source),
            error => error.StartsWith("TRULIC2001", StringComparison.Ordinal) || error.StartsWith("TRULIC2133", StringComparison.Ordinal));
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

    /// <summary>
    /// A positional case whose brace of the bare name would build the shape of
    /// that name owes the owner in its remedy, whether the call is written bare
    /// or under its owner; the message and <c>compile fix</c> write the same
    /// head, and the result compiles and its row passes.
    /// </summary>
    [Theory]
    [InlineData("Rect(n, n)")]
    [InlineData("Shape.Rect(n, n)")]
    public void APositionalCaseBesideASameNamedShape_NamesTheQualifiedRemedy_WhichCompiles(string value)
    {
        var source = ShapeRect.Replace("{{V}}", value);
        Assert.Equal(
            [$"TRULIC2067 {HeadAt(source, "return ")} Variant 'Shape.Rect' has 2 payload fields and must be written by name: "
                + "'Shape.Rect { W: …, H: … }', not positionally. A positional payload can silently swap two same-typed fields (ADR-0013)."],
            AnalysisErrors(source));
        var fixedSource = VerifyGrammarRewriter.Rewrite(source, [TrulicParser.Parse(source)]).Output!;
        Assert.Contains("return Shape.Rect { W: n, H: n };", fixedSource, StringComparison.Ordinal);
        CompilesAndRuns([], ("Rect.trulic", fixedSource));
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
    /// A positional case two visible unions declare owes its owner: the written
    /// owner of a qualified call, or the owner of a bare one where its name is
    /// visible; where an import list hides the owner, the owner under the
    /// import's qualifier. The message and <c>compile fix</c> write the same
    /// head, and the result compiles and its row passes.
    /// </summary>
    [Theory]
    [InlineData("import Probe.Left\nimport Probe.Right", "Pair(1, 2)", "RS.Pair")]
    [InlineData("import Probe.Left\nimport Probe.Right", "RS.Pair(1, 2)", "RS.Pair")]
    [InlineData("import Probe.Left\nimport Probe.Right { SB }", "Pair(1, 2)", "Probe.Right.RS.Pair")]
    [InlineData("import Probe.Left\nimport Probe.Right as Right { SB }", "RS.Pair(1, 2)", "Right.RS.Pair")]
    public void ASharedPositionalCase_NamesARemedy_ThatCompiles(string imports, string value, string head)
    {
        var consumer = SharedConsumer(imports, value);
        Assert.Equal(
            [$"TRULIC2067 {HeadAt(consumer, "return ")} Variant 'RS.Pair' has 2 payload fields and must be written by name: "
                + $"'{head} {{ X: …, Y: … }}', not positionally. A positional payload can silently swap two same-typed fields (ADR-0013)."],
            AnalysisErrors(SharedLeft, SharedRight, consumer));
        var system = new[] { TrulicParser.Parse(SharedLeft), TrulicParser.Parse(SharedRight), TrulicParser.Parse(consumer) };
        var fixedSource = VerifyGrammarRewriter.Rewrite(consumer, system).Output!;
        Assert.Contains($"return {head} {{ X: 1, Y: 2 }};", fixedSource, StringComparison.Ordinal);
        CompilesAndRuns([], ("Left.trulic", SharedLeft), ("Right.trulic", SharedRight), ("Consumer.trulic", fixedSource));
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

    /// <summary>
    /// An owner no import names, beside a shape of the case's name: a bare
    /// brace would build the shape, so the remedy reaches the owner under the
    /// import's qualifier. The fixer writes it, and the result compiles.
    /// </summary>
    [Fact]
    public void AHiddenOwnerBesideASameNamedShape_NamesTheModuleQualifiedRemedy_WhichCompiles()
    {
        Assert.Equal(
            [$"TRULIC2067 {HeadAt(HiddenShapeConsumer, "return ")} Variant 'Shape.Rect' has 2 payload fields and must be written by name: "
                + "'Right.Shape.Rect { W: …, H: … }', not positionally. A positional payload can silently swap two same-typed fields (ADR-0013)."],
            AnalysisErrors(HiddenShapeRight, HiddenShapeConsumer));
        var system = new[] { TrulicParser.Parse(HiddenShapeRight), TrulicParser.Parse(HiddenShapeConsumer) };
        var fixedSource = VerifyGrammarRewriter.Rewrite(HiddenShapeConsumer, system).Output!;
        Assert.Contains("return Right.Shape.Rect { W: n, H: n };", fixedSource, StringComparison.Ordinal);
        CompilesAndRuns([], ("Right.trulic", HiddenShapeRight), ("Consumer.trulic", fixedSource));
    }

    private const string MidModule = """
        module Probe.Mid

        import Probe.Right

        type MB: SB

        """;

    /// <summary>
    /// An owner reached only through another module's alias has no qualifier
    /// in the consumer, so no brace spelling names its case: the message names
    /// the fields and no remedy, and <c>compile fix</c> leaves the call.
    /// </summary>
    [Fact]
    public void AnOwnerNoImportReaches_HasNoRemedy_AndTheFixerLeavesTheCall()
    {
        const string consumer = """
            module Probe.Consumer

            import Probe.Mid { MB }

            pure F(): MB
              verify "builds" {
                () == Pair { X: 1, Y: 2 }
              }
            {
              return Pair(1, 2);
            }

            """;
        Assert.Equal(
            [$"TRULIC2067 {HeadAt(consumer, "return ")} Variant 'RS.Pair' has 2 payload fields and must be written by name, "
                + "with its fields X, Y; no brace spelling here reaches 'RS', which no import names, not positionally. "
                + "A positional payload can silently swap two same-typed fields (ADR-0013)."],
            AnalysisErrors(SharedRight, MidModule, consumer));
        var system = new[] { TrulicParser.Parse(SharedRight), TrulicParser.Parse(MidModule), TrulicParser.Parse(consumer) };
        Assert.Contains("return Pair(1, 2);", VerifyGrammarRewriter.Rewrite(consumer, system).Output!, StringComparison.Ordinal);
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
    /// <c>compile fix</c> writes the fields of the case the binder resolves:
    /// a bare positional case at an imported union's slot, beside a local
    /// namesake, becomes the imported case, written under its module's qualifier
    /// (its owner is hidden), and the output compiles. With no system to read,
    /// it leaves a bare call in a module that imports another to its author.
    /// </summary>
    [Fact]
    public void CompileFix_WritesTheFieldsOfTheBindersCase_AndItsOutputCompiles()
    {
        var system = new[] { TrulicParser.Parse(FixRight), TrulicParser.Parse(FixConsumer) };
        var fixedSource = VerifyGrammarRewriter.Rewrite(FixConsumer, system).Output!;
        Assert.Contains("return Probe.Right.Status.Pair { X: 1, Y: 2 };", fixedSource, StringComparison.Ordinal);
        CompilesAndRuns([], ("Right.trulic", FixRight), ("Consumer.trulic", fixedSource));

        Assert.Contains("return Pair(1, 2);", VerifyGrammarRewriter.Rewrite(FixConsumer).Output!, StringComparison.Ordinal);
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
