using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A stored container that lands at an alias over a container lands at that
/// alias as a whole value (§3.3): <c>return m;</c> with <c>m: Map&lt;String, B&gt;</c>
/// at <c>type Gate: Map&lt;String, BA&gt; check value.Length &gt; 1</c> runs the
/// alias's check, so it owes the landing proof (<c>TRULIC3020</c>) as a value of
/// the alias's own container does, with the same remedies, and a guard, the
/// function's own check or the clause discharges it. The grid crosses the
/// container kind, the position the value lands at, the alias's shape, the
/// state of its proof and the source: a <c>stored</c> container whose elements
/// convert to the alias's, against the <c>base</c> twin of the alias's own
/// container, which lands through the typed conversion. Each cell's outcome is
/// stated by rule, and each stored cell must equal its base twin.
/// </summary>
public class StoredContainerAliasLandingGridTests
{
    // The code is spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string Unproven = "TRULIC3020";

    private static readonly string[] Kinds = ["Map", "List", "Nested", "Option"];
    private static readonly string[] Positions = ["return", "let", "argument", "field", "some", "element"];
    // Bare has no check; Gate has one; Outer is an alias over Gate.
    private static readonly string[] Shapes = ["Bare", "Gate", "Outer"];
    private static readonly string[] States = ["open", "guarded", "checked", "carried"];
    private static readonly string[] Sources = ["stored", "base"];

    private sealed record Kind(string Name, string Stored, string Base, string Check, string Guard, string Two, string One);

    private static Kind KindOf(string name) => name switch
    {
        "Map" => new(name, "Map<String, B>", "Map<String, BA>", "value.Length > 1", "m.Length > 1",
            "Map { \"a\": B { N: 1 }, \"b\": B { N: 2 } }", "Map { \"a\": B { N: 1 } }"),
        "List" => new(name, "List<B>", "List<BA>", "value.Length > 1", "m.Length > 1",
            "[B { N: 1 }, B { N: 2 }]", "[B { N: 1 }]"),
        "Nested" => new(name, "List<Option<B>>", "List<Option<BA>>", "value.Length > 1", "m.Length > 1",
            "[Some(B { N: 1 }), Some(B { N: 2 })]", "[Some(B { N: 1 })]"),
        "Option" => new(name, "Option<B>", "Option<BA>", "value != None", "m != None", "Some(B { N: 1 })", "None"),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    public static IEnumerable<object[]> Cells =>
        from kind in Kinds
        from position in Positions
        from shape in Shapes
        from state in shape == "Bare" ? ["open"] : States
        from source in Sources
        select new object[] { kind, position, shape, state, source };

    [Fact]
    public void Population() => Assert.Equal(4 * 6 * (1 + 4 + 4) * 2, Cells.Count());

    /// <summary>One generated function: its module, name, first and last
    /// line, and the line and column of the value that lands.</summary>
    private sealed record Cell(string Module, string Function, int First, int Last, int Line, int Column);

    private sealed record Grid(VerifyRun Run, Dictionary<string, Cell> Cells, Dictionary<string, Cell> Shapes, Dictionary<string, Cell> Places);

    private static readonly Lazy<Grid> Shared = new(Build);

    private static string Key(string kind, string position, string shape, string state, string source) =>
        $"{kind}/{position}/{shape}/{state}/{source}";

    private static Grid Build()
    {
        var cells = new Dictionary<string, Cell>(StringComparer.Ordinal);
        var shapes = new Dictionary<string, Cell>(StringComparer.Ordinal);
        var places = new Dictionary<string, Cell>(StringComparer.Ordinal);
        var dir = Path.Combine(Path.GetTempPath(), "trulic-container-alias-landing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
            foreach (var kind in Kinds)
                File.WriteAllText(Path.Combine(dir, kind + ".trulic"), KindModule(KindOf(kind), cells));
            File.WriteAllText(Path.Combine(dir, "Shapes.trulic"), ShapesModule(shapes));
            File.WriteAllText(Path.Combine(dir, "Places.trulic"), PlacesModule(places));
            File.WriteAllText(Path.Combine(dir, "Grid.ImportLib.trulic"), ImportLib);
            File.WriteAllText(Path.Combine(dir, "Grid.ImportApp.trulic"), ImportApp);
            File.WriteAllText(Path.Combine(dir, "Grid.TypeCase.trulic"), TypeCaseModule);
            foreach (var (module, text) in VariantModules())
                File.WriteAllText(Path.Combine(dir, module + ".trulic"), text);
            var config = TrulicProjectConfig.Empty with
            {
                Diagnostics = new Dictionary<string, ConfigSeverityOverride>
                {
                    [DiagnosticCodes.DeadContractMember] = ConfigSeverityOverride.Warning,
                },
            };
            var run = VerifyRunner.Run(dir, config: config);
            return new Grid(run with
            {
                Diagnostics = TrulicProjectConfigLoader.ApplyOverrides(run.Diagnostics, config),
                ModuleDiagnostics = TrulicProjectConfigLoader.ApplyOverrides(run.ModuleDiagnostics, config),
            }, cells, shapes, places);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    /// <summary>Appends lines and records where each cell stands.</summary>
    private sealed class Writer(string module)
    {
        private readonly StringBuilder _text = new();
        private int _line;

        public string Module => module;

        public int Line => _line;

        public void Add(string text)
        {
            foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
            {
                _text.Append(line).Append('\n');
                _line++;
            }
        }

        /// <summary>The line and column of the last <paramref name="value"/> in the
        /// first line from <paramref name="from"/> that holds <paramref name="marker"/>.</summary>
        public (int Line, int Column) Find(int from, string marker, string value)
        {
            var lines = _text.ToString().Split('\n');
            for (var i = from - 1; i < lines.Length; i++)
                if (lines[i].IndexOf(marker, StringComparison.Ordinal) is var at and >= 0)
                    return (i + 1, at + marker.LastIndexOf(value, StringComparison.Ordinal) + 1);
            throw new InvalidOperationException($"`{marker}` is not in {module}");
        }

        public override string ToString() => _text.ToString();
    }

    private static string KindModule(Kind kind, Dictionary<string, Cell> cells)
    {
        var w = new Writer($"Grid.{kind.Name}Cells");
        w.Add($$"""
            module {{w.Module}}

            error E { Bad, Short }

            shape B { N: Integer }

            type BA: B

            type Bare: {{kind.Base}}

            type Gate: {{kind.Base}}
              check {{kind.Check}} rejects E.Bad

            type Outer: Gate

            """);
        foreach (var shape in Shapes)
            w.Add($$"""
                shape Holder{{shape}} { Items: {{shape}} }

                pure Take{{shape}}(p: {{shape}}): {{shape}}
                  verify "take" { ({{kind.Two}}) == {{kind.Two}} }
                {
                  return p;
                }

                """);
        foreach (var cell in Cells.Where(c => (string)c[0] == kind.Name))
        {
            var (position, shape, state, source) = ((string)cell[1], (string)cell[2], (string)cell[3], (string)cell[4]);
            var (returns, expected, body, marker) = position switch
            {
                "return" => (shape, kind.Two, "return m;", "return m;"),
                "let" => (shape, kind.Two, $"let p: {shape} = m;\n  return p;", "= m;"),
                "argument" => (shape, kind.Two, $"return Take{shape}(m);", "(m)"),
                "field" => (shape, kind.Two, $"let h = Holder{shape} {{ Items: m }};\n  return h.Items;", "Items: m"),
                "some" => ($"Option<{shape}>", $"Some({kind.Two})", "return Some(m);", "Some(m)"),
                "element" => ($"List<{shape}>", $"[{kind.Two}]", "return [m];", "[m]"),
                _ => throw new InvalidOperationException(position),
            };
            var head = new List<string>();
            var rows = new List<string> { $"({kind.Two}) == {expected}" };
            switch (state)
            {
                case "guarded":
                    head.Add("rejects E.Short");
                    rows.Add($"({kind.One}) rejects E.Short");
                    body = $"if (!({kind.Guard})) {{\n    reject E.Short;\n  }}\n  {body}";
                    break;
                case "checked":
                    head.Add("rejects E.Short");
                    head.Add($"check {kind.Guard} rejects E.Short");
                    rows.Add($"({kind.One}) rejects E.Short");
                    break;
                case "carried":
                    head.Add("rejects E.Bad");
                    rows.Add($"({kind.One}) rejects E.Bad");
                    break;
            }
            var name = $"F_{position}_{shape}_{state}_{source}";
            var first = w.Line + 1;
            w.Add($"pure {name}(m: {(source == "stored" ? kind.Stored : kind.Base)}): {returns}");
            foreach (var line in head)
                w.Add("  " + line);
            w.Add("  verify \"cell\" {");
            foreach (var row in rows)
                w.Add("    " + row);
            w.Add("  }\n{");
            w.Add("  " + body);
            w.Add("}\n");
            var (at, column) = w.Find(first, marker, "m");
            cells[Key(kind.Name, position, shape, state, source)] = new Cell(w.Module, name, first, w.Line, at, column);
        }
        return w.ToString();
    }

    /// <summary>
    /// The shapes the main grid holds fixed, over a list: an alias over a
    /// container as an element of another, a chain whose two aliases each
    /// check, an alias over the base container (its own base differs from
    /// `Gate`'s, so it is no sibling and lands), an explicit read of a
    /// sibling source's value, the
    /// results of a branch, an argument in a lambda, and a row input.
    /// </summary>
    private static string ShapesModule(Dictionary<string, Cell> shapes)
    {
        var w = new Writer("Grid.Shapes");
        w.Add("""
            module Grid.Shapes

            error E { Bad, Many }

            shape B { N: Integer }

            type BA: B

            type Gate: List<BA>
              check value.Length > 1 rejects E.Bad

            type Capped: Gate
              check value.Length < 4 rejects E.Many

            type Pos: Integer
              check value > 0 rejects E.Bad
              verify "pos" {
                (1) == 1
                (0) rejects E.Bad
              }

            type Price: Decimal
              check value > 0 rejects E.Bad
              verify "price" {
                (1.5) == 1.5
                (0) rejects E.Bad
              }

            union Pick(Pos, String)

            type Free: Integer

            union Open(Free, String)

            type Rows: List<Gate>

            type Loose: List<B>

            type Other: List<BA>

            type RA: List<RA>

            type RB: List<RB>
              check value.Length < 3 rejects E.Many
              verify "rb" {
                ([]) == RB([])
                ([RB([]), RB([]), RB([])]) rejects E.Many
              }

            shape Held<T> { V: T }

            type GoodHeld: Held<Integer>
              check value.V > 0 rejects E.Bad
              verify "good held" {
                (Held { V: 1 }) == GoodHeld(Held { V: 1 })
                (Held { V: 0 }) rejects E.Bad
              }

            pure Count(g: Gate): Integer
              verify "count" { ([BA(B { N: 1 }), BA(B { N: 2 })]) == 2 }
            {
              return g.Length;
            }

            """);
        void Add(string name, string signature, string rows, string body, string marker)
        {
            var first = w.Line + 1;
            w.Add($"pure {name}{signature}\n  verify \"cell\" {{\n{rows}\n  }}\n{{\n  {body}\n}}\n");
            var (at, column) = w.Find(first, marker, "m");
            shapes[name] = new Cell(w.Module, name, first, w.Line, at, column);
        }
        const string two = "[B { N: 1 }, B { N: 2 }]";
        Add("ElementAlias", "(m: List<List<B>>): Rows", $"    ([{two}]) == [{two}]", "return m;", "return m;");
        Add("TwoChecks", "(m: List<B>): Capped", $"    ({two}) == {two}", "return m;", "return m;");
        Add("TwoChecksCarried", "(m: List<B>): Capped\n  rejects E",
            $"    ({two}) == {two}\n    ([B {{ N: 1 }}]) rejects E.Bad\n"
            + "    ([B { N: 1 }, B { N: 2 }, B { N: 3 }, B { N: 4 }]) rejects E.Many",
            "return m;", "return m;");
        Add("AliasSource", "(m: Loose): Gate", $"    ({two}) == {two}", "return m;", "return m;");
        Add("Sibling", "(m: Other): Gate",
            "    ([BA(B { N: 1 }), BA(B { N: 2 })]) == [BA(B { N: 1 }), BA(B { N: 2 })]", "return m.Value;", "return m.Value;");
        Add("Branch", "(m: List<B>, flag: Boolean): Gate",
            $"    ({two}, true) == {two}\n    ({two}, false) == {two}",
            "return if (flag) { m } else { m };", "{ m } else");
        Add("Lambda", "(ms: List<List<B>>): Integer", $"    ([{two}]) == 1",
            "return ms.map(m => Count(m)).Length;", "Count(m)");
        Add("RowInput", "(m: Gate): Integer", "    ([BA(B { N: 1 }), BA(B { N: 2 })]) == 2", "return m.Length;", "m.Length");
        // A stored `Result` lands arm by arm, as a list lands element by
        // element: an arm that enters an alias with a check owes the proof,
        // in either arm and inside a map, as the list does.
        Add("ResultSuccess", "(m: List<Result<Integer, String>>): List<Result<Pos, String>>",
            "    ([]) == []", "return m;", "return m;");
        Add("ResultError", "(m: List<Result<String, Integer>>): List<Result<String, Pos>>",
            "    ([]) == []", "return m;", "return m;");
        Add("ResultInMap", "(m: Map<String, Result<Integer, String>>): Map<String, Result<Pos, String>>",
            "    (Map { }) == Map { }", "return m;", "return m;");
        Add("ElementOfList", "(m: List<Integer>): List<Pos>", "    ([1]) == [1]", "return m;", "return m;");
        // A stored list widens element by element (#1477): an element that
        // widens into an alias with a check owes the proof, as an element
        // that enters it unwidened does; widening into the bare number owes
        // none, nor does an element that is already the type of a case.
        Add("WidenedElement", "(m: List<Integer>): List<Price>", "    ([1]) == [1]", "return m;", "return m;");
        Add("WidenedElementOpen", "(m: List<Integer>): List<Decimal>", "    ([1]) == [1]", "return m;", "return m;");
        Add("CaseElement", "(m: List<Pos>): List<Pick>", "    ([1]) == [Pos(1)]", "return m;", "return m;");
        // An option's scalar payload enters a case as a whole value does: a
        // step into an alias with a check owes the proof, as an element
        // that enters the alias does, and one into an alias with none owes
        // nothing. So does a whole value that enters the case.
        Add("PayloadCase", "(m: Option<Integer>): Option<Pick>", "    (None) == None", "return m;", "return m;");
        Add("PayloadCaseOpen", "(m: Option<Integer>): Option<Open>", "    (None) == None", "return m;", "return m;");
        Add("WholeCase", "(m: Integer): Pick", "    (1) == Pick.Pos(Pos(1))", "return m;", "return m;");
        Add("WholeCaseOpen", "(m: Integer): Open", "    (1) == Open.Free(Free(1))", "return m;", "return m;");
        // A case entry owes the proof at the case's type, as a landing at
        // `Pos` itself does: a value the facts prove passes, wherever it
        // lands at the union.
        Add("WholeCaseLet", "(n: Integer): Pick", "    (1) == Pick.Pos(Pos(5))",
            "let m = 5;\n  let x: Pick = m;\n  return x;", "Pick = m");
        Add("WholeCaseBranch", "(m: Integer): Pick", "    (1) == Pick.Pos(Pos(1))\n    (0) == Pick.Pos(Pos(1))",
            "return if (m > 0) { m } else { 1 };", "{ m } else");
        Add("WholeCaseGuardClause", "(m: Integer): Pick", "    (1) == Pick.Pos(Pos(1))\n    (0) == Pick.Pos(Pos(1))",
            "if (m <= 0) {\n    return 1;\n  }\n  return m;", "return m;");
        Add("WholeCaseListLiteral", "(n: Integer): List<Pick>", "    (1) == [Pick.Pos(Pos(5))]",
            "let m = 5;\n  return [m];", "[m]");
        Add("WholeCaseSome", "(n: Integer): Option<Pick>", "    (1) == Some(Pick.Pos(Pos(5)))",
            "let m = 5;\n  return Some(m);", "Some(m)");
        // A seed the slot builds takes the slot at the alias's base, so it is
        // no landing either; only the fold's result lands.
        Add("FoldSlotSeed", "(ms: List<B>): Gate\n  rejects E.Bad",
            $"    ({two}) == {two}\n    ([B {{ N: 1 }}]) rejects E.Bad", "return ms.fold([], acc => x => acc.add(x));", "return ms");
        Add("FoldSlotSeedOpen", "(ms: List<B>): Gate", $"    ({two}) == {two}",
            "return ms.fold([], acc => x => acc.add(x));", "return ms");
        // `Some(0)` is the accumulator at `Option<Integer>`, so the `0` is no
        // landing; the result reaches `Option<Pos>` element by element.
        Add("ZeroSeed", "(ms: List<Integer>): Option<Pos>", "    ([1, 2]) == Some(2)",
            "return ms.fold(Some(0), acc => x => Some(x));", "return ms");
        // A stored instance of a generic shape rebuilt at another instance
        // (§3.9): a type argument that reads down to its base, enters a case
        // or widens enters no alias with a check, and owes nothing; the
        // rebuilt value at an alias with a check over the instance owes the
        // proof, as the alias's own instance does, whole or as an element.
        Add("InstanceAliasToBase", "(m: Held<Free>): Held<Integer>", "    (Held { V: 1 }) == Held { V: 1 }", "return m;", "return m;");
        Add("InstanceCase", "(m: Held<Pos>): Held<Pick>", "    (Held { V: 1 }) == Held { V: Pos(1) }", "return m;", "return m;");
        Add("InstanceWidenOpen", "(m: Held<Integer>): Held<Decimal>", "    (Held { V: 1 }) == Held { V: 1 }", "return m;", "return m;");
        Add("InstanceAtCheckedAlias", "(m: Held<Free>): GoodHeld", "    (Held { V: 1 }) == GoodHeld(Held { V: 1 })", "return m;", "return m;");
        Add("InstanceTwinAtCheckedAlias", "(m: Held<Integer>): GoodHeld", "    (Held { V: 1 }) == GoodHeld(Held { V: 1 })", "return m;", "return m;");
        Add("InstanceElementAtCheckedAlias", "(m: List<Held<Free>>): List<GoodHeld>", "    ([Held { V: 1 }]) == [GoodHeld(Held { V: 1 })]", "return m;", "return m;");
        Add("InstanceTwinElementAtCheckedAlias", "(m: List<Held<Integer>>): List<GoodHeld>", "    ([Held { V: 1 }]) == [GoodHeld(Held { V: 1 })]", "return m;", "return m;");
        // A recursive alias with a check: the root landing is guarded, and
        // each element of `m` lands at `RB` too, so the element proof is owed
        // although the element pair is the root pair again (q10).
        Add("RecursiveChecked", "(m: RA): RB", "    (RA([RA([])])) == RB([RB([])])\n    (RA([RA([]), RA([]), RA([])])) == RB([])",
            "if (m.Length < 3) {\n    return m;\n  }\n  return RB([]);", "return m;");
        return w.ToString();
    }

    // The positions the main grid holds fixed, over a list (and a map's key),
    // each with its remedy as the second state: the clause, or the arrow's
    // own `when`, which a transition takes instead of a clause. The seed
    // places are folds whose seed accumulates at its own type: a branch
    // result or a `Some` payload of the seed is no landing either.
    private static readonly string[] Places =
        ["with", "match", "table", "check", "mapkey", "fold", "transition", "arrow", "ifseed", "matchseed", "someseed", "mapcb", "mapif", "mapmatch", "maptable", "mapnested", "mapsome", "maplist"];

    private static string[] PlaceStates(string place) => place switch
    {
        "transition" or "arrow" => ["open", "guarded"],
        // The fold's `Option` result lands at the alias element by element,
        // which the encoder refuses whatever the clause carries.
        "someseed" => ["open"],
        _ => ["open", "carried"],
    };

    public static IEnumerable<object[]> PlaceCells =>
        from place in Places
        from state in PlaceStates(place)
        from source in Sources
        select new object[] { place, state, source };

    [Fact]
    public void PlacePopulation() => Assert.Equal((17 * 2 + 1) * 2, PlaceCells.Count());

    private static string PlaceKey(string place, string state, string source) => $"{place}/{state}/{source}";

    private static string PlacesModule(Dictionary<string, Cell> places)
    {
        const string two = "[B { N: 1 }, B { N: 2 }]";
        const string one = "[B { N: 1 }]";
        const string three = "[B { N: 1 }, B { N: 2 }, B { N: 3 }]";
        var w = new Writer("Grid.Places");
        w.Add($$"""
            module Grid.Places

            error E { Bad, Short }

            shape B { N: Integer }

            type BA: B

            type Gate: List<BA>
              check value.Length > 1 rejects E.Bad

            type KS: String

            type KeyGate: Map<KS, Integer>
              check value.Length > 1 rejects E.Bad

            shape Box { Items: Gate }

            pure Count(g: Gate): Integer
              verify "count" { ({{two}}) == 2 }
            {
              return g.Length;
            }

            """);
        foreach (var cell in PlaceCells)
        {
            var (place, state, source) = ((string)cell[0], (string)cell[1], (string)cell[2]);
            var suffix = $"{state}_{source}";
            var list = source == "stored" ? "List<B>" : "List<BA>";
            var carried = state == "carried";
            var clause = carried ? "\n  rejects E.Bad" : "";
            var (name, text, marker, value) = place switch
            {
                "with" => ($"With_{suffix}", $$"""
                    pure With_{{suffix}}(b: Box, m: {{list}}): Box{{clause}}
                      verify "cell" {
                        (Box { Items: {{two}} }, {{two}}) == Box { Items: {{two}} }{{(carried ? $"\n    (Box {{ Items: {two} }}, {one}) rejects E.Bad" : "")}}
                      }
                    {
                      return b with { Items: m };
                    }
                    """, "{ Items: m }", "m"),
                "match" => ($"Match_{suffix}", $$"""
                    pure Match_{{suffix}}(m: {{list}}, k: Integer): Gate{{clause}}
                      verify "cell" {
                        ({{two}}, 0) == {{two}}
                        ({{two}}, 1) == {{two}}{{(carried ? $"\n    ({one}, 0) rejects E.Bad" : "")}}
                      }
                    {
                      return match k { 0 => m, _ => {{two}} };
                    }
                    """, "0 => m", "m"),
                "table" => ($"Table_{suffix}", $$"""
                    pure Table_{{suffix}}(m: {{list}}, k: Integer): Gate{{clause}}
                      verify "cell" {
                        ({{two}}, 0) == {{two}}
                        ({{two}}, 1) == {{two}}{{(carried ? $"\n    ({one}, 0) rejects E.Bad" : "")}}
                      }
                    {
                      return table (k) {
                        (< 1) => m
                        (>= 1) => {{two}}
                      };
                    }
                    """, "(< 1) => m", "m"),
                "check" => ($"Check_{suffix}", $$"""
                    pure Check_{{suffix}}(m: {{list}}): Integer
                      rejects {{(carried ? "E" : "E.Short")}}
                      check Count(m) > 2 rejects E.Short
                      verify "cell" {
                        ({{three}}) == 3
                        ({{two}}) rejects E.Short{{(carried ? $"\n    ({one}) rejects E.Bad" : "")}}
                      }
                    {
                      return m.Length;
                    }
                    """, "Count(m)", "m"),
                "mapkey" => ($"MapKey_{suffix}", $$"""
                    pure MapKey_{{suffix}}(m: {{(source == "stored" ? "Map<String, Integer>" : "Map<KS, Integer>")}}): KeyGate{{clause}}
                      verify "cell" {
                        (Map { "a": 1, "b": 2 }) == Map { "a": 1, "b": 2 }{{(carried ? "\n    (Map { \"a\": 1 }) rejects E.Bad" : "")}}
                      }
                    {
                      return m;
                    }
                    """, "return m;", "m"),
                "fold" => ($"Fold_{suffix}", $$"""
                    pure Fold_{{suffix}}(ms: {{list}}, m: {{list}}): Gate{{clause}}
                      verify "cell" {
                        (ms: {{two}}, m: []) == {{two}}{{(carried ? $"\n    (ms: [], m: {one}) rejects E.Bad" : "")}}
                      }
                    {
                      return ms.fold(m, acc => x => acc.add(x));
                    }
                    """, "ms.fold(m", "ms.fold"),
                "transition" => ($"Slot_{suffix}", $$"""
                    union Slot_{{suffix}} {
                      Empty
                      Full(Items: Gate)

                      transitions {
                        {{(state == "guarded"
                            ? $"Fill(m: {list}) {{\n      Empty => Full(m) when m.Length > 1\n      Empty => Empty\n    }}"
                            : $"Fill(m: {list}): Empty => Full(m)")}}

                        verify "cell" {
                          Fill(Empty, {{two}}) == Full({{two}}){{(state == "guarded" ? $"\n      Fill(Empty, {one}) == Empty" : "")}}
                        }
                      }
                    }
                    """, "=> Full(m)", "m"),
                "arrow" => ($"Cart_{suffix}", $$"""
                    union Ev_{{suffix}} {
                      Put(Items: {{list}})
                    }

                    shape Cart_{{suffix}} {
                      Items: Gate

                      transitions {
                        init { Items: {{two}} }
                        Ev_{{suffix}} {
                          {{(state == "guarded"
                              ? "Put { Items: m }: _ => with { Items: m } when m.Length > 1\n      Put: _ => unchanged"
                              : "Put { Items: m }: _ => with { Items: m }")}}
                        }

                        verify "cell" {
                          [Ev_{{suffix}}.Put { Items: {{three}} }] is { Items: {{three}} }{{(state == "guarded" ? $"\n      [Ev_{suffix}.Put {{ Items: {one} }}] is {{ Items: {two} }}" : "")}}
                        }
                      }
                    }
                    """, "with { Items: m }", "m"),
                "ifseed" => ($"IfSeed_{suffix}", $$"""
                    pure IfSeed_{{suffix}}(f: Boolean, ms: {{list}}, m: {{list}}): Gate{{clause}}
                      verify "cell" {
                        (f: true, ms: {{two}}, m: []) == {{two}}
                        (f: false, ms: {{two}}, m: []) == {{two}}{{(carried ? $"\n    (f: true, ms: [], m: {one}) rejects E.Bad" : "")}}
                      }
                    {
                      return ms.fold(if (f) { m } else { m }, acc => x => acc.add(x));
                    }
                    """, "ms.fold(if", "ms.fold"),
                "matchseed" => ($"MatchSeed_{suffix}", $$"""
                    pure MatchSeed_{{suffix}}(ms: {{list}}, m: {{list}}): Gate{{clause}}
                      verify "cell" {
                        (ms: {{two}}, m: []) == {{two}}
                        (ms: [], m: {{two}}) == {{two}}{{(carried ? $"\n    (ms: [], m: {one}) rejects E.Bad" : "")}}
                      }
                    {
                      return ms.fold(match m.Length { 0 => m, _ => m }, acc => x => acc.add(x));
                    }
                    """, "ms.fold(match", "ms.fold"),
                "someseed" => ($"SomeSeed_{suffix}", $$"""
                    pure SomeSeed_{{suffix}}(ms: {{list}}, m: {{list}}): Option<Gate>
                      verify "cell" {
                        (ms: {{one}}, m: []) == Some([B { N: 1 }, B { N: 1 }])
                      }
                    {
                      return ms.fold(Some(m), acc => x => Some([x, x]));
                    }
                    """, "ms.fold(Some", "ms.fold"),
                // The landing stands where the emitter converts: the stored
                // list `map` returns, at the call; the twin's typed element, at
                // the callback's result.
                "mapcb" => ($"MapCb_{suffix}", $$"""
                    pure MapCb_{{suffix}}(ms: List<{{list}}>): List<Gate>{{clause}}
                      verify "cell" {
                        ([{{two}}]) == [{{two}}]{{(carried ? $"\n    ([{one}]) rejects E.Bad" : "")}}
                      }
                    {
                      return ms.map(x => x);
                    }
                    """, "ms.map(x => x)", "ms.map"),
                "mapif" or "mapmatch" or "maptable" => ($"Map{place[3..]}_{suffix}", $$"""
                    pure Map{{place[3..]}}_{{suffix}}(ms: List<{{list}}>, k: Integer): List<Gate>{{clause}}
                      verify "cell" {
                        ([{{two}}], 0) == [{{two}}]
                        ([{{two}}], 1) == [{{two}}]{{(carried ? $"\n    ([{one}], 0) rejects E.Bad" : "")}}
                      }
                    {
                      return ms.map(x => {{MapBody(place)}});
                    }
                    """, "return ms.map(", "ms.map"),
                // A callback whose result wraps the branch: the emitter writes
                // the `Some` or the list literal as it is and converts the list
                // the call returns, the twin's as well, so no part of the
                // result is a landing.
                "mapsome" or "maplist" => ($"Map{place[3..]}_{suffix}", $$"""
                    pure Map{{place[3..]}}_{{suffix}}(ms: List<{{list}}>, k: Integer): List<{{(place == "mapsome" ? "Option" : "List")}}<Gate>>{{clause}}
                      verify "cell" {
                        ([{{two}}], 0) == [{{Wrapped(place, two)}}]
                        ([{{two}}], 1) == [{{Wrapped(place, two)}}]{{(carried ? $"\n    ([{one}], 0) rejects E.Bad" : "")}}
                      }
                    {
                      return ms.map(x => {{Wrapped(place, MapBody("mapif"))}});
                    }
                    """, "return ms.map(", "ms.map"),
                "mapnested" => ($"MapNested_{suffix}", $$"""
                    pure MapNested_{{suffix}}(mss: List<List<{{list}}>>): List<List<Gate>>{{clause}}
                      verify "cell" {
                        ([[{{two}}]]) == [[{{two}}]]{{(carried ? $"\n    ([[{one}]]) rejects E.Bad" : "")}}
                      }
                    {
                      return mss.map(ms => ms.map(x => x));
                    }
                    """, "return mss.map(", "mss.map"),
                _ => throw new InvalidOperationException(place),
            };
            var first = w.Line + 1;
            w.Add(text + "\n");
            var (at, column) = w.Find(first, marker, value);
            places[PlaceKey(place, state, source)] = new Cell(w.Module, name, first, w.Line, at, column);
        }
        return w.ToString();
    }

    // A variant whose name another union also declares, each cell its own
    // module so the order of the two unions is the cell's: the payload's type
    // comes from the union the call names, never the first one to declare the
    // name. `site` is where the bare name stands: the transition's target, or
    // the verify row, with the other spelled `Box.Full`.
    private static readonly string[] Unions = ["plain", "generic"];
    private static readonly string[] Orders = ["before", "after"];
    private static readonly string[] Sites = ["target", "row"];

    public static IEnumerable<object[]> VariantCells =>
        from union in Unions
        from order in Orders
        from site in Sites
        select new object[] { union, order, site };

    [Fact]
    public void VariantPopulation() => Assert.Equal(2 * 2 * 2, VariantCells.Count());

    private static string VariantModuleName(string union, string order, string site) =>
        $"Grid.Variant{char.ToUpperInvariant(union[0])}{union[1..]}{char.ToUpperInvariant(order[0])}{order[1..]}"
        + $"{char.ToUpperInvariant(site[0])}{site[1..]}";

    /// <summary>The variant cells, and the generic union Codex's round-2
    /// review wrote, whose payload is no type parameter.</summary>
    private static IEnumerable<(string Module, string Text)> VariantModules()
    {
        const string other = """
            union Other {
              Full(D: Money)
              Zero
            }
            """;
        foreach (var cell in VariantCells)
        {
            var (union, order, site) = ((string)cell[0], (string)cell[1], (string)cell[2]);
            var generic = union == "generic";
            var module = VariantModuleName(union, order, site);
            var box = $$"""
                union {{(generic ? "Box<T>" : "Box")}} {
                  Empty
                  Full(V: {{(generic ? "T" : "Integer")}})

                  transitions {
                    Fill(v: {{(generic ? "T" : "Integer")}}): Empty => {{(site == "target" ? "Full(v)" : "Box.Full(v)")}}

                    verify "row" {
                      Fill(Empty, 1) is {{(site == "row" ? "Full(1)" : "Box.Full(1)")}}
                    }
                  }
                }
                """;
            yield return (module, $"module {module}\n\ntype Money: Decimal\n\n"
                + (order == "before" ? $"{other}\n\n{box}\n" : $"{box}\n\n{other}\n"));
        }
        yield return ("Grid.VariantCodex", """
            module Grid.VariantCodex

            type Money: Decimal

            union Other {
              Full(Value: Money)
              Zero
            }

            union Box<T> {
              Empty
              Full(Value: Integer)

              transitions {
                Fill(t: T): Empty => Full(1)

                verify "row" {
                  Fill(Empty, 7) is Box.Full(1)
                }
              }
            }

            """);
    }

    private static void AssertModuleCompilesAndRuns(Grid grid, string module)
    {
        Assert.Empty(grid.Run.ModuleDiagnostics
            .Where(d => d.Diagnostic.Severity != DiagnosticSeverity.Info
                && (d.ModuleName == module || d.ModuleName is null))
            .Select(d => $"{d.ModuleName} {d.Diagnostic}"));
        var results = grid.Run.Results.Where(r => r.SourceFile.EndsWith(module + ".trulic", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(results);
        Assert.All(results, r => Assert.True(r.State == VerificationState.Verified, $"{r.EntryName}: {r.State} {r.Message}"));
    }

    [Theory]
    [MemberData(nameof(VariantCells))]
    public void EachVariantCell_CompilesAndRuns(string union, string order, string site) =>
        AssertModuleCompilesAndRuns(Shared.Value, VariantModuleName(union, order, site));

    [Fact]
    public void AGenericUnionsBareTarget_TakesItsOwnPayload_BesideAnotherUnionsVariant() =>
        AssertModuleCompilesAndRuns(Shared.Value, "Grid.VariantCodex");

    // An imported union and a local one of the same name: each construction
    // takes the payload of the union it binds, whichever module declares it
    // (Codex round 3 on AH). Each pair's payloads differ so that taking the
    // other union's fields fails in the host: `Box` writes a `Decimal` into an
    // `Integer`, and `Tag` a `String` into a `Decimal`. The call reaches the
    // variant registry; the qualified record literal does not (a seeded wrong
    // registry answer for `Tag.Full` leaves it green), so `Tag` guards the
    // record lowering's own field types. The imported
    // unions are reached through their module's qualifier only, so they stand
    // where no slot names them; a slot of the imported type beside the local
    // namesake binds the local union, and analysis types a qualified call's
    // argument at the local payload (plan item BD), so neither is a cell here.
    private const string ImportLib = """
        module Grid.ImportLib

        union Box {
          Full(V: Integer)
          Empty
        }

        union Tag {
          Full(V: String)
          Empty
        }

        type Code: Integer

        union Mail(Code, String)

        type Marker: String

        """;

    private const string ImportApp = """
        module Grid.ImportApp

        import Grid.ImportLib as L { Marker }

        union Box {
          Full(V: Decimal)
          Empty

          transitions {
            FillBare(v: Decimal): Empty => Full(v)
            FillQualified(v: Decimal): Empty => Box.Full(v)

            verify "rows" {
              FillBare(Empty, 1.5) is Full(1.5)
              FillQualified(Empty, 1.5) is Box.Full(1.5)
            }
          }
        }

        union Tag {
          Full(V: Decimal)
          Empty
        }

        pure LetImported(): Integer
          verify "row" { () == 1 }
        {
          let v = L.Box.Full(1);
          return 1;
        }

        pure LetImportedRecord(): Integer
          verify "row" { () == 1 }
        {
          let v = L.Tag.Full { V: "abc" };
          return 1;
        }

        pure ReturnLocalQualified(): Box
          verify "row" { () == Box.Full(1.5) }
        {
          return Box.Full(1.5);
        }

        pure ReturnLocalBare(): Box
          verify "row" { () == Full(1.5) }
        {
          return Full(1.5);
        }

        pure ReturnLocalRecord(): Box
          verify "row" { () == Box.Full { V: 1.5 } }
        {
          return Full { V: 1.5 };
        }

        type Code: Decimal

        union Mail(Code, String)

        pure LetImportedCase(): Integer
          verify "row" { () == 1 }
        {
          let v = L.Mail.String("x");
          return 1;
        }

        pure ReturnLocalCase(c: Code): Mail
          verify "row" { (1.5) == Mail.Code(1.5) }
        {
          return Mail.Code(c);
        }

        """;

    public static TheoryData<string> ImportCells => new()
    {
        "FillBare(Empty, 1.5) is Full(1.5)",
        "FillQualified(Empty, 1.5) is Box.Full(1.5)",
        "LetImported",
        "LetImportedRecord",
        "ReturnLocalQualified",
        "ReturnLocalBare",
        "ReturnLocalRecord",
        // Type cases (#1424): a module-qualified case of the imported union,
        // and an explicit case of the local one, whose `Code` is another number.
        "LetImportedCase",
        "ReturnLocalCase",
    };

    // A type case (#1424) whose type is the checked container alias, inside a
    // transition's payload: a stored list built into the case explicitly
    // lands at the alias, as the alias's own container does (the `base` twin),
    // and the arrow's `when` proves it.
    private const string TypeCaseModule = """
        module Grid.TypeCase

        error E { Bad }

        shape B { N: Integer }

        type BA: B

        type Gate: List<BA>
          check value.Length > 1 rejects E.Bad
          verify "gate" {
            ([BA(B { N: 1 }), BA(B { N: 2 })]) == [BA(B { N: 1 }), BA(B { N: 2 })]
            ([BA(B { N: 1 })]) rejects E.Bad
          }

        union Load(Gate, String)

        union Slot {
          Empty
          Full(Items: Load)

          transitions {
            FillCase(g: Gate): Empty => Full(Load.Gate(g))
            FillValue(g: Gate): Empty => Full(g)
            FillStored(m: List<B>): Empty => Full(Load.Gate(m))
            FillBase(m: List<BA>): Empty => Full(Load.Gate(m))
            FillGuarded(m: List<B>) {
              Empty => Full(Load.Gate(m)) when m.Length > 1
              Empty => Empty
            }

            verify "rows" {
              FillCase(Empty, [B { N: 1 }, B { N: 2 }]) == Full(Load.Gate([B { N: 1 }, B { N: 2 }]))
              FillValue(Empty, [B { N: 1 }, B { N: 2 }]) == Full(Load.Gate([B { N: 1 }, B { N: 2 }]))
              FillStored(Empty, [B { N: 1 }, B { N: 2 }]) == Full(Load.Gate([B { N: 1 }, B { N: 2 }]))
              FillBase(Empty, [B { N: 1 }, B { N: 2 }]) == Full(Load.Gate([B { N: 1 }, B { N: 2 }]))
              FillGuarded(Empty, [B { N: 1 }, B { N: 2 }]) == Full(Load.Gate([B { N: 1 }, B { N: 2 }]))
              FillGuarded(Empty, [B { N: 1 }]) == Empty
            }
          }
        }

        """;

    [Fact]
    public void ATypeCaseOverTheAlias_InATransitionPayload_LandsAsItsBaseTwinDoes()
    {
        var grid = Shared.Value;
        var lines = TypeCaseModule.ReplaceLineEndings("\n").Split('\n');
        (int, int) At(string arrow)
        {
            var line = Array.FindIndex(lines, l => l.Contains(arrow, StringComparison.Ordinal));
            return (line + 1, lines[line].LastIndexOf("(m)", StringComparison.Ordinal) + 2);
        }
        var errors = grid.Run.ModuleDiagnostics
            .Where(d => d.ModuleName == "Grid.TypeCase" && d.Diagnostic.Severity != DiagnosticSeverity.Info)
            .Select(d => d.Diagnostic)
            .ToList();
        Assert.Equal([At("FillStored(m: List<B>)"), At("FillBase(m: List<BA>)")],
            errors.Select(e => (e.Location.Line, e.Location.Column)));
        Assert.All(errors, e =>
        {
            Assert.Equal(Unproven, e.Code);
            Assert.Equal(Message("List"), e.Message);
            Assert.Equal(errors[0].Help, e.Help);
        });
        var results = grid.Run.Results.Where(r => r.SourceFile.EndsWith("Grid.TypeCase.trulic", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, results.Count(r => r.Claim == ModuleVcClaim.AliasLanding && r.State == VerificationState.Failed));
        Assert.All(results.Where(r => !(r.Claim == ModuleVcClaim.AliasLanding && r.State == VerificationState.Failed)),
            r => Assert.True(r.State == VerificationState.Verified, $"{r.EntryName}: {r.State} {r.Message}"));
        Assert.Contains(results, r => r.Claim != ModuleVcClaim.AliasLanding);
    }

    /// <summary>A cell is a function, whose rows must all run and pass, or a
    /// transition's row, which must run and pass at its own line.</summary>
    [Theory]
    [MemberData(nameof(ImportCells))]
    public void AnImportedAndALocalUnionOfOneName_EachTakeTheirOwnPayload(string cell)
    {
        var grid = Shared.Value;
        AssertModuleCompilesAndRuns(grid, "Grid.ImportApp");
        var lines = ImportApp.ReplaceLineEndings("\n").Split('\n');
        var row = Array.FindIndex(lines, l => l.Contains(cell, StringComparison.Ordinal)) + 1;
        var results = cell.Contains('(', StringComparison.Ordinal)
            ? grid.Run.Results.Where(r => r.SourceFile.EndsWith("Grid.ImportApp.trulic", StringComparison.Ordinal) && r.Line == row).ToList()
            : grid.Run.Results.Where(r => r.TargetFunction == $"Grid.ImportApp.{cell}").ToList();
        Assert.True(row > 0);
        Assert.NotEmpty(results);
        Assert.All(results, r => Assert.True(r.State == VerificationState.Verified, $"{r.EntryName}: {r.State} {r.Message}"));
    }

    private static List<VerificationResult> ResultsByLines(Grid grid, Cell cell) =>
        grid.Run.Results.Where(r => r.SourceFile.EndsWith("Places.trulic", StringComparison.Ordinal)
            && r.Line >= cell.First && r.Line <= cell.Last).ToList();

    private static string PlaceMessage(string place) => place switch
    {
        "mapkey" => "`m` may not be a valid KeyGate: Z3 found a value of it, which fails `value.Length > 1` (E.Bad).",
        "fold" => FoldUnread("ms.fold(m, acc => x => acc.add(x))"),
        "ifseed" or "matchseed" => FoldUnread("ms.fold(…, acc => x => acc.add(x))"),
        "someseed" => "implicit stored-container landing into `Gate` requires an element proof the encoder cannot express",
        _ => "`m` may not be a valid Gate: Z3 found it can be (as seq.empty (Seq __trulic_sort_ListElement)), which fails `value.Length > 1` (E.Bad).",
    };

    private static string FoldUnread(string call) =>
        $"cannot prove that `{call}` is a valid Gate: Z3 does not read `{call}` (member call `fold` is not encoded).";

    /// <summary>Whether the landing of an open place is refused rather than
    /// failed: a fold's result, which Z3 does not read, and an element
    /// landing.</summary>
    private static bool Refused(string place) => place is "fold" or "ifseed" or "matchseed" or "someseed";

    /// <summary>
    /// A <c>map</c> callback at <c>List&lt;Gate&gt;</c>: a plain result
    /// (<c>mapcb</c>), an <c>if</c>, a <c>match</c> or a <c>table</c> whose
    /// results are the item, and a nested <c>map</c>. The stored list the call
    /// returns converts element by element at the call, refused as an element
    /// landing, whatever the callback's shape: the emitter writes the callback's
    /// results as they are. The twin's results, typed at the alias, land in the
    /// lambda, where each keeps its throw, so the remedies leave out the
    /// clause: the plain result once, a branching body at the branch and at
    /// each result, a nested map's inner item once. Every row runs. A carried
    /// clause is reported never used either way (TRULIC3003): the obligations
    /// count neither an element landing nor one in a lambda (pre-existing).
    /// A callback that wraps its branch in a <c>Some</c> or a list literal
    /// (<c>mapsome</c>, <c>maplist</c>) does not fill the element in either
    /// source, the twin's <c>Option&lt;List&lt;BA&gt;&gt;</c> no more than the
    /// stored one, so the emitter converts the list the call returns in both:
    /// one refused landing at the call, nothing in the callback.
    /// </summary>
    private static void AssertMapCallback(
        string place, Cell cell, string state, string source, List<Diagnostic> diagnostics, List<VerificationResult> results)
    {
        var warnings = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}");
        Assert.Equal(state == "carried"
            ? [$"TRULIC3003 {cell.First}:1 Rejection 'E.Bad' is declared in `rejects E.Bad` but never used in function '{cell.Function}'"]
            : Array.Empty<string>(), warnings);
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        var landings = results.Where(r => r.State != VerificationState.Verified).ToList();
        Assert.All(landings, r => Assert.Equal(ModuleVcClaim.AliasLanding, r.Claim));
        Assert.All(errors, e => Assert.Equal(Unproven, e.Code));
        if (source == "stored" || place is "mapsome" or "maplist")
        {
            var error = Assert.Single(errors);
            Assert.Equal("implicit stored-container landing into `Gate` requires an element proof the encoder cannot express", error.Message);
            Assert.Equal((cell.Line, cell.Column), (error.Location.Line, error.Location.Column));
            var landing = Assert.Single(landings);
            Assert.Equal(VerificationState.Refused, landing.State);
            Assert.Equal((cell.Line, cell.Column), (landing.Line, landing.Column));
            return;
        }
        var (count, message, refused) = place switch
        {
            "mapcb" => (1, Message("List").Replace("`m`", "`x`", StringComparison.Ordinal), false),
            "mapnested" => (1, "cannot prove that `x` is a valid Gate: Z3 does not read what `ms` holds beyond its element type.", true),
            _ => (3, Message("List").Replace("`m`", "`x`", StringComparison.Ordinal), false),
        };
        Assert.Equal(count, errors.Count);
        Assert.All(errors, e =>
        {
            Assert.Equal(message, e.Message);
            // In the callback, never at the call.
            Assert.True(e.Location.Line > cell.Line || e.Location.Line == cell.Line && e.Location.Column > cell.Column,
                $"{e.Location.Line}:{e.Location.Column} is not inside the callback of the call at {cell.Line}:{cell.Column}");
            Assert.DoesNotContain("declare the rejection", e.Help, StringComparison.Ordinal);
        });
        Assert.Equal(count, landings.Count);
        Assert.All(landings, r => Assert.Equal(refused ? VerificationState.Refused : VerificationState.Failed, r.State));
        Assert.Equal(errors.Select(e => (e.Location.Line, e.Location.Column)).Order(), landings.Select(r => (r.Line, r.Column)).Order());
    }

    private static bool IsMapPlace(string place) =>
        place is "mapcb" or "mapif" or "mapmatch" or "maptable" or "mapnested" or "mapsome" or "maplist";

    /// <summary>A value inside the wrapper a wrapped place's callback
    /// returns: a <c>Some</c> or a one-item list literal.</summary>
    private static string Wrapped(string place, string value) => place == "mapsome" ? $"Some({value})" : $"[{value}]";

    private static string MapBody(string place) => place switch
    {
        "mapif" => "if (k > 0) { x } else { x }",
        "mapmatch" => "match k { 0 => x, _ => x }",
        _ => "table (k) {\n    (< 1) => x\n    (>= 1) => x\n  }",
    };

    /// <summary>An open landing owes the proof once, at the value; a fold's
    /// stored seed is no landing, since the fold accumulates at the seed's
    /// own type and only its result enters the slot, which Z3 does not read.
    /// The remedy discharges it, and every row runs.</summary>
    [Theory]
    [MemberData(nameof(PlaceCells))]
    public void EachPlace_HasItsRulesOutcome(string place, string state, string source)
    {
        var grid = Shared.Value;
        var cell = grid.Places[PlaceKey(place, state, source)];
        var diagnostics = DiagnosticsOf(grid, cell).Where(d => d.Severity != DiagnosticSeverity.Info).ToList();
        var results = ResultsByLines(grid, cell);
        Assert.NotEmpty(results);
        if (IsMapPlace(place))
        {
            AssertMapCallback(place, cell, state, source, diagnostics, results);
            return;
        }
        if (state != "open")
        {
            Assert.Empty(diagnostics);
            Assert.All(results, r => Assert.True(r.State == VerificationState.Verified, $"{r.EntryName}: {r.State} {r.Message}"));
            return;
        }
        var error = Assert.Single(diagnostics);
        Assert.Equal(Unproven, error.Code);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(PlaceMessage(place), error.Message);
        Assert.Equal((cell.Line, cell.Column), (error.Location.Line, error.Location.Column));
        var landing = Assert.Single(results, r => r.State != VerificationState.Verified);
        Assert.Equal(ModuleVcClaim.AliasLanding, landing.Claim);
        Assert.Equal(Refused(place) ? VerificationState.Refused : VerificationState.Failed, landing.State);
    }

    [Theory]
    [MemberData(nameof(PlaceCells))]
    public void EachStoredPlace_MatchesItsBaseTwin(string place, string state, string source)
    {
        // A `map` callback lands where the emitter converts, which differs
        // between the two sources (`AssertMapCallback` states each).
        if (source != "stored" || IsMapPlace(place))
            return;
        var grid = Shared.Value;
        var stored = grid.Places[PlaceKey(place, state, "stored")];
        var twin = grid.Places[PlaceKey(place, state, "base")];
        static IEnumerable<string> Errors(Grid g, Cell c) =>
            DiagnosticsOf(g, c).Select(d => $"{d.Code} {d.Severity} {Relative(c, d.Location.Line, d.Location.Column)} {d.Message} | {d.Help}");
        static IEnumerable<string> States(Grid g, Cell c) =>
            ResultsByLines(g, c).Select(r => $"{r.Claim} {r.State} {Relative(c, r.Line, r.Column)}").Order(StringComparer.Ordinal);
        Assert.Equal(Errors(grid, twin), Errors(grid, stored));
        Assert.Equal(States(grid, twin), States(grid, stored));
    }

    /// <summary>A position in a cell, relative to the value that lands: the
    /// line from it, and on its line the column from it, since a twin's
    /// parameter type can stand on that line and shift what follows.</summary>
    private static string Relative(Cell cell, int line, int column) =>
        line == cell.Line ? $"0:{column - cell.Column}" : $"{line - cell.Line}:{column}";

    private static List<Diagnostic> DiagnosticsOf(Grid grid, Cell cell) =>
        grid.Run.ModuleDiagnostics
            .Where(d => d.ModuleName == cell.Module
                && d.Diagnostic.Location.Line >= cell.First && d.Diagnostic.Location.Line <= cell.Last)
            .Select(d => d.Diagnostic)
            .ToList();

    private static List<VerificationResult> ResultsOf(Grid grid, Cell cell) =>
        grid.Run.Results.Where(r => r.TargetFunction == $"{cell.Module}.{cell.Function}").ToList();

    private static string Message(string kind) => kind switch
    {
        "Map" => "`m` may not be a valid Gate: Z3 found a value of it, which fails `value.Length > 1` (E.Bad).",
        "Option" => "cannot prove that `m` is a valid Gate: Z3 does not read the checks of Gate (expression form `NoneExpr` is not encoded).",
        _ => "`m` may not be a valid Gate: Z3 found it can be (as seq.empty (Seq __trulic_sort_ListElement)), which fails `value.Length > 1` (E.Bad).",
    };

    private static string Remedies(Kind kind) =>
        "Remedies, in order: 1) take `m` as a `Gate` parameter, so the caller lands it; "
        + $"2) guard the landing with `if ({kind.Guard}) {{ … }}`; "
        + "3) handle it with `match Gate(m) { E.Bad => …  w => … }`; 4) declare the rejection: `rejects E.Bad`.";

    /// <summary>
    /// Whether the cell owes a proof it does not have: an open landing at an
    /// alias with a check. A guard or a check over <c>None</c> restates the
    /// Option's check, yet the gate refuses it before it reads the guard, for
    /// the alias's own container too (the base twin), so those cells owe it as
    /// well.
    /// </summary>
    private static bool Owes(string kind, string shape, string state) =>
        shape != "Bare" && (state == "open" || kind == "Option" && state is "guarded" or "checked");

    [Theory]
    [MemberData(nameof(Cells))]
    public void EachCell_HasItsRulesOutcome(string kind, string position, string shape, string state, string source)
    {
        var grid = Shared.Value;
        var cell = grid.Cells[Key(kind, position, shape, state, source)];
        var diagnostics = DiagnosticsOf(grid, cell);
        var results = ResultsOf(grid, cell);
        Assert.NotEmpty(results);
        // A guard that rejects reads as a precondition, which a hint offers.
        var hints = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Info).ToList();
        Assert.Equal(state == "guarded" ? new[] { "TRULIC6001" } : [], hints.Select(h => h.Code));
        diagnostics = diagnostics.Except(hints).ToList();
        if (!Owes(kind, shape, state))
        {
            Assert.Empty(diagnostics);
            Assert.All(results, r => Assert.Equal(VerificationState.Verified, r.State));
            return;
        }
        var error = Assert.Single(diagnostics);
        Assert.Equal(Unproven, error.Code);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(Message(kind), error.Message);
        Assert.Equal(Remedies(KindOf(kind)), error.Help);
        Assert.Equal((cell.Line, cell.Column), (error.Location.Line, error.Location.Column));
        var landing = Assert.Single(results, r => r.State != VerificationState.Verified);
        Assert.Equal(ModuleVcClaim.AliasLanding, landing.Claim);
        Assert.Equal(kind == "Option" ? VerificationState.Refused : VerificationState.Failed, landing.State);
        Assert.Equal((cell.Line, cell.Column), (landing.Line, landing.Column));
    }

    /// <summary>A stored container lands as the alias's own container does:
    /// the same errors, at the same column, with the same remedies, and rows
    /// and claims in the same states.</summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void EachStoredCell_MatchesItsBaseTwin(string kind, string position, string shape, string state, string source)
    {
        if (source != "stored")
            return;
        var grid = Shared.Value;
        var stored = grid.Cells[Key(kind, position, shape, state, "stored")];
        var twin = grid.Cells[Key(kind, position, shape, state, "base")];
        static IEnumerable<string> Errors(Grid g, Cell c) =>
            DiagnosticsOf(g, c).Select(d => $"{d.Code} {d.Severity} {Relative(c, d.Location.Line, d.Location.Column)} {d.Message} | {d.Help}");
        static IEnumerable<string> States(Grid g, Cell c) =>
            ResultsOf(g, c).Select(r => $"{r.Claim} {r.State}").Order(StringComparer.Ordinal);
        Assert.Equal(Errors(grid, twin), Errors(grid, stored));
        Assert.Equal(States(grid, twin), States(grid, stored));
    }

    // Z3 reads no check of an alias over a generic instance (`T` against `Integer`).
    private const string HeldUnread =
        "cannot prove that `m` is a valid GoodHeld: Z3 does not read the checks of GoodHeld (`>` compares `T` on one side "
        + "and `Integer` on the other, and this tier encodes no common sort for the two).";

    public static TheoryData<string, string[]> ShapeCells => new()
    {
        { "ElementAlias", ["implicit stored-container landing into `Gate` requires an element proof the encoder cannot express"] },
        {
            "TwoChecks",
            [
                "`m` may not be a valid Gate: Z3 found it can be (as seq.empty (Seq __trulic_sort_ListElement)), which fails `value.Length > 1` (E.Bad).",
                "`m` may not be a valid Capped: Z3 found a value of it, which fails `value.Length < 4` (E.Many).",
            ]
        },
        { "TwoChecksCarried", [] },
        { "AliasSource", ["`m` may not be a valid Gate: Z3 found it can be (as seq.empty (Seq __trulic_sort_ListElement)), which fails `value.Length > 1` (E.Bad)."] },
        { "Sibling", ["`m.Value` may not be a valid Gate: Z3 found it can be (as seq.empty (Seq __trulic_sort_ListElement)), which fails `value.Length > 1` (E.Bad)."] },
        { "Lambda", ["`m` may not be a valid Gate: Z3 found it can be (as seq.empty (Seq __trulic_sort_ListElement)), which fails `value.Length > 1` (E.Bad)."] },
        { "RowInput", [] },
        { "ResultSuccess", ["implicit stored-container landing into `Pos` requires an element proof the encoder cannot express"] },
        { "ResultError", ["implicit stored-container landing into `Pos` requires an element proof the encoder cannot express"] },
        { "ResultInMap", ["implicit stored-container landing into `Pos` requires an element proof the encoder cannot express"] },
        { "ElementOfList", ["implicit stored-container landing into `Pos` requires an element proof the encoder cannot express"] },
        { "WidenedElement", ["implicit stored-container landing into `Price` requires an element proof the encoder cannot express"] },
        { "WidenedElementOpen", [] },
        { "CaseElement", [] },
        { "PayloadCase", ["implicit stored-container landing into `Pos` requires an element proof the encoder cannot express"] },
        { "PayloadCaseOpen", [] },
        // Z3 reads the value before it enters the case, at the case's type.
        { "WholeCase", ["`m` may not be a valid Pos: Z3 found it can be 0, which fails `value > 0` (E.Bad)."] },
        { "WholeCaseOpen", [] },
        { "WholeCaseLet", [] },
        { "WholeCaseBranch", [] },
        { "WholeCaseGuardClause", [] },
        { "WholeCaseListLiteral", [] },
        { "WholeCaseSome", [] },
        { "FoldSlotSeed", [] },
        { "ZeroSeed", ["implicit stored-container landing into `Pos` requires an element proof the encoder cannot express"] },
        { "RecursiveChecked", ["implicit stored-container landing into `RB` requires an element proof the encoder cannot express"] },
        { "InstanceAliasToBase", [] },
        { "InstanceCase", [] },
        { "InstanceWidenOpen", [] },
        // The rebuilt instance owes what the alias's own instance owes.
        { "InstanceAtCheckedAlias", [HeldUnread] },
        { "InstanceTwinAtCheckedAlias", [HeldUnread] },
        { "InstanceElementAtCheckedAlias", ["implicit stored-container landing into `GoodHeld` requires an element proof the encoder cannot express"] },
        { "InstanceTwinElementAtCheckedAlias", ["implicit stored-container landing into `GoodHeld` requires an element proof the encoder cannot express"] },
        {
            "FoldSlotSeedOpen",
            [
                "cannot prove that `ms.fold([], acc => x => acc.add(x))` is a valid Gate: Z3 does not read "
                + "`ms.fold([], acc => x => acc.add(x))` (member call `fold` is not encoded).",
            ]
        },
    };

    [Theory]
    [MemberData(nameof(ShapeCells))]
    public void EachShape_HasItsOutcome(string function, string[] messages)
    {
        var grid = Shared.Value;
        var cell = grid.Shapes[function];
        var diagnostics = DiagnosticsOf(grid, cell);
        Assert.Equal(messages, diagnostics.Select(d => d.Message));
        Assert.All(diagnostics, d =>
        {
            Assert.Equal(Unproven, d.Code);
            Assert.Equal((cell.Line, cell.Column), (d.Location.Line, d.Location.Column));
        });
        var results = ResultsOf(grid, cell);
        Assert.Equal(messages.Length, results.Count(r => r.Claim == ModuleVcClaim.AliasLanding && r.State != VerificationState.Verified));
        Assert.All(results.Where(r => r.Claim != ModuleVcClaim.AliasLanding), r => Assert.Equal(VerificationState.Verified, r.State));
    }

    // `Other` shares `Gate`'s base `List<BA>`, so it is a sibling. `Loose` is over
    // `List<B>`, a different base; the `AliasSource` cell pins that it lands and
    // owes the landing proof.
    [Fact]
    public void AnImplicitSiblingSource_IsRefusedBeforeItsLandingProof()
    {
        const string source = "module RejectedAliases\nshape B { N: Integer }\ntype BA: B\n"
            + "type Gate: List<BA>\ntype Loose: List<B>\ntype Other: List<BA>\n"
            + "private pure F(m: Other): Gate\n{ return m; }";
        Assert.Equal([new Diagnostic(DiagnosticCodes.DeclaredTypeMismatch,
            "`m` cannot land at `Gate`: sibling aliases `Other` and `Gate` never coerce to each other",
            DiagnosticSeverity.Error, new Trulic.Compiler.Ast.SourceLocation(8, 10))],
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    [Fact]
    public void AnElementAlias_IsRefusedAsAnElementLanding()
    {
        var grid = Shared.Value;
        var error = Assert.Single(DiagnosticsOf(grid, grid.Shapes["ElementAlias"]));
        Assert.Equal(
            "construct each checked element explicitly, proving its checks or handling its rejection before storing the container",
            error.Help);
        var landing = Assert.Single(ResultsOf(grid, grid.Shapes["ElementAlias"]), r => r.Claim == ModuleVcClaim.AliasLanding);
        Assert.Equal(VerificationState.Refused, landing.State);
    }

    [Fact]
    public void EachResultOfABranch_LandsOnItsOwn()
    {
        var grid = Shared.Value;
        var cell = grid.Shapes["Branch"];
        var errors = DiagnosticsOf(grid, cell);
        var line = cell.Line;
        Assert.Equal([(line, cell.Column), (line, cell.Column + "m } else { ".Length)],
            errors.Select(e => (e.Location.Line, e.Location.Column)));
        Assert.All(errors, e => Assert.Equal(Unproven, e.Code));
    }

    [Fact]
    public void ALandingInALambda_KeepsItsThrow_SoTheClauseIsNoRemedy()
    {
        var grid = Shared.Value;
        var error = Assert.Single(DiagnosticsOf(grid, grid.Shapes["Lambda"]));
        Assert.Equal(
            "Remedies, in order: 1) take `m` as a `Gate` parameter, so the caller lands it; "
            + "2) guard the landing with `if (m.Length > 1) { … }`; 3) handle it with `match Gate(m) { E.Bad => …  w => … }`.",
            error.Help);
    }

    /// <summary>
    /// A populated <c>List&lt;Result&lt;Integer, String&gt;&gt;</c> from an
    /// extern, landed at <c>List&lt;Result&lt;UserId, String&gt;&gt;</c> over a
    /// checked <c>UserId</c>, owes the landing proof as the
    /// <c>List&lt;Integer&gt;</c> at <c>List&lt;UserId&gt;</c> beside it does:
    /// a payload that fails the check is refused before it runs, not thrown
    /// when it does.
    /// </summary>
    [Fact]
    public void AnExternResultLanding_OwesTheProofAsAListLandingDoes()
    {
        var dir = Directory.CreateTempSubdirectory("trulic-result-landing-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(dir, "Host.trulic"), """
                extern module Lr.Host impl "Host.impl.cs"

                /// Pairs a number with an error.
                public extern Pairs(n: Integer): List<Result<Integer, String>>
                  because "builds two results"

                /// Lists a number.
                public extern Numbers(n: Integer): List<Integer>
                  because "builds one number"
                """);
            File.WriteAllText(Path.Combine(dir, "Host.impl.cs"), """
                using Trulic.Runtime;
                namespace Lr.Host;
                public static partial class HostFunctions
                {
                    private static partial TrulicList<Result<long, string>> Pairs__Impl(long n) =>
                        TrulicList.Of(Result.Ok<long, string>(n), Result.Error<long, string>("bad"));
                    private static partial TrulicList<long> Numbers__Impl(long n) => TrulicList.Of(n);
                }
                """);
            File.WriteAllText(Path.Combine(dir, "App.trulic"), """
                module Lr.App

                import Lr.Host

                error IdError {
                  NotPositive
                }

                type UserId: Integer
                  check value > 0 rejects IdError.NotPositive
                  verify "pos" { (1) == UserId(1) }
                  verify "neg" { (0) rejects IdError.NotPositive }

                private pure Landed(n: Integer): List<Result<UserId, String>>
                  rejects ExternFault
                {
                  let xs = Pairs(n);
                  return xs;
                }

                private pure LandedList(n: Integer): List<UserId>
                  rejects ExternFault
                {
                  let xs = Numbers(n);
                  return xs;
                }

                pure CountOk(n: Integer): Integer
                  rejects ExternFault
                  verify "ok" { (7) == 2 }
                {
                  return Landed(n).Length;
                }

                pure CountList(n: Integer): Integer
                  rejects ExternFault
                  verify "ok" { (7) == 1 }
                {
                  return LandedList(n).Length;
                }
                """);
            var run = VerifyRunner.Run(dir);
            var landings = run.ModuleDiagnostics
                .Where(d => d.Diagnostic.Code == Unproven)
                .Select(d => $"{d.ModuleName} {d.Diagnostic.Location.Line}:{d.Diagnostic.Location.Column} {d.Diagnostic.Message}")
                .ToList();
            Assert.Equal(
            [
                "Lr.App 18:10 implicit stored-container landing into `UserId` requires an element proof the encoder cannot express",
                "Lr.App 25:10 implicit stored-container landing into `UserId` requires an element proof the encoder cannot express",
            ], landings);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    /// <summary>
    /// Two recursive aliases over one container land at each other with no
    /// alias check to prove, and the landing walk ends where the pair recurs:
    /// the rows run and pass.
    /// </summary>
    [Fact]
    public void TwoRecursiveAliases_LandWithNoProofOwed()
    {
        var dir = Directory.CreateTempSubdirectory("trulic-recursive-landing-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(dir, "R.trulic"), """
                module R
                type A: List<A>
                type B: List<B>
                pure F(x: List<A>): List<B>
                  verify "row" { ([A([A([])])]) == [B([B([])])] }
                { return x; }
                """);
            var run = VerifyRunner.Run(dir);
            Assert.Empty(run.ModuleDiagnostics.Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Diagnostic.ToString()));
            Assert.Contains(run.Results, r => r.EntryName == "F_row" && r.State == VerificationState.Verified);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    [Fact]
    public void TheGridRunsClean_OutsideItsCells()
    {
        var grid = Shared.Value;
        var inCells = grid.Cells.Values.Concat(grid.Shapes.Values).Concat(grid.Places.Values).ToList();
        var outside = grid.Run.ModuleDiagnostics
            .Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error
                // The type-case module's two landings are pinned by its own test.
                && d.ModuleName != "Grid.TypeCase"
                && !inCells.Any(c => c.Module == d.ModuleName
                    && d.Diagnostic.Location.Line >= c.First && d.Diagnostic.Location.Line <= c.Last))
            .Select(d => $"{d.ModuleName} {d.Diagnostic}")
            .ToList();
        Assert.Empty(outside);
    }
}
