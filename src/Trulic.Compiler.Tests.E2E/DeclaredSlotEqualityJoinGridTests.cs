using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>The holder, branch and depth axes are hand-kept. A holder added to
/// <see cref="Trulic.Compiler.Analysis.Binding.ResultFlow.Results"/> needs a cell here;
/// the size assertion does not discover it. The family axis crosses a declared
/// value (<c>Point</c> beside <c>Lib.Point</c>) with a stored container
/// (<c>List&lt;String&gt;</c> beside <c>List&lt;Integer&gt;</c>, #1465).</summary>
public class DeclaredSlotEqualityJoinGridTests
{
    private const string Library = "module Probe.Lib\nshape Point { X: Integer }\nshape Marker { N: Integer }";
    private const string Local = "Point { X: 1 }";
    private const string Foreign = "Lib.Point { X: 1 }";

    /// <summary>Each family's element type, the value of that type, the value
    /// of the other type, a second value of the element type, and the
    /// functions the use module adds.</summary>
    private static readonly Dictionary<string, (string Type, string Local, string Foreign, string Other, string Helpers)> Families =
        new(StringComparer.Ordinal)
        {
            ["declared"] = ("Point", Local, Foreign, "Point { X: 2 }", ""),
            ["raw"] = ("List<Integer>", "Valid()", "Other()", "[2]",
                "private pure Other(): List<String> { return [\"a\"]; }\nprivate pure Valid(): List<Integer> { return [1]; }\n"),
        };

    // Callback receiver kinds and path spellings are not crossed here.
    private static readonly (string Name, string Value, string Type, string Part)[] Builders =
    [
        ("bare", "{v}", "{t}", "element"),
        ("some", "Some({v})", "Option<{t}>", "payload"),
        ("list", "[{v}]", "List<{t}>", "element"),
        ("repeat", "List.Repeat({v}, 1)", "List<{t}>", "element"),
        ("add-receiver", "[{v}].add({item})", "List<{t}>", "element"),
        ("map", "[1].map(x => {v})", "List<{t}>", "element"),
        ("map-literal", "Map { \"a\": {v} }", "Map<String, {t}>", "value"),
    ];

    // Each focal branch has two results; larger result sets are outside this grid.
    private static readonly string[] Branches = ["if", "match", "table"];
    private static readonly string[] States = ["matching", "foreign", "mixed-first", "mixed-last"];
    private static readonly string[] Operators = ["==", "!="];
    // The base holder and [Some(holder)] bound the tested depths.
    private static readonly bool[] Nested = [false, true];

    public static IEnumerable<object[]> Cells() =>
        from family in Families.Keys
        from builder in Builders
        from branch in Branches
        from state in States
        from op in Operators
        from nested in Nested
        select new object[] { family, builder.Name, branch, state, op, nested };

    [Fact]
    public void EveryAxis_IsCrossedInFull()
    {
        var cells = Cells().ToArray();
        Assert.Equal(672, cells.Length);
        Assert.Equal(336, cells.Count(cell => (string)cell[0] == "raw"));
        Assert.Equal(168, cells.Count(cell => (string)cell[3] == "matching"));
        Assert.Equal(168, cells.Count(cell => (string)cell[3] == "foreign"));
        Assert.Equal(336, cells.Count(cell => ((string)cell[3]).StartsWith("mixed-", StringComparison.Ordinal)));
        Assert.Equal(cells.Length, cells.Select(cell => string.Join("|", cell)).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Retraction_RequiresAJoinThroughEveryContainer(
        string familyName, string builderName, string branchKind, string state, string op, bool nested)
    {
        var family = Families[familyName];
        var builder = Builders.Single(builder => builder.Name == builderName);
        var first = state is "foreign" or "mixed-first" ? family.Foreign : family.Local;
        var last = state is "foreign" or "mixed-last" ? family.Foreign : family.Local;
        var branch = branchKind switch
        {
            "if" => $"if (true) {{ {first} }} else {{ {last} }}",
            "match" => $"match 1 {{ 1 => {first}\n_ => {last} }}",
            "table" => $"match 1 {{ n => table (n) {{ (1) => {first}\n(_) => {last} }} }}",
            _ => throw new ArgumentOutOfRangeException(nameof(branchKind)),
        };
        string Wrap(string expression) => nested ? $"[Some({expression})]" : expression;
        string TypeOf(string element)
        {
            var holder = builder.Type.Replace("{t}", element, StringComparison.Ordinal);
            return nested ? $"List<Option<{holder}>>" : holder;
        }
        var expectation = Wrap(builder.Value.Replace("{v}", branch, StringComparison.Ordinal).Replace("{item}", state == "foreign" ? family.Foreign : family.Local, StringComparison.Ordinal));
        var actual = Wrap(builder.Value.Replace("{v}", op == "==" ? family.Local : family.Other, StringComparison.Ordinal).Replace("{item}", family.Local, StringComparison.Ordinal));
        var type = TypeOf(family.Type);
        var source = $"module Probe.Use\nimport Probe.Lib {{ Marker }}\nshape Point {{ X: Integer }}\n"
            + $"pure F(n: Integer): {type}\n  verify \"v\" {{ (1) {op} {expectation} }}\n{{ return {actual}; }}\n"
            + family.Helpers;

        if (state == "matching")
        {
            Assert.Equal(["v: Pass"], ListSlotElementGridTests.RunRows([Library, source], withActual: true));
            return;
        }

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Library), TrulicParser.Parse(source)]).Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        var raw = familyName == "raw";
        // A map literal is no holder the results join through, so each result
        // of another type is refused where it stands.
        if (state == "foreign" && builderName != "map-literal")
        {
            var error = Assert.Single(errors);
            var part = nested ? "element" : builder.Part;
            Assert.Equal(raw ? DiagnosticCodes.MismatchedScalarEquality : DiagnosticCodes.DeclaredTypeMismatch, error.Code);
            Assert.Equal(raw
                ? $"`{type} {op} {TypeOf("List<String>")}` is not an equality this language defines. "
                    + $"Its {part} equality `Integer {op} String` is not defined. Bring both {part} values to one type first, then compare."
                : $"`{type} {op} {type}` is not an equality this language defines: "
                    + "`Probe.Use.Point` and `Probe.Lib.Point` are different declarations, and a declared type converts to no other. "
                    + "Compare two values of one type.", error.Message);
            Assert.Equal(5, error.Location.Line);
            Assert.Equal(16, error.Location.Column);
            return;
        }

        var expected = new List<(string Code, int Line, int Column, string Message)>();
        for (var at = source.IndexOf(family.Foreign, StringComparison.Ordinal);
             at >= 0 && at < source.IndexOf("{ return", StringComparison.Ordinal);
             at = source.IndexOf(family.Foreign, at + 1, StringComparison.Ordinal))
        {
            expected.Add((
                raw ? DiagnosticCodes.ScalarSlotTypeMismatch : DiagnosticCodes.DeclaredTypeMismatch,
                source[..at].Count(c => c == '\n') + 1,
                at - source.LastIndexOf('\n', at),
                raw
                    ? "A value of type `List<String>` cannot fill the `List<Integer>` slot required here: a list converts its "
                        + "elements one by one, and a `String` element does not convert to an `Integer` one. Declare the value as a `List<Integer>` "
                        + "(a `let` takes an annotation), or declare the slot as a `List<String>`."
                    : "A value of type `Probe.Lib.Point` cannot fill the `Probe.Use.Point` slot required here: "
                        + "`Probe.Lib.Point` and `Probe.Use.Point` are different declarations, and a declared type converts to no other. "
                        + "Pass a value of type `Probe.Use.Point`, or declare the slot as `Probe.Lib.Point`."));
        }
        Assert.Equal(state == "foreign" ? 2 : 1, expected.Count);
        Assert.Equal(expected, errors.Select(e => (e.Code, e.Location.Line, e.Location.Column, e.Message))
            .OrderBy(e => e.Line).ThenBy(e => e.Column));
    }

    public static IEnumerable<object[]> Boundaries() =>
        from boundary in new[] { "argument", "field", "add-item" }
        from op in Operators
        select new object[] { boundary, op };

    [Theory]
    [MemberData(nameof(Boundaries))]
    public void IndependentSlots_KeepTheirRefusalsInsideAnEquality(string boundary, string op)
    {
        var library = Library + "\nshape Holder { P: Point }\n"
            + "pure Take(p: Point): Integer verify \"take\" { (Point { X: 1 }) == 1 } { return p.X; }";
        var (type, value, actual, source) = boundary switch
        {
            "argument" => ("Option<Integer>", "Some(Take(Point { X: 1 }))", "Some(1)", "parameter 'p' of function 'Take'"),
            "field" => ("Option<Holder>", "Some(Holder { P: Point { X: 1 } })", "Some(Holder { P: Lib.Point { X: 1 } })", "field 'P' of 'Holder'"),
            "add-item" => ("List<Point>", "[Point { X: 1 }].add(if (true) { Lib.Point { X: 1 } } else { Point { X: 1 } })", "[Point { X: 1 }, Point { X: 1 }]", ""),
            _ => throw new ArgumentOutOfRangeException(nameof(boundary)),
        };
        if (op == "!=") actual = actual.Replace("X: 1", "X: 2", StringComparison.Ordinal).Replace("Some(1)", "Some(2)", StringComparison.Ordinal);
        var use = $"module Probe.Use\nimport Probe.Lib {{ Holder, Take }}\nshape Point {{ X: Integer }}\n"
            + $"pure F(): {type}\nverify \"v\" {{ () {op} {value} }}\n{{ return {actual}; }}";
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(library), TrulicParser.Parse(use)]).Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        var error = Assert.Single(errors);
        if (boundary == "add-item")
        {
            Assert.Equal(DiagnosticCodes.IntrinsicArgumentType, error.Code);
            Assert.Equal("`add` on a value of type `List` takes an element of type `Probe.Use.Point`, and "
                + "the result `Lib.Point { X: 1 }` of its argument has type `Probe.Lib.Point`.", error.Message);
        }
        else
        {
            Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
            Assert.Equal($"A value of type `Probe.Use.Point` cannot fill the `Probe.Lib.Point` slot required here by {source}: "
                + "`Probe.Use.Point` and `Probe.Lib.Point` are different declarations, and a declared type converts to no other. "
                + "Pass a value of type `Probe.Lib.Point`, or declare the slot as `Probe.Use.Point`.", error.Message);
        }

        var matching = boundary == "add-item"
            ? value.Replace(Foreign, Local, StringComparison.Ordinal)
            : value.Replace("Point {", "Lib.Point {", StringComparison.Ordinal);
        Assert.Equal(["take: Pass", "v: Pass"],
            ListSlotElementGridTests.RunRows([library, use.Replace(value, matching, StringComparison.Ordinal)], withActual: true));
    }
}
