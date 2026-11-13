using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>The holder, branch and depth axes are hand-kept. A holder added to
/// <see cref="Trulic.Compiler.Analysis.Binding.ResultFlow.Results"/> needs a cell here;
/// the size assertion does not discover it.</summary>
public class DeclaredSlotEqualityJoinGridTests
{
    private const string Library = "module Probe.Lib\nshape Point { X: Integer }\nshape Marker { N: Integer }";
    private const string Local = "Point { X: 1 }";
    private const string Foreign = "Lib.Point { X: 1 }";

    // Callback receiver kinds and path spellings are not crossed here.
    private static readonly (string Name, string Value, string Type)[] Builders =
    [
        ("bare", "{v}", "Point"),
        ("some", "Some({v})", "Option<Point>"),
        ("list", "[{v}]", "List<Point>"),
        ("repeat", "List.Repeat({v}, 1)", "List<Point>"),
        ("add-receiver", "[{v}].add({item})", "List<Point>"),
        ("map", "[1].map(x => {v})", "List<Point>"),
    ];

    // Each focal branch has two results; larger result sets are outside this grid.
    private static readonly string[] Branches = ["if", "match", "table"];
    private static readonly string[] States = ["matching", "foreign", "mixed-first", "mixed-last"];
    private static readonly string[] Operators = ["==", "!="];
    // The base holder and [Some(holder)] bound the tested depths.
    private static readonly bool[] Nested = [false, true];

    public static IEnumerable<object[]> Cells() =>
        from builder in Builders
        from branch in Branches
        from state in States
        from op in Operators
        from nested in Nested
        select new object[] { builder.Name, branch, state, op, nested };

    [Fact]
    public void EveryAxis_IsCrossedInFull()
    {
        var cells = Cells().ToArray();
        Assert.Equal(288, cells.Length);
        Assert.Equal(72, cells.Count(cell => (string)cell[2] == "matching"));
        Assert.Equal(72, cells.Count(cell => (string)cell[2] == "foreign"));
        Assert.Equal(144, cells.Count(cell => ((string)cell[2]).StartsWith("mixed-", StringComparison.Ordinal)));
        Assert.Equal(cells.Length, cells.Select(cell => string.Join("|", cell)).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Retraction_RequiresAJoinThroughEveryContainer(
        string builderName, string branchKind, string state, string op, bool nested)
    {
        var builder = Builders.Single(builder => builder.Name == builderName);
        var first = state is "foreign" or "mixed-first" ? Foreign : Local;
        var last = state is "foreign" or "mixed-last" ? Foreign : Local;
        var branch = branchKind switch
        {
            "if" => $"if (true) {{ {first} }} else {{ {last} }}",
            "match" => $"match 1 {{ 1 => {first}\n_ => {last} }}",
            "table" => $"match 1 {{ n => table (n) {{ (1) => {first}\n(_) => {last} }} }}",
            _ => throw new ArgumentOutOfRangeException(nameof(branchKind)),
        };
        string Wrap(string expression) => nested ? $"[Some({expression})]" : expression;
        var expectation = Wrap(builder.Value.Replace("{v}", branch, StringComparison.Ordinal).Replace("{item}", state == "foreign" ? Foreign : Local, StringComparison.Ordinal));
        var actual = Wrap(builder.Value.Replace("{v}", op == "==" ? Local : "Point { X: 2 }", StringComparison.Ordinal).Replace("{item}", Local, StringComparison.Ordinal));
        var type = nested ? $"List<Option<{builder.Type}>>" : builder.Type;
        var source = $"module Probe.Use\nimport Probe.Lib {{ Marker }}\nshape Point {{ X: Integer }}\n"
            + $"pure F(n: Integer): {type}\n  verify \"v\" {{ (1) {op} {expectation} }}\n{{ return {actual}; }}\n";

        if (state == "matching")
        {
            Assert.Equal(["v: Pass"], ListSlotElementGridTests.RunRows([Library, source], withActual: true));
            return;
        }

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Library), TrulicParser.Parse(source)]).Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        if (state == "foreign")
        {
            Assert.Equal($"`{type} {op} {type}` is not an equality this language defines: "
                + "`Probe.Use.Point` and `Probe.Lib.Point` are different declarations, and a declared type converts to no other. "
                + "Compare two values of one type.", error.Message);
            Assert.Equal(5, error.Location.Line);
            Assert.Equal(16, error.Location.Column);
        }
        else
        {
            Assert.Equal("A value of type `Probe.Lib.Point` cannot fill the `Probe.Use.Point` slot required here: "
                + "`Probe.Lib.Point` and `Probe.Use.Point` are different declarations, and a declared type converts to no other. "
                + "Pass a value of type `Probe.Use.Point`, or declare the slot as `Probe.Lib.Point`.", error.Message);
            var at = source.IndexOf(Foreign, StringComparison.Ordinal);
            Assert.Equal(source[..at].Count(c => c == '\n') + 1, error.Location.Line);
            Assert.Equal(at - source.LastIndexOf('\n', at), error.Location.Column);
        }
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
