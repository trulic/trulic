using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// An unannotated <c>let</c> takes the type of its value (§3.15.3): over a list, a <c>Some</c>, a
/// branch, an <c>add</c> chain, a call-form variant or another <c>let</c> that holds a generic
/// construction with an instance, its name holds that instance, so the program gives the
/// diagnostics of the program with the type written on the <c>let</c> (<c>@T</c>), at the same
/// places, with the same codes and messages.
/// </summary>
public class GenericLetTypeTests
{
    private const string Header = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\ntype RoomId: Integer\ntype FloorId: Integer\n"
        + "shape Box<T> { V: T }\nunion Opt2<T> { Has(V: T), Nil }\nshape P<A, B> { X: A, Y: B }\nshape W<T> { X: T }\n"
        + "shape Quad<K, V> { A: K, B: K, C: V, D: V }\nunion Duo<K, V> { Both(A: K, B: K, C: V, D: V) }\n"
        + "private pure Gl(q: List<Quad<OrderId, RoomId>>): Integer { return 1; }\n"
        + "private pure Gll(q: List<List<Quad<OrderId, RoomId>>>): Integer { return 1; }\n"
        + "private pure Gbl(q: List<Box<List<Integer>>>): Integer { return 1; }\n"
        + "private pure Gil(q: List<List<Integer>>): Integer { return 1; }\n"
        + "private pure Mk(n: Integer): List<Box<Integer>> { return [Box { V: n }]; }\n"
        + "shape Tri<T> { A: T, B: T, C: T }\nprivate pure Gt(q: Tri<Quad<OrderId, RoomId>>): Integer { return 1; }\n";

    private const string Boxes = ": List<Box<Integer>>";

    private const string Quads = ": List<Quad<OrderId, RoomId>>";

    private const string QuadValue = "Quad { A: o, B: o, C: r, D: r }";

    /// <summary>Each row is a function body whose <c>@T</c> marks where the type goes, the type
    /// the typing pass gives the value, and the codes the annotated program gives.</summary>
    public static TheoryData<string, string, string> Instances => new()
    {
        // Members, callbacks and binders read the instance.
        { "let q@T = [Box { V: n }]; return q.map(x => x.V).Length;", Boxes, "" },
        { "let q@T = [Box { V: n }]; return q.filter(x => x.V > 0).Length;", Boxes, "6008" },
        { "let q@T = [Box { V: n }]; return q.fold(0, acc => x => acc + x.V);", Boxes, "" },
        { "let q@T = [Box { V: n }]; return match q.get(0) { Some(x) => x.V, None => 0 };", Boxes, "" },
        { "let q@T = Some(Box { V: n }); return match q { Some(x) => x.V, None => 0 };", ": Option<Box<Integer>>", "" },
        { "let q@T = [P { X: n, Y: \"s\" }]; return q.map(x => x.X).Length;", ": List<P<Integer, String>>", "" },
        { "let q@T = [Box { V: n }]; let q2 = q; return q2.map(x => x.V).Length;", Boxes, "" },
        { "let q@T = [Box { V: n }].add(Box { V: 2 }); return q.map(x => x.V).Length;", Boxes, "" },
        { "let q@T = if (n > 0) { [Box { V: n }] } else { [Box { V: 0 }] }; return q.map(x => x.V).Length;", Boxes, "" },
        // An item of the instance is added; a wrong one is refused at its field.
        { "let q@T = [Box { V: 1 }]; let z = q.add(Box { V: n }); return z.map(x => x.V).Length;", Boxes, "" },
        { "let q@T = [Opt2.Has(n)]; let z = q.add(Opt2.Has(2)); return 1;", ": List<Opt2<Integer>>", "" },
        { $"let q@T = [{QuadValue}]; let z = q.add({QuadValue}); return Gl(z);", Quads, "" },
        { "let q@T = [Box { V: n }]; let z = q.add(Box { V: \"s\" }); return 1;", Boxes, "2115" },
        // A merge joins the name at its instance.
        { "let q@T = [Box { V: n }]; let z = [q, [Box { V: 2 }]]; return 1;", Boxes, "" },
        { $"let q@T = [{QuadValue}, {QuadValue}]; let z = [q, [{QuadValue}]]; return 1;", Quads, "" },
        { $"let q@T = [{QuadValue}]; let z = [q, [{QuadValue}]]; return 1;", Quads, "" },
        { $"let q@T = Some({QuadValue}); let z = [q, Some({QuadValue})]; return 1;", ": Option<Quad<OrderId, RoomId>>", "" },
        { $"let q@T = [{QuadValue}, {QuadValue}]; let z = if (b) {{ q }} else {{ [{QuadValue}] }}; return 1;", Quads, "" },
        { $"let q@T = [{QuadValue}]; let z = [[{QuadValue}], q]; return 1;", Quads, "" },
        { $"let q@T = [{QuadValue}]; let z = match n {{ 1 => q, _ => [{QuadValue}] }}; return 1;", Quads, "" },
        { $"let q@T = [{QuadValue}]; let z = Map {{ \"a\": q, \"b\": [{QuadValue}] }}; return 1;", Quads, "" },
        { $"let q@T = Some({QuadValue}); let z = if (b) {{ q }} else {{ Some({QuadValue}) }}; return 1;", ": Option<Quad<OrderId, RoomId>>", "" },
        { "let q@T = Some(Box { V: n }); let z = if (n > 0) { q } else { Some(Box { V: 0 }) }; return 1;", ": Option<Box<Integer>>", "" },
        { $"let q@T = if (b) {{ [{QuadValue}] }} else {{ [{QuadValue}] }}; let z = [q, [{QuadValue}]]; return 1;", Quads, "" },
        { $"let q@T = [{QuadValue}]; let q2 = q; let z = [q2, [{QuadValue}]]; return 1;", Quads, "" },
        { "let q@T = [Opt2.Has(1)]; let z = [q, [Opt2.Has(1)]]; return 1;", ": List<Opt2<Integer>>", "" },
        { "let q@T = [Box { V: n }]; let z = [q, [Box { V: \"s\" }]]; return 1;", Boxes, "2121" },
        // Forms the host compiled wrongly: the name in a list, a `Some`, a field, `==` and a branch.
        { $"let q@T = [{QuadValue}, {QuadValue}]; let z = [q, q]; return 1;", Quads, "" },
        { $"let q@T = [{QuadValue}]; let z = [q, q]; return 1;", Quads, "" },
        { $"let q@T = [{QuadValue}]; let z = [q, q]; return Gll(z);", Quads, "" },
        { "let q@T = [Box { V: n }]; let z = Some(q); return 1;", Boxes, "" },
        { $"let q@T = [{QuadValue}]; let z = Some(q); return 1;", Quads, "" },
        { $"let q@T = [{QuadValue}]; let z = W {{ X: q }}; return 1;", Quads, "" },
        { "let q@T = [Box { V: n }]; return if (q == [Box { V: 1 }]) { 1 } else { 2 };", Boxes, "" },
        { $"let q@T = [{QuadValue}]; return if (q == [{QuadValue}]) {{ 1 }} else {{ 2 }};", Quads, "" },
        { "let q@T = [Box { V: n }]; let z = if (b) { q } else { [] }; return z.Length;", Boxes, "" },
        { $"let q@T = [{QuadValue}]; let z = if (b) {{ q }} else {{ [] }}; return 1;", Quads, "" },
        { $"let q@T = Some({QuadValue}); let z = if (b) {{ q }} else {{ None }}; return 1;", ": Option<Quad<OrderId, RoomId>>", "" },
    };

    /// <summary>Forms that were right before stay as their annotated programs: a bare
    /// construction, a construction or a map that holds the list, a call result, a read at a
    /// written slot, and a brace variant.</summary>
    public static TheoryData<string, string, string> Unchanged => new()
    {
        { "let q@T = Box { V: n }; let z = [q, Box { V: 2 }]; return 1;", ": Box<Integer>", "" },
        { "let q@T = Box { V: [Box { V: n }] }; let z = [q, Box { V: [Box { V: 2 }] }]; return 1;", ": Box<List<Box<Integer>>>", "" },
        { "let q@T = Map { \"a\": [Box { V: n }] }; let z = [q, Map { \"a\": [Box { V: 2 }] }]; return 1;", ": Map<String, List<Box<Integer>>>", "" },
        { "let q@T = Mk(n); return q.map(x => x.V).Length;", Boxes, "" },
        { $"let q@T = [{QuadValue}]; return Gl(q);", Quads, "" },
        { $"let q@T = {QuadValue}; let z = [q, {QuadValue}]; return 1;", ": Quad<OrderId, RoomId>", "" },
        { $"let q@T = Map {{ \"a\": {QuadValue} }}; let z = [q, Map {{ \"a\": {QuadValue} }}]; return 1;", ": Map<String, Quad<OrderId, RoomId>>", "" },
        { $"let q@T = W {{ X: {QuadValue} }}; let z = [q, W {{ X: {QuadValue} }}]; return 1;", ": W<Quad<OrderId, RoomId>>", "" },
        { "let q@T = [Duo.Both { A: o, B: o, C: r, D: r }]; let z = [q, [Duo.Both { A: o, B: o, C: r, D: r }]]; return 1;", ": List<Duo<OrderId, RoomId>>", "" },
        { $"let q@T = [{QuadValue}]; let z = [q, [{QuadValue}]]; return Gll(z);", Quads, "" },
    };

    [Theory]
    [MemberData(nameof(Instances))]
    [MemberData(nameof(Unchanged))]
    public void ALetOverAGenericConstruction_GivesItsAnnotatedProgram(string body, string annotation, string codes)
    {
        var annotated = AsAnnotated(body, annotation);
        Assert.Equal(codes, string.Join(" ", annotated.Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));
        Assert.Equal(annotated, OrderedByPlace(Analyze(Program(Plain(body)))));
    }

    /// <summary>No diagnostic of these programs names a generic declaration of the module or a
    /// built-in container without its type arguments (<c>List&lt;Box&gt;</c>, a value of type
    /// <c>List</c>): every name in a code span of a message that the module declares with type
    /// parameters, or <c>List</c>, <c>Option</c> or <c>Map</c>, is followed by its arguments.</summary>
    [Theory]
    [MemberData(nameof(Instances))]
    public void NoDiagnostic_NamesAGenericDeclarationWithoutItsArguments(string body, string annotation, string codes)
    {
        _ = (annotation, codes);
        var generic = TrulicParser.Parse(Program("")).Declarations
            .Select(declaration => declaration switch
            {
                ShapeDecl { TypeParams.Count: > 0 } shape => shape.Name,
                UnionDecl { TypeParams.Count: > 0 } union => union.Name,
                _ => null,
            })
            .OfType<string>()
            .Concat(["List", "Option", "Map"])
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(10, generic.Count);
        var bare = new List<string>();
        foreach (var diagnostic in Analyze(Program(Plain(body))))
            foreach (System.Text.RegularExpressions.Match span in System.Text.RegularExpressions.Regex.Matches(diagnostic.Message, "`([^`]*)`"))
                foreach (System.Text.RegularExpressions.Match name in System.Text.RegularExpressions.Regex.Matches(span.Groups[1].Value, @"\b[A-Za-z_][A-Za-z0-9_]*\b(?!\s*<)"))
                    if (generic.Contains(name.Value))
                        bare.Add($"{diagnostic.Code}: `{name.Value}` in {diagnostic.Message}");
        Assert.Empty(bare);
    }

    /// <summary>A value with a hole keeps §3.15.3: one the read at a written slot or a later
    /// <c>add</c> types builds, and one nothing pins keeps its TRULIC2157 at the value, with no
    /// refusal at a use of its name.</summary>
    [Theory]
    [InlineData("let q = [[]]; return Gil(q);", null)]
    [InlineData("let q = []; let z = q.add(Box { V: n }); return z.map(x => x.V).Length;", null)]
    [InlineData("let q = [Box { V: [] }]; return Gbl(q);", "Box { V: [] }")]
    [InlineData("let q = [Opt2.Nil]; let z = q.add(Opt2.Has(n)); return 1;", "Opt2.Nil")]
    [InlineData("let q = Opt2.Nil; let z = [q, Opt2.Has(n)]; return 1;", "Opt2.Nil")]
    public void AValueWithAHole_KeepsItsOneDiagnostic(string body, string? hole)
    {
        var diagnostics = Analyze(Program(body));
        if (hole is null)
        {
            Assert.Empty(diagnostics);
            return;
        }
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.TypeNotInferred, diagnostic.Code);
        Assert.Equal(Place(body, hole), (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    /// <summary>A <c>let</c> whose value holds a construction refused for a sibling pair has no
    /// type, as a <c>let</c> over the bare construction has (§3.3.1): each TRULIC2093, at the later
    /// sibling, is the only diagnostic, and no join or <c>add</c> names the declaration without its
    /// arguments.</summary>
    [Theory]
    [InlineData("let q = Quad { A: o, B: u, C: r, D: r }; let z = [q, Quad { A: o, B: o, C: f, D: f }]; return 1;")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let z = [q, [Quad { A: o, B: o, C: f, D: f }]]; return 1;")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let z = [q, [Quad { A: o, B: o, C: r, D: r }]]; return 1;")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let z = q.add(Quad { A: o, B: o, C: r, D: r }); return 1;")]
    [InlineData("let q = Some(Quad { A: o, B: u, C: r, D: r }); let z = [q, Some(Quad { A: o, B: o, C: f, D: f })]; return 1;")]
    [InlineData("let q = [[Quad { A: o, B: u, C: r, D: r }]]; let z = [q, [[Quad { A: o, B: o, C: f, D: f }]]]; return 1;")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }, Quad { A: o, B: u, C: r, D: r }]; let z = [q, [Quad { A: o, B: o, C: f, D: f }]]; return 1;")]
    public void ALetOverARefusedConstruction_HasNoType(string body)
    {
        var siblings = new List<(int Line, int Column)>();
        for (var at = body.IndexOf("u, C: r", StringComparison.Ordinal); at >= 0; at = body.IndexOf("u, C: r", at + 1, StringComparison.Ordinal))
            siblings.Add(Place(body, body[at..]));
        var diagnostics = OrderedByPlace(Analyze(Program(body))).ToList();
        Assert.All(diagnostics, diagnostic => Assert.Equal(DiagnosticCodes.DistinctAliasMixing, diagnostic.Code));
        Assert.Equal(siblings, diagnostics.Select(diagnostic => (diagnostic.Location.Line, diagnostic.Location.Column)));
    }

    /// <summary>A <c>let</c> over a bare construction that holds a refused one is judged as it was:
    /// its own fields agree on an instance, so a call reads it (TRULIC2146) beside the refusals of
    /// the inner construction.</summary>
    [Fact]
    public void ALetOverABareConstructionThatHoldsARefusedOne_KeepsItsInstance()
    {
        const string body = "let q = Tri { A: Quad { A: o, B: o, C: 1, D: 2 }, B: Quad { A: o, B: o, C: r, D: r }, "
            + "C: Quad { A: o, B: u, C: \"x\", D: f } }; return Gt(q);";
        Assert.Equal("2093 2115 2146", string.Join(" ", Analyze(Program(body)).Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));
    }

    private static List<Diagnostic> AsAnnotated(string body, string annotation)
    {
        var line = Program("").Count(c => c == '\n');
        var bodyColumn = Program("").Split('\n')[line - 1].Length - 1;
        var at = body.IndexOf("@T", StringComparison.Ordinal);
        var inserted = bodyColumn + at;
        return OrderedByPlace(Analyze(Program(body.Replace("@T", annotation, StringComparison.Ordinal))))
            .Select(diagnostic => diagnostic.Location.Line != line || diagnostic.Location.Column <= inserted ? diagnostic : diagnostic with
            {
                Location = diagnostic.Location with { Column = diagnostic.Location.Column - annotation.Length },
            })
            .ToList();
    }

    /// <summary>The line and column of <paramref name="text"/> in the body of F.</summary>
    private static (int Line, int Column) Place(string body, string text)
    {
        var line = Program("").Count(c => c == '\n');
        var bodyColumn = Program("").Split('\n')[line - 1].Length - 1;
        return (line, bodyColumn + body.IndexOf(text, StringComparison.Ordinal));
    }

    private static string Plain(string body) => body.Replace("@T", "", StringComparison.Ordinal);

    private static string Program(string body) =>
        Header + $"private pure F(o: OrderId, u: UserId, r: RoomId, f: FloorId, n: Integer, b: Boolean): Integer {{ {body} }}\n";

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static IEnumerable<Diagnostic> OrderedByPlace(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics.OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column).ThenBy(d => d.Code, StringComparer.Ordinal);
}
