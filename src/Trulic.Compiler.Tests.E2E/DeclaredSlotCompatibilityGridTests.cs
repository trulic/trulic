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

        shape Pair {
          P: Point
          Q: Integer
        }

        pure Two(a: Integer, p: Point): Integer
          verify "two" { (2, Point.Ex) == 3 }
        {
          return a + p.X;
        }
        """;

    private const string Head = """
        module Probe.Use

        import Probe.Lib { Holder, Outer, Payment, Mark, E, Take, Pair, Two }

        shape Point {
          X: Integer
          example Ex { X: 1 }
        }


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
        // A stored container is judged by its arguments: a map on either
        // side, and a map inside an option.
        (["ReturnStatement.Value"], "a stored map's value", Local, """
            pure F(): Map<String, Point>
              verify "v" { () == Map<String, Point> { "k": Point { X: 1 } } }
            {
              let m = Map { "k": {v} };
              return {at}m;
            }
            """),
        // A map literal's key is a literal unless the map is spelled with its
        // types, so the key side reads a stored library map (Substitutions).
        (["ReturnStatement.Value"], "a stored map's key", Local, """
            pure F(o: Outer): Map<Point, Integer>
              verify "v" { (Outer.Ex) == Map<Point, Integer> { Point.Ex: 1 } }
            {
              return {v};
            }
            """),
        (["SomeExpr.Value"], "a stored map inside an option", Local, """
            pure F(): Option<Map<String, Point>>
              verify "v" { () == Some(Map<String, Point> { "k": Point { X: 1 } }) }
            {
              let m = Map { "k": {v} };
              return Some({at}m);
            }
            """),
        (["FieldAssignment.Value"], "a nested path in a transition's `with`", Library, """
            shape Box {
              H: Holder

              transitions {
                init { H: Holder { P: Lib.Point { X: 0 } } }
                Move: _ => with { H.P: {v} }

                verify "v" {
                  Move(Box { H: Holder { P: Lib.Point { X: 0 } } }) is { H: Holder { P: Lib.Point { X: 1 } } }
                }
              }
            }
            """),
        (["CallExpr.Arguments"], "a transition target's payload", Local, """
            union Spot {
              Open
              Placed(P: Point)

              transitions {
                init Open
                Go: Open => Placed({v})

                verify "v" {
                  Go(Open) == Placed(Point { X: 1 })
                }
              }
            }
            """),
        (["FieldAssignment.Value"], "a function row's `is { … }` field", Library, """
            pure F(): Holder
              verify "v" { () is { P: {v} } }
            {
              return Holder { P: Lib.Point { X: 1 } };
            }
            """),
    ];

    /// <summary>What each cell's refusal names: the slot's source after
    /// "required here", and the value and slot types where they are not the
    /// two <c>Point</c>s themselves.</summary>
    private static readonly Dictionary<string, (string By, string? Value, string? Slot)> Refusals = new(StringComparer.Ordinal)
    {
        ["a body's trailing value"] = ("", null, null),
        ["a function's parameter"] = ("parameter 'p' of function 'Take'", null, null),
        ["a variant's payload"] = ("payload 1 of variant 'Mark.Dot'", null, null),
        ["a type case"] = ("payload 1 of variant 'Payment.Point'", null, null),
        ["a rejection's payload"] = ("payload 1 of variant 'E.Bad'", null, null),
        ["a map literal's key"] = ("", null, null),
        ["a construction's field"] = ("field 'P' of 'Holder'", null, null),
        ["a variant's braced payload"] = ("field 'P' of 'Mark'", null, null),
        ["a `with` field"] = ("field 'P' of 'Holder'", null, null),
        ["a nested `with` path"] = ("field 'H.P' of 'Outer'", null, null),
        ["an example's field"] = ("field 'P' of 'Box'", null, null),
        ["a record's seed and a transition's `with` field"] = ("field 'P' of 'Box'", null, null),
        ["the `else` result"] = ("", null, null),
        ["the `then` result"] = ("", null, null),
        ["a list element in a `with` path"] = ("field 'Items[…]' of 'Outer'", null, null),
        ["a map entry in a `with` path"] = ("field 'ByName[…]' of 'Outer'", null, null),
        ["a field after a list element in a `with` path"] = ("field 'Hs[…].P' of 'Outer'", null, null),
        ["a `map` callback's result"] = ("", null, null),
        ["a `fold` step's result"] = ("the seed of 'fold'", null, null),
        ["an annotated `let`"] = ("", null, null),
        ["a list literal's element"] = ("", null, null),
        ["an arm's result"] = ("", null, null),
        ["a map key in a `with` path"] = ("", null, null),
        ["a `return`"] = ("", null, null),
        ["a `Some` payload"] = ("", null, null),
        ["a `table` row's result"] = ("", null, null),
        ["a target that enters a type case"] = ("", null, "Seat"),
        ["a verify row's input"] = ("parameter 'p' of function 'F'", null, null),
        ["a transition row's expected value"] = ("the expected value of a verify row on 'Seat'", null, "Seat"),
        ["a stored map's value"] = ("", "Map<String, Probe.Lib.Point>", "Map<String, Probe.Use.Point>"),
        ["a stored map's key"] = ("", "Map<Probe.Lib.Point, Integer>", "Map<Probe.Use.Point, Integer>"),
        ["a stored map inside an option"] = ("", "Map<String, Probe.Lib.Point>", "Map<String, Probe.Use.Point>"),
        ["a nested path in a transition's `with`"] = ("field 'H.P' of 'Box'", null, null),
        ["a transition target's payload"] = ("payload 1 of variant 'Placed'", null, null),
        ["a function row's `is { … }` field"] = ("field 'P' of 'Holder'", null, null),
    };

    /// <summary>The cells whose foreign and matching values are not the two
    /// <c>Point</c> constructions.</summary>
    private static readonly Dictionary<string, (string Foreign, string Matching)> Substitutions = new(StringComparer.Ordinal)
    {
        ["a stored map's key"] = ("o.ByPoint", "Map<Point, Integer> { Point.Ex: 1 }"),
    };

    private const bool Local = true;
    private const bool Library = false;

    /// <summary>The value positions this grid writes no cell for, each with
    /// why no module can put a value there.</summary>
    private static readonly Dictionary<string, string> Declined = new(StringComparer.Ordinal)
    {
        ["FieldDecl.Default"] = "no parser production fills a field default (ValueSlotTypingE2ETests lists it as "
            + "typed by the analysis alone for the same reason)",
        ["VerifyBlock.Assertions"] = "the rows themselves: a row's values stand at VerifyAssertion.Inputs and "
            + "VerifyExpectation.EqualityValue, which have cells",
    };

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
        Assert.Equal(35, Cells.Length);
        Assert.Equal(2 * Cells.Length, GridCells().Count);
        Assert.Equal(Cells.Length, Cells.Select(cell => cell.Context).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(19, Cells.SelectMany(cell => cell.Positions).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(21, Cells.Count(cell => cell.LocalSlot));
        Assert.Equal(
            Cells.Select(cell => cell.Context).OrderBy(c => c, StringComparer.Ordinal),
            Refusals.Keys.OrderBy(c => c, StringComparer.Ordinal));
        Assert.Equal(6, EqualityForms().Count);
        Assert.Equal(2, SiblingForms().Count);
        Assert.Equal(12, AliasRowCells().Count());
    }

    public static IEnumerable<object[]> AliasRowCells() =>
        from form in new[] { "bare", "list", "some" }
        from input in new[] { true, false }
        from foreign in new[] { true, false }
        select new object[] { form, input, foreign };

    [Theory]
    [MemberData(nameof(AliasRowCells))]
    public void AnAliasRow_RefusesAnotherDeclarationOnce(string form, bool input, bool foreign)
    {
        string Wrap(string value) => form switch
        {
            "bare" => value,
            "list" => $"[{value}]",
            "some" => $"Some({value})",
            _ => throw new ArgumentOutOfRangeException(nameof(form)),
        };
        var type = form switch { "list" => "List<Point>", "some" => "Option<Point>", _ => "Point" };
        var value = Wrap(foreign ? "Lib.Point { X: 1 }" : "Point { X: 1 }");
        var matching = Wrap("Point.Ex");
        var argument = input ? value : matching;
        var use = Head + $"type Local: {type}\n  verify \"v\" {{ ({argument}) == {(input ? matching : value)} }}\n";
        if (!foreign)
        {
            File.WriteAllText(Path.Combine(_root, "Lib.trulic"), Lib);
            File.WriteAllText(Path.Combine(_root, "Use.trulic"), use);
            var run = VerifyRunner.Run(_root);
            Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            var row = Assert.Single(run.Results, r => r.SourceFile.EndsWith("Use.trulic", StringComparison.Ordinal));
            Assert.Equal(VerificationState.Verified, row.State);
            return;
        }
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Lib), TrulicParser.Parse(use)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.Equal(input
            ? "A value of type `Probe.Lib.Point` cannot fill the `Probe.Use.Point` slot required here by input of type alias 'Local': "
                + "`Probe.Lib.Point` and `Probe.Use.Point` are different declarations, and a declared type converts to no other. "
                + "Pass a value of type `Probe.Use.Point`, or declare the slot as `Probe.Lib.Point`."
            : $"`{type} == {type}` is not an equality this language defines: "
                + "`Probe.Use.Point` and `Probe.Lib.Point` are different declarations, and a declared type converts to no other. "
                + "Compare two values of one type.", error.Message);
        var at = input
            ? use.IndexOf("Lib.Point { X: 1 }", Head.Length, StringComparison.Ordinal)
            : use.IndexOf("(" + argument, Head.Length, StringComparison.Ordinal);
        Assert.Equal(use[..at].Count(c => c == '\n') + 1, error.Location.Line);
        Assert.Equal(at - use.LastIndexOf('\n', at), error.Location.Column);
    }

    /// <summary>A function row compares its expected value by <c>==</c> or
    /// <c>!=</c>, and the forms its expectation takes. The second string is
    /// the code a foreign expectation gets once: the equality rule's where
    /// the expectation as a whole has a type, the slot's where its branches
    /// share none.</summary>
    public static TheoryData<string, string> EqualityForms() => new()
    {
        { "pure F(): Option<Point>\n  verify \"v\" { () == Some({v}) }\n{\n  return Some(Point { X: 1 });\n}\n", "equality" },
        { "pure F(): List<Point>\n  verify \"v\" { () == [{v}] }\n{\n  return [Point { X: 1 }];\n}\n", "equality" },
        { "pure F(): List<Point>\n  verify \"v\" { () == List.Repeat({v}, 1) }\n{\n  return [Point { X: 1 }];\n}\n", "equality" },
        { "pure F(): Option<Point>\n  verify \"v\" { () != Some({v}) }\n{\n  return Some(Point { X: 2 });\n}\n", "equality" },
        { "pure F(b: Boolean): Point\n  verify \"v\" { (true) == if (true) { {v} } else { {v} } }\n{\n  return Point { X: 1 };\n}\n", "equality" },
        { "pure F(b: Boolean): Point\n  verify \"v\" { (true) == if (true) { {v} } else { Point { X: 1 } } }\n{\n  return Point { X: 1 };\n}\n", "slot" },
    };

    /// <summary>
    /// A foreign expectation in each form is one <c>TRULIC2147</c>: the
    /// equality rule's when the expectation as a whole has a type, and the
    /// slot's at the foreign result when its branches share none (base: the
    /// host refused it). The same expectation of the slot's own <c>Point</c>
    /// runs.
    /// </summary>
    [Theory]
    [MemberData(nameof(EqualityForms))]
    public void AnEqualityExpectation_IsRefusedOnce(string function, string owner)
    {
        var foreign = Head + function.Replace("{v}", "Lib.Point { X: 1 }", StringComparison.Ordinal);
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Lib), TrulicParser.Parse(foreign)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        if (owner == "equality")
            Assert.Contains("is not an equality this language defines", error.Message, StringComparison.Ordinal);
        else
            Assert.StartsWith("A value of type `Probe.Lib.Point` cannot fill the `Probe.Use.Point` slot required here",
                error.Message, StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), Lib);
        File.WriteAllText(Path.Combine(_root, "Use.trulic"),
            Head + function.Replace("{v}", "Point { X: 1 }", StringComparison.Ordinal));
        var run = VerifyRunner.Run(_root);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}"));
        Assert.Contains(run.Results, r => r.SourceFile.EndsWith("Use.trulic", StringComparison.Ordinal));
        Assert.Empty(run.Results.Where(r => r.State != VerificationState.Verified)
            .Select(r => $"{r.State} {r.EntryName}: {r.Message}"));
    }

    /// <summary>A foreign value beside an unrelated error in the same
    /// statement.</summary>
    public static TheoryData<string> SiblingForms() => new()
    {
        "pure F(): Integer\n  verify \"v\" { () == 1 }\n{\n  return Two(\"x\", Point { X: 1 });\n}\n",
        "pure F(): Pair\n  verify \"v\" { () == Pair { P: Lib.Point { X: 1 }, Q: 1 } }\n{\n  return Pair { P: Point { X: 1 }, Q: \"s\" };\n}\n",
    };

    /// <summary>
    /// An error elsewhere in the statement does not hide the refusal of a
    /// foreign value: each is reported, the slot's at the value.
    /// </summary>
    [Theory]
    [MemberData(nameof(SiblingForms))]
    public void ASiblingError_DoesNotHideTheRefusal(string function)
    {
        var use = Head + function;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Lib), TrulicParser.Parse(use)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();
        Assert.Equal([DiagnosticCodes.ScalarSlotTypeMismatch, DiagnosticCodes.DeclaredTypeMismatch], errors);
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
        var use = template.Replace("{v}",
            Substitutions.TryGetValue(context, out var substitution) ? (foreign ? substitution.Foreign : substitution.Matching)
            : foreign == cell.LocalSlot ? library : local,
            StringComparison.Ordinal);

        if (foreign)
        {
            var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Lib), TrulicParser.Parse(use)]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}) {d.Message}")
                .ToList();
            var line = marked[..refusedAt].Count(c => c == '\n') + 1;
            var column = refusedAt - marked.LastIndexOf('\n', refusedAt);
            var error = Assert.Single(errors);
            Assert.True(Refusals.TryGetValue(context, out var refusal), "no refusal pinned: " + error);
            var (inner, outer) = cell.LocalSlot ? ("Probe.Lib.Point", "Probe.Use.Point") : ("Probe.Use.Point", "Probe.Lib.Point");
            if (refusal.Value is null && refusal.Slot is not null)
                (inner, outer) = ("Point", refusal.Slot);
            var (value, slot) = (refusal.Value ?? inner, refusal.Slot ?? outer);
            var by = refusal.By.Length == 0 ? "" : " by " + refusal.By;
            Assert.Equal($"{DiagnosticCodes.DeclaredTypeMismatch} ({line},{column}) "
                + $"A value of type `{value}` cannot fill the `{slot}` slot required here{by}: "
                + $"`{inner}` and `{outer}` are different declarations, and a declared type converts to no other. "
                + $"Pass a value of type `{slot}`, or declare the slot as `{value}`.",
                error);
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

    /// <summary>
    /// A list that builds a record (an <c>init</c> seed, an example, a
    /// construction) sets fields, never a path: a path there is TRULIC2010,
    /// its one error. Its value takes the field at the path's end as its
    /// context, so bare braces are typed, but no slot rule judges it; a
    /// value of another declaration there is the path's error alone. A
    /// whole field keeps the slot's judgment, TRULIC2147 for another
    /// declaration.
    /// </summary>
    [Theory]
    [InlineData("init", "H.P: Point { X: 0 }", "path")]
    [InlineData("init", "H.P: Lib.Point { X: 0 }", "path")]
    [InlineData("init", "H.P: { X: 0 }", "path")]
    [InlineData("init", "H: Holder { P: Point { X: 0 } }", "whole foreign")]
    [InlineData("example", "H.P: Point { X: 0 }", "path")]
    [InlineData("example", "H.P: Lib.Point { X: 0 }", "path")]
    [InlineData("example", "H.P: { X: 0 }", "path")]
    [InlineData("example", "H: Holder { P: Point { X: 0 } }", "whole foreign")]
    [InlineData("construction", "H.P: Point { X: 0 }", "path")]
    [InlineData("construction", "H.P: Lib.Point { X: 0 }", "path")]
    [InlineData("construction", "H.P: { X: 0 }", "path")]
    [InlineData("construction", "H: Holder { P: Point { X: 0 } }", "whole foreign")]
    public void APathInABuild_IsItsOneError_AndAWholeFieldKeepsTheSlotsJudgment(
        string place, string assignment, string outcome)
    {
        var body = place switch
        {
            "init" => $"shape Box {{\n  H: Holder\n\n  transitions {{\n    init {{ {assignment} }}\n    Keep: _ => unchanged\n  }}\n}}\n",
            "example" => $"shape Box {{\n  H: Holder\n\n  example Ex {{\n    {assignment}\n  }}\n}}\n",
            _ => $"shape Box {{\n  H: Holder\n}}\n\npure F(): Box {{\n  return Box {{ {assignment} }};\n}}\n",
        };
        var use = Head + body;
        string At(string marker, int offset)
        {
            var at = use.IndexOf(marker, StringComparison.Ordinal) + offset;
            return $"({use[..at].Count(c => c == '\n') + 1},{at - use.LastIndexOf('\n', at)})";
        }
        string[] expected = outcome == "path"
            ? [$"{DiagnosticCodes.InvalidFieldAccess} {At(assignment, 0)}"]
            : [$"{DiagnosticCodes.DeclaredTypeMismatch} {At("P: Point", 3)}"];
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Lib), TrulicParser.Parse(use)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
            .OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column)
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column})")
            .ToList();
        Assert.Equal(expected, errors);
    }

    /// <summary>
    /// An item <c>add</c> refuses (TRULIC2132) names its element and its type
    /// by module when both are a <c>Point</c>.
    /// </summary>
    [Fact]
    public void AnAddedItemOfTheOtherPoint_IsNamedByModule()
    {
        var use = Head + """
            pure F(): Integer
              verify "v" { () == 1 }
            {
              let xs = [Point { X: 1 }].add(Lib.Point { X: 2 });
              return 1;
            }

            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Lib), TrulicParser.Parse(use)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}")
            .ToList();
        var error = Assert.Single(errors);
        Assert.Equal("TRULIC2132 `add` on a value of type `List` takes an element of type `Probe.Use.Point`, and "
            + "`Lib.Point { X: 2 }` has type `Probe.Lib.Point`.", error);
    }
}
