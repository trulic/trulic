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
/// A value of a declared type fills only a slot of that declaration, and the
/// slot's type is read in the module that declares it (§3.15.5). The typing
/// pass judges this once, at every slot it types. A module that imports
/// <c>Probe.Lib</c> and declares its own <c>shape Point</c> means its own
/// type by <c>Point</c>, so that value at a slot of <c>Lib.Point</c> is
/// <c>TRULIC2147</c>, the one error, at the value; <c>Lib.Point { … }</c>
/// there compiles and its rows pass.
/// <para>
/// The positions are the value positions of
/// <see cref="ValueSlotTypingE2ETests.ValuePositions"/>, read from the AST by
/// reflection: <see cref="EveryValuePosition_HasACellOrADecline"/> fails when
/// the language adds a position this grid writes no cell for. The contexts
/// within one position (a call's parameter, a variant's payload, a type
/// case) are kept by hand.
/// </para>
/// </summary>
public sealed class DeclaredSlotCompatibilityGridTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-declared-slot-" + Guid.NewGuid().ToString("N"));

    public DeclaredSlotCompatibilityGridTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private const string Lib = """
        module Probe.Lib

        shape Point {
          X: Integer
          example Ex { X: 1 }
        }

        shape Holder {
          P: Point
          example Ex { P: Point.Ex }
        }

        shape Outer {
          H: Holder
          Items: List<Point>
          Hs: List<Holder>
          ByName: Map<String, Point>
          ByPoint: Map<Point, Integer>
          example Ex {
            H: Holder.Ex
            Items: [Point.Ex]
            Hs: [Holder.Ex]
            ByName: Map<String, Point> { "k": Point.Ex }
            ByPoint: Map<Point, Integer> { Point.Ex: 1 }
          }
        }

        union Payment(Point)

        union Mark {
          Dot(P: Point)
          Blank
        }

        error E {
          Bad(Place: Point)
        }

        pure Take(p: Point): Integer
          verify "take" { (Point.Ex) == 1 }
        {
          return p.X;
        }
        """;

    private const string Head = """
        module Probe.Use

        import Probe.Lib { Holder, Outer, Payment, Mark, E, Take }

        shape Point { X: Integer }


        """;

    /// <summary>One module per context, with <c>{v}</c> where the value
    /// under test stands. A type is spelled by its bare name, so a slot the
    /// using module spells is its own <c>Point</c> (<see cref="Local"/>), and
    /// the foreign value there is <c>Lib.Point { X: 1 }</c>; a slot the
    /// library declares (<see cref="Library"/>) takes <c>Point { X: 1 }</c>
    /// as the foreign value. Every other value spells the slot's type.</summary>
    private static readonly (string[] Positions, string Context, bool LocalSlot, string Module)[] Cells =
    [
        (["Block.TrailingExpr"], "a body's trailing value", Local, """
            pure F(): Point
              verify "v" { () == Point { X: 1 } }
            {
              {v};
            }
            """),
        (["CallExpr.Arguments"], "a function's parameter", Library, """
            pure F(): Integer
              verify "v" { () == 1 }
            {
              return Take({v});
            }
            """),
        (["CallExpr.Arguments"], "a variant's payload", Library, """
            pure F(): Mark
              verify "v" { () == Mark.Dot(Lib.Point { X: 1 }) }
            {
              return Mark.Dot({v});
            }
            """),
        (["CallExpr.Arguments"], "a type case", Library, """
            pure F(): Payment
              verify "v" { () == Payment.Point(Lib.Point { X: 1 }) }
            {
              return Payment.Point({v});
            }
            """),
        (["CallExpr.Arguments"], "a rejection's payload", Library, """
            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad({v})
              verify "v" {
                (1) == 1
                (-1) rejects E.Bad
              }
            {
              return n;
            }
            """),
        (["FieldAssignment.Key"], "a map literal's key", Local, """
            pure F(): Boolean
              verify "v" { () == true }
            {
              let k = {v};
              let m = Map<Point, Integer> { {at}k: 1 };
              return m.get(Point { X: 1 }) == Some(1);
            }
            """),
        (["FieldAssignment.Value"], "a construction's field", Library, """
            pure F(): Holder
              verify "v" { () == Holder { P: Lib.Point { X: 1 } } }
            {
              return Holder { P: {v} };
            }
            """),
        (["FieldAssignment.Value"], "a variant's braced payload", Library, """
            pure F(): Mark
              verify "v" { () == Mark.Dot(Lib.Point { X: 1 }) }
            {
              return Mark.Dot { P: {v} };
            }
            """),
        (["FieldAssignment.Value"], "a `with` field", Library, """
            pure F(h: Holder): Holder
              verify "v" { (Holder.Ex) == Holder { P: Lib.Point { X: 1 } } }
            {
              return h with { P: {v} };
            }
            """),
        (["FieldAssignment.Value"], "a nested `with` path", Library, """
            pure F(o: Outer): Boolean
              verify "v" { (Outer.Ex) == true }
            {
              let m = o with { H.P: {v} };
              return m.H.P == Lib.Point { X: 1 };
            }
            """),
        (["FieldAssignment.Value"], "an example's field", Local, """
            shape Box {
              P: Point
              example Ex { P: {v} }
            }

            pure F(b: Box): Integer
              verify "v" { (Box.Ex) == 1 }
            {
              return b.P.X;
            }
            """),
        (["FieldAssignment.Value"], "a record's seed and a transition's `with` field", Local, """
            shape Box {
              P: Point

              transitions {
                init { P: Point { X: 0 } }
                Move: _ => with { P: {v} }

                verify "v" {
                  Move(Box { P: Point { X: 0 } }) is { P: Point { X: 1 } }
                }
              }
            }
            """),
        (["IfExpr.ElseBranch"], "the `else` result", Local, """
            pure F(b: Boolean): Point
              verify "v" {
                (true) == Point { X: 2 }
                (false) == Point { X: 1 }
              }
            {
              return if (b) { Point { X: 2 } } else { {v} };
            }
            """),
        (["IfExpr.ThenBranch"], "the `then` result", Local, """
            pure F(b: Boolean): Point
              verify "v" {
                (true) == Point { X: 1 }
                (false) == Point { X: 2 }
              }
            {
              return if (b) { {v} } else { Point { X: 2 } };
            }
            """),
        (["IndexedFieldAssignment.Value"], "a list element in a `with` path", Library, """
            pure F(o: Outer): Boolean
              verify "v" { (Outer.Ex) == true }
            {
              let m = o with { Items[0]: {v} };
              return m.Items.get(0) == Some(Lib.Point { X: 1 });
            }
            """),
        (["IndexedFieldAssignment.Value"], "a map entry in a `with` path", Library, """
            pure F(o: Outer): Boolean
              verify "v" { (Outer.Ex) == true }
            {
              let m = o with { ByName["k"]: {v} };
              return m.ByName.get("k") == Some(Lib.Point { X: 1 });
            }
            """),
        (["IndexedFieldAssignment.Value"], "a field after a list element in a `with` path", Library, """
            pure F(o: Outer): Boolean
              verify "v" { (Outer.Ex) == true }
            {
              let m = o with { Hs[0].P: {v} };
              return m.Hs.get(0) == Some(Holder { P: Lib.Point { X: 1 } });
            }
            """),
        (["LambdaExpr.Body"], "a `map` callback's result", Local, """
            pure F(xs: List<Integer>): List<Point>
              verify "v" { ([7]) == [Point { X: 1 }] }
            {
              return xs.map(x => {v});
            }
            """),
        (["LambdaExpr.Body"], "a `fold` step's result", Local, """
            pure F(xs: List<Integer>): Point
              verify "v" { ([7]) == Point { X: 1 } }
            {
              return xs.fold(Point { X: 0 }, acc => x => {v});
            }
            """),
        (["LetStatement.Value"], "an annotated `let`", Local, """
            pure F(): Integer
              verify "v" { () == 1 }
            {
              let p: Point = {v};
              return p.X;
            }
            """),
        (["ListExpr.Elements"], "a list literal's element", Local, """
            pure F(): List<Point>
              verify "v" { () == [Point { X: 1 }] }
            {
              return [{v}];
            }
            """),
        // An arm's body is stored in an expression statement.
        (["MatchArm.Body", "ExprStatement.Expression"], "an arm's result", Local, """
            pure F(n: Integer): Point
              verify "v" {
                (1) == Point { X: 1 }
                (2) == Point { X: 2 }
              }
            {
              return match n {
                1 => {v}
                _ => Point { X: 2 }
              };
            }
            """),
        (["PathSegment.Index"], "a map key in a `with` path", Library, """
            pure F(o: Outer): Boolean
              verify "v" { (Outer.Ex) == true }
            {
              let m = o with { ByPoint[{v}]: 2 };
              return m.ByPoint.get(Lib.Point { X: 1 }) == Some(2);
            }
            """),
        (["ReturnStatement.Value"], "a `return`", Local, """
            pure F(): Point
              verify "v" { () == Point { X: 1 } }
            {
              return {v};
            }
            """),
        (["SomeExpr.Value"], "a `Some` payload", Local, """
            pure F(): Option<Point>
              verify "v" { () == Some(Point { X: 1 }) }
            {
              return Some({v});
            }
            """),
        (["TableRow.Result"], "a `table` row's result", Local, """
            pure F(n: Integer): Point
              verify "v" {
                (1) == Point { X: 1 }
                (2) == Point { X: 2 }
              }
            {
              return table (n) {
                (1) => {v}
                (_) => Point { X: 2 }
              };
            }
            """),
        (["TransitionArrow.TargetVariant"], "a target that enters a type case", Local, """
            union Seat(Point) {
              Open

              transitions {
                init Open
                Sit: Open => {v}

                verify "v" {
                  Sit(Open) == Point { X: 1 }
                }
              }
            }
            """),
        (["VerifyAssertion.Inputs"], "a verify row's input", Local, """
            pure F(p: Point): Integer
              verify "v" { ({v}) == 1 }
            {
              return p.X;
            }
            """),
        // A function's row compares its expected value by `==`, which the
        // equality rule judges; a transition row's expected value is a value
        // of the block's state.
        (["VerifyExpectation.EqualityValue"], "a transition row's expected value", Local, """
            union Seat(Point) {
              Open

              transitions {
                init Open
                Sit: Open => Point { X: 1 }

                verify "v" {
                  Sit(Open) == {v}
                }
              }
            }
            """),
    ];

    /// <summary>The cells whose slot is the union a value enters, not the
    /// value's own type: the refusal names the value's type and the union,
    /// which differ, so neither is qualified.</summary>
    private static readonly Dictionary<string, (string Value, string Slot)> UnionSlots = new(StringComparer.Ordinal)
    {
        ["a target that enters a type case"] = ("Point", "Seat"),
        ["a transition row's expected value"] = ("Point", "Seat"),
    };

    private const bool Local = true;
    private const bool Library = false;

    /// <summary>The value positions this grid writes no cell for, each with
    /// why no module can put a value there.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Declined = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["FieldDecl.Default"] = "no parser production fills a field default (ValueSlotTypingE2ETests lists it as "
            + "typed by the analysis alone for the same reason)",
        ["VerifyBlock.Assertions"] = "the rows themselves: a row's values stand at VerifyAssertion.Inputs and "
            + "VerifyExpectation.EqualityValue, which have cells",
    };

    /// <summary>The value positions the cells write a value at, which
    /// GateProvenanceAudit crosses against the inventory.</summary>
    internal static IReadOnlyList<string> CrossedPositions =>
        [.. Cells.SelectMany(cell => cell.Positions).Distinct(StringComparer.Ordinal)];

    public static TheoryData<string, bool> GridCells()
    {
        var data = new TheoryData<string, bool>();
        foreach (var (_, context, _, _) in Cells)
            foreach (var foreign in new[] { true, false })
                data.Add(context, foreign);
        return data;
    }

    /// <summary>
    /// Every value position the AST declares has a cell or a decline, and
    /// every cell and decline names a position the AST still declares. A
    /// position the language adds fails here until a cell writes a value
    /// there.
    /// </summary>
    [Fact]
    public void EveryValuePosition_HasACellOrADecline()
    {
        var inventory = ValueSlotTypingE2ETests.ValuePositions();
        var written = Cells.SelectMany(cell => cell.Positions).ToHashSet(StringComparer.Ordinal);
        var missing = inventory.Where(p => !written.Contains(p) && !Declined.ContainsKey(p)).ToList();
        var stale = written.Concat(Declined.Keys).Where(p => !inventory.Contains(p)).ToList();
        var both = written.Where(Declined.ContainsKey).ToList();
        Assert.True(missing.Count == 0 && stale.Count == 0 && both.Count == 0,
            "Value position(s) with no cell:\n  " + string.Join("\n  ", missing)
            + "\nCell(s) or decline(s) naming no value position:\n  " + string.Join("\n  ", stale)
            + "\nPosition(s) both written and declined:\n  " + string.Join("\n  ", both));
    }

    /// <summary>The grid is its cells crossed with the two spellings, and
    /// the contexts are distinct.</summary>
    [Fact]
    public void TheGrid_HasItsDeclaredSize()
    {
        Assert.Equal(29, Cells.Length);
        Assert.Equal(2 * Cells.Length, GridCells().Count);
        Assert.Equal(Cells.Length, Cells.Select(cell => cell.Context).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(19, Cells.SelectMany(cell => cell.Positions).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(17, Cells.Count(cell => cell.LocalSlot));
        Assert.All(UnionSlots.Keys, context => Assert.Contains(Cells, cell => cell.Context == context));
    }

    /// <summary>
    /// A value of the other module's <c>Point</c> at a slot of one
    /// <c>Point</c> is one <c>TRULIC2147</c> at the value (or at
    /// <c>{at}</c>, where the value reaches the slot through a name), naming
    /// both types by module; a value of the slot's own <c>Point</c> there
    /// compiles, and every row passes.
    /// </summary>
    [Theory]
    [MemberData(nameof(GridCells))]
    public void AValue_FillsOnlyASlotOfItsOwnDeclaration(string context, bool foreign)
    {
        var cell = Cells.Single(cell => cell.Context == context);
        var marked = Head + cell.Module + "\n";
        var at = marked.Contains("{at}", StringComparison.Ordinal) ? "{at}" : "{v}";
        var refusedAt = marked.IndexOf(at, StringComparison.Ordinal);
        var template = marked.Replace("{at}", "", StringComparison.Ordinal);
        var placeholder = template.IndexOf("{v}", StringComparison.Ordinal);
        Assert.True(placeholder >= 0 && template.IndexOf("{v}", placeholder + 1, StringComparison.Ordinal) < 0,
            "a cell writes its value once");
        var (local, library) = ("Point { X: 1 }", "Lib.Point { X: 1 }");
        var use = template.Replace("{v}", foreign == cell.LocalSlot ? library : local, StringComparison.Ordinal);

        if (foreign)
        {
            var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Lib), TrulicParser.Parse(use)]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}) {d.Message}")
                .ToList();
            var line = marked[..refusedAt].Count(c => c == '\n') + 1;
            var column = refusedAt - marked.LastIndexOf('\n', refusedAt);
            var (value, slot) = UnionSlots.TryGetValue(context, out var names) ? names
                : cell.LocalSlot ? ("Probe.Lib.Point", "Probe.Use.Point")
                : ("Probe.Use.Point", "Probe.Lib.Point");
            var error = Assert.Single(errors);
            Assert.StartsWith($"{DiagnosticCodes.DeclaredTypeMismatch} ({line},{column}) "
                + $"A value of type `{value}` cannot fill the `{slot}` slot required here",
                error, StringComparison.Ordinal);
            return;
        }

        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), Lib);
        File.WriteAllText(Path.Combine(_root, "Use.trulic"), use);
        var run = VerifyRunner.Run(_root);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}"));
        Assert.Contains(run.Results, r => r.SourceFile.EndsWith("Use.trulic", StringComparison.Ordinal));
        Assert.Empty(run.Results.Where(r => r.State != VerificationState.Verified)
            .Select(r => $"{r.State} {r.EntryName}: {r.Message}"));
    }
}
