using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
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
        + "shape Tri<T> { A: T, B: T, C: T }\nprivate pure Gt(q: Tri<Quad<OrderId, RoomId>>): Integer { return 1; }\n"
        + "shape LQ<K, V> { A: List<K>, B: List<K>, C: V, D: V }\nprivate pure Glq1(q: LQ<OrderId, RoomId>): Integer { return 1; }\n"
        + "private pure Gu(e: List<UserId>): Integer { return 1; }\nprivate pure Go2(e: List<OrderId>): Integer { return 1; }\n"
        + "private pure Gli(q: List<OrderId>): Integer { return 1; }\nprivate pure Go(q: Option<Quad<OrderId, RoomId>>): Integer { return 1; }\n\n"
        + "private pure Gbs(q: List<Box<String>>): Integer { return 1; }\n";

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
        // A later `let` the syntax gives no type reads the name's instance through a callback.
        { "let q@T = [W { X: Box { V: n } }]; let k = q.map(w => w.X); return k.fold(1, acc => x => acc + x.V);", ": List<W<Box<Integer>>>", "" },
        { "let q@T = [W { X: [Box { V: n }] }]; let k = q.map(w => w.X); return k.fold(1, acc => l => acc + l.fold(0, a => x => a + x.V));", ": List<W<List<Box<Integer>>>>", "" },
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

    /// <summary>Each value that holds a generic construction with an instance (§3.15.3 holder),
    /// read by each use: <c>@T</c> goes on <c>q</c>, and <c>{0}</c> in a use stands for the name.</summary>
    private static readonly (string Prefix, string Value)[] ListHolders =
    [
        ("", "[Box { V: n }]"),
        ("", "if (b) { [Box { V: n }] } else { [] }"),
        ("", "if (b) { [] } else { [Box { V: n }] }"),
        ("let p = [Box { V: n }]; ", "if (b) { p } else { [] }"),
        ("", "match n { 1 => [Box { V: n }], _ => [] }"),
        ("let p = [Box { V: n }]; ", "match n { 1 => p, _ => [] }"),
        ("", "[Box { V: n }].add(Box { V: 2 })"),
        ("let p = [Box { V: n }]; ", "p"),
        ("", "Mk(n).add(Box { V: n })"),
    ];

    private static readonly string[] ListUses =
    [
        "return q.map(x => x.V).Length;",
        "return q.fold(0, acc => x => acc + x.V);",
        "return match q.get(0) { Some(x) => x.V, None => 0 };",
        "return q.add(Box { V: n }).map(x => x.V).Length;",
        "let z = [q, [Box { V: 2 }]]; return z.map(l => l.map(x => x.V).Length).Length;",
        "let z = if (b) { q } else { [Box { V: 2 }] }; return z.fold(0, acc => x => acc + x.V);",
    ];

    private static readonly (string Prefix, string Value)[] OptionHolders =
    [
        ("", "Some(Box { V: n })"),
        ("", "if (b) { Some(Box { V: n }) } else { None }"),
        ("", "match n { 1 => Some(Box { V: n }), _ => None }"),
        ("let p = Some(Box { V: n }); ", "if (b) { p } else { None }"),
        ("let p = [Box { V: n }]; ", "p.get(0)"),
    ];

    private static readonly string[] OptionUses =
    [
        "return match q { Some(x) => x.V, None => 0 };",
        "let z = [q, Some(Box { V: 2 })]; return z.Length;",
        "return if (q == Some(Box { V: 1 })) { 1 } else { 2 };",
        "let z = [q].map(o => match o { Some(x) => x.V, None => 0 }); return z.Length;",
    ];

    public static TheoryData<string, string> HolderUses()
    {
        var data = new TheoryData<string, string>();
        foreach (var (prefix, value) in ListHolders)
            foreach (var use in ListUses)
                data.Add($"{prefix}let q@T = {value}; {use}", Boxes);
        foreach (var (prefix, value) in OptionHolders)
            foreach (var use in OptionUses)
                data.Add($"{prefix}let q@T = {value}; {use}", ": Option<Box<Integer>>");
        return data;
    }

    /// <summary>Every holder of a generic construction crossed with every use of its name: the
    /// program is its annotated program, and the annotated program has no diagnostic.</summary>
    [Theory]
    [MemberData(nameof(HolderUses))]
    public void EachHolderAndEachUse_GivesItsAnnotatedProgram(string body, string annotation)
    {
        var annotated = AsAnnotated(body, annotation);
        Assert.Empty(annotated);
        Assert.Equal(annotated, OrderedByPlace(Analyze(Program(Plain(body)))));
    }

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
        Assert.Equal(11, generic.Count);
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
    [InlineData("let q = Opt2.Nil; let z = [q, Opt2.Has(n)]; return 1;", "Opt2.Nil")]
    [InlineData("let q = [Opt2.Nil]; return q.map(x => 1).fold(0, acc => y => acc + y);", "Opt2.Nil")]
    [InlineData("let q = Some(Opt2.Nil); return match q { Some(x) => 1, None => 0 };", "Opt2.Nil")]
    [InlineData("let q = W { X: [Opt2.Nil] }; return 1;", "W { X: [Opt2.Nil] }")]
    [InlineData("let q = W { X: Some(Opt2.Nil) }; return 1;", "W { X: Some(Opt2.Nil) }")]
    [InlineData("let q = Opt2.Has([Opt2.Nil]); return 1;", "Opt2.Nil")]
    [InlineData("let q = Opt2.Has(Some(Opt2.Nil)); return 1;", "Opt2.Nil")]
    [InlineData("let q = Some(W { X: [Opt2.Nil] }); return 1;", "W { X: [Opt2.Nil] }")]
    [InlineData("let q = W { X: [Opt2.Nil] }; return q.X.Length;", "W { X: [Opt2.Nil] }")]
    [InlineData("let q = W { X: [Opt2.Nil] }; let k = q.X; return k.Length;", "W { X: [Opt2.Nil] }")]
    [InlineData("let q = W { X: [Opt2.Nil] }; return q.X.map(x => 1).Length;", "W { X: [Opt2.Nil] }")]
    [InlineData("let e = Opt2.Nil; let q = W { X: e }; return 1;", "Opt2.Nil")]
    [InlineData("let e = [Opt2.Nil]; let q = W { X: e }; return 1;", "Opt2.Nil")]
    [InlineData("let e = [Opt2.Nil]; return [W { X: e }].Length;", "Opt2.Nil")]
    [InlineData("let e = Opt2.Nil; let q = W { X: [W { X: e }] }; return 1;", "Opt2.Nil")]
    [InlineData("let e = Opt2.Nil; let q = W { X: Some(W { X: e }) }; return 1;", "Opt2.Nil")]
    [InlineData("let e = Opt2.Nil; let q = W { X: W { X: e } }; return 1;", "Opt2.Nil")]
    [InlineData("let e = [Opt2.Nil]; let q = W { X: W { X: e } }; return 1;", "Opt2.Nil")]
    [InlineData("let e = Opt2.Nil; let q = P { X: W { X: e }, Y: 1 }; return 1;", "Opt2.Nil")]
    [InlineData("let e = Opt2.Nil; let q = Tri { A: W { X: e }, B: W { X: e }, C: W { X: e } }; return 1;", "Opt2.Nil")]
    [InlineData("let e = Opt2.Nil; let q = Duo.Both { A: e, B: e, C: 1, D: 1 }; return 1;", "Opt2.Nil")]
    [InlineData("let e = [Opt2.Nil]; let q = Duo.Both { A: e, B: e, C: 1, D: 1 }; return 1;", "Opt2.Nil")]
    [InlineData("let e = Opt2.Nil; let q = Opt2.Has { V: W { X: e } }; return 1;", "Opt2.Nil")]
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

    /// <summary>A list that holds a value with a type argument nothing pins keeps its type
    /// (<c>List&lt;Opt2&gt;</c>), so a use of its name gives what it gives on main beside the
    /// value's TRULIC2157: <c>add</c> judges the item (TRULIC2132) and <c>filter(…).Length</c> keeps
    /// its hint (TRULIC6008) (§3.15.3).</summary>
    [Theory]
    [InlineData("let q = [Opt2.Nil]; let z = q.add(Opt2.Has(n)); return 1;", "2132 2157")]
    [InlineData("let q = [Opt2.Nil]; return q.filter(x => true).Length;", "2157 6008")]
    public void AListThatHoldsAValueWithAHole_KeepsItsType(string body, string codes) =>
        Assert.Equal(codes, string.Join(" ", Analyze(Program(body)).Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));

    /// <summary>A map whose values have no common type is itself the value with an open type
    /// argument, not a holder of one: a <c>let</c> over it has no type, so a read through a
    /// <c>let</c> over its name adds nothing to the map's TRULIC2157 (§3.15.3).</summary>
    [Fact]
    public void ALetOverAMapWhoseValuesDisagree_HasNoType()
    {
        const string body = "let m = Map { \"a\": [Quad { A: o, B: o, C: r, D: r }], \"b\": [Quad { A: o, B: o, C: f, D: f }] }; let c = m; return Gml(c);";
        var diagnostic = Assert.Single(Analyze(Program(body)
            + "private pure Gml(q: Map<String, List<Quad<OrderId, RoomId>>>): Integer { return 1; }\n"));
        Assert.Equal(DiagnosticCodes.TypeNotInferred, diagnostic.Code);
        Assert.Equal(Place(body, "Map {"), (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    /// <summary>A map keeps the type its parts have alone for a later use (§3.3.1), so a
    /// <c>let</c> over a map, or over a list, branch or map of maps, that holds a construction
    /// refused for a sibling pair keeps that type: a member it does not declare is refused.</summary>
    [Theory]
    [InlineData("let m = Map { \"a\": [Quad { A: o, B: u, C: r, D: r }] }; let z = m.Nope; return 1;")]
    [InlineData("let m = Map { \"a\": [Quad { A: o, B: u, C: r, D: r }], \"b\": [Quad { A: o, B: u, C: f, D: f }] }; let z = m.Nope; return 1;")]
    [InlineData("let m = Map { \"a\": [Quad { A: o, B: u, C: r, D: r }] }; let k = m.Keys; let z = k.Nope; return 1;")]
    [InlineData("let m = if (b) { Map { \"a\": [Quad { A: o, B: u, C: r, D: r }] } } else { Map { \"a\": [Quad { A: o, B: u, C: f, D: f }] } }; let z = m.Nope; return 1;")]
    [InlineData("let m = [Map { \"a\": [Quad { A: o, B: u, C: r, D: r }] }, Map { \"a\": [Quad { A: o, B: u, C: f, D: f }] }]; let z = m.Nope; return 1;")]
    [InlineData("let m = Map { \"x\": Map { \"a\": [Quad { A: o, B: u, C: r, D: r }] }, \"y\": Map { \"a\": [Quad { A: o, B: u, C: f, D: f }] } }; let z = m.Nope; return 1;")]
    public void ALetOverAMapOfRefusedParts_KeepsItsLaterUseType(string body)
    {
        var diagnostics = Analyze(Program(body));
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.UndeclaredMember && diagnostic.Message.Contains("'Nope'"));
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.DistinctAliasMixing);
    }

    /// <summary>A <c>let</c> over a list, an option or a branch of lists that holds a construction
    /// refused for a sibling pair has no type, but its holder is known (§3.15.3): a member the
    /// holder does not declare is refused beside the TRULIC2093, as on a map.</summary>
    [Theory]
    [InlineData("let m = [[Quad { A: o, B: u, C: r, D: r }]]; let z = m.Nope; return 1;")]
    [InlineData("let m = [[Quad { A: o, B: u, C: r, D: r }], [Quad { A: o, B: u, C: f, D: f }]]; let z = m.Nope; return 1;")]
    [InlineData("let m = if (b) { [Quad { A: o, B: u, C: r, D: r }] } else { [Quad { A: o, B: o, C: r, D: r }] }; let z = m.Nope; return 1;")]
    [InlineData("let m = if (b) { [Quad { A: o, B: u, C: r, D: r }] } else { [Quad { A: o, B: u, C: f, D: f }] }; let z = m.Nope; return 1;")]
    [InlineData("let m = match n { 1 => [Quad { A: o, B: u, C: r, D: r }], _ => [] }; let z = m.Nope; return 1;")]
    [InlineData("let m = Some(Quad { A: o, B: u, C: r, D: r }); let z = m.Nope; return 1;")]
    public void ALetOverAListOfRefusedParts_RefusesAMemberItsHolderDoesNotDeclare(string body)
    {
        var diagnostics = Analyze(Program(body));
        Assert.Single(diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.UndeclaredMember && diagnostic.Message.Contains("'Nope'"));
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.DistinctAliasMixing);
    }

    /// <summary>A member that the holder of such a <c>let</c> declares reports nothing more, nor
    /// does one read off an item of it, whose holder the value does not name.</summary>
    [Theory]
    [InlineData("let m = [[Quad { A: o, B: u, C: r, D: r }]]; let z = m.Length; return 1;")]
    [InlineData("let m = if (b) { [Quad { A: o, B: u, C: r, D: r }] } else { [Quad { A: o, B: o, C: r, D: r }] }; let z = m.Length; return 1;")]
    [InlineData("let m = [[Quad { A: o, B: u, C: r, D: r }]]; let z = m.map(x => 1); return 1;")]
    [InlineData("let m = [[Quad { A: o, B: u, C: r, D: r }]]; let z = m.get(0); return 1;")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let x = q[0]; let y = x.A; return 1;")]
    [InlineData("let m = if (b) { [Quad { A: o, B: u, C: r, D: r }] } else { [Quad { A: o, B: o, C: r, D: r }] }; let x = m[0]; let y = x.A; return 1;")]
    public void ALetOverAListOfRefusedParts_ReadsAMemberItsHolderDeclares(string body)
    {
        var diagnostics = Analyze(Program(body));
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, Assert.Single(diagnostics).Code);
    }

    /// <summary>A construction's parameter that only a field over a name with no type gives
    /// evidence for follows from that name's hole; one the name does not reach keeps its own
    /// TRULIC2157 (§3.15.3).</summary>
    [Theory]
    [InlineData("let e = Opt2.Nil; let q = P { X: e, Y: [] }; return 1;", "Opt2.Nil", "P { X: e, Y: [] }", "cannot infer `B` of `P`")]
    [InlineData("let e = [Opt2.Nil]; let q = P { X: e, Y: None }; return 1;", "Opt2.Nil", "P { X: e, Y: None }", "cannot infer `B` of `P`")]
    [InlineData("let e = [Opt2.Nil]; let q = P { X: e, Y: Some([]) }; return 1;", "Opt2.Nil", "P { X: e, Y: Some([]) }", "cannot infer `B` of `P`")]
    [InlineData("let e = Opt2.Nil; let q = Duo.Both { A: e, B: e, C: [], D: [] }; return 1;", "Opt2.Nil", "Duo.Both {", "cannot infer `V` of `Duo`")]
    public void AParameterTheNameDoesNotReach_KeepsItsHole(string body, string hole, string construction, string message)
    {
        var diagnostics = Analyze(Program(body));
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, diagnostic => Assert.Equal(DiagnosticCodes.TypeNotInferred, diagnostic.Code));
        Assert.Contains(diagnostics, diagnostic => (diagnostic.Location.Line, diagnostic.Location.Column) == Place(body, hole));
        var unpinned = Assert.Single(diagnostics, diagnostic => (diagnostic.Location.Line, diagnostic.Location.Column) == Place(body, construction));
        Assert.StartsWith(message, unpinned.Message);
    }

    /// <summary>A name with no type keeps the partial type its value gives (§3.15.3): a member
    /// that type does not declare is a mistake of its own, beside the value's TRULIC2157.</summary>
    [Theory]
    [InlineData("let q = Opt2.Nil; return q.Zz;", "Zz", "Opt2.Nil")]
    [InlineData("let q = W { X: Opt2.Nil }; return q.Zz;", "Zz", "W { X: Opt2.Nil }")]
    [InlineData("let q = [Opt2.Nil]; return q.Lenght;", "Lenght", "Opt2.Nil")]
    [InlineData("let q = [Opt2.Nil]; let p = q; return p.Zz;", "Zz", "Opt2.Nil")]
    [InlineData("let q = W { X: [Opt2.Nil] }; let k = q.X; return k.Zz;", "Zz", "W { X: [Opt2.Nil] }")]
    public void AMemberThePartialTypeDoesNotDeclare_IsReported(string body, string member, string hole)
    {
        var diagnostics = Analyze(Program(body));
        Assert.Equal(2, diagnostics.Count);
        var undeclared = Assert.Single(diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Contains($"'{member}'", undeclared.Message);
        var unpinned = Assert.Single(diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.TypeNotInferred);
        Assert.Equal(Place(body, hole), (unpinned.Location.Line, unpinned.Location.Column));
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
    [InlineData("let q = if (b) { [Quad { A: o, B: u, C: r, D: r }] } else { [Quad { A: o, B: o, C: r, D: r }] }; let z = [q, [Quad { A: o, B: o, C: f, D: f }]]; return 1;")]
    [InlineData("let q = match n { 1 => [Quad { A: o, B: u, C: r, D: r }], _ => [] }; let z = [q, [Quad { A: o, B: o, C: f, D: f }]]; return 1;")]
    [InlineData("let q = W { X: [Quad { A: o, B: u, C: r, D: r }] }; let z = [q, W { X: [Quad { A: o, B: o, C: f, D: f }] }]; return 1;")]
    [InlineData("let q = W { X: Quad { A: o, B: u, C: r, D: r } }; let z = [q, W { X: Quad { A: o, B: o, C: f, D: f } }]; return 1;")]
    [InlineData("let q = Some(Quad { A: o, B: u, C: r, D: r }); return match q { Some(x) => 1, None => 0 };")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; return q.map(x => 1).Length;")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; return match q.get(0) { Some(x) => 1, None => 0 };")]
    // A member read through a callback or a binder over the name reports nothing, as `q.A` over a bare one.
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let k = q.map(x => x.A); return 1;")]
    [InlineData("let q = W { X: [Quad { A: o, B: u, C: r, D: r }] }; let k = q.X.map(x => x.A); return 1;")]
    [InlineData("let q = Some(Quad { A: o, B: u, C: r, D: r }); let k = match q { Some(x) => x.A, None => o }; return 1;")]
    [InlineData("let q = Quad { A: o, B: u, C: r, D: r }; let k = q.A; return 1;")]
    // A slot that reads the name gives it no type the pass does not give its value.
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let z = [q, [Quad { A: o, B: o, C: f, D: f }]]; return Gl(q);")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let y = Gl(q); let z = [q, [Quad { A: o, B: o, C: f, D: f }]]; return y;")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let c = q; let z = [q, [Quad { A: o, B: o, C: f, D: f }]]; return Gl(c);")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let c = q; let z = [c, [Quad { A: o, B: o, C: f, D: f }]]; return Gl(c);")]
    [InlineData("let q = if (b) { [Quad { A: o, B: u, C: r, D: r }] } else { [] }; let c = q; let z = [c, [Quad { A: o, B: o, C: f, D: f }]]; return Gl(c);")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let z = [q, [Quad { A: o, B: o, C: f, D: f }]]; return [1].map(k => Gl(q)).Length;")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; if (b) { let z = [q, [Quad { A: o, B: o, C: f, D: f }]]; return 1; } return Gl(q);")]
    [InlineData("let e = []; let q = [Quad { A: o, B: u, C: r, D: r }]; let x = Gli(e); let z = [q, [Quad { A: o, B: o, C: f, D: f }]]; return Gl(q) + x;")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; return q.map(x => x.A).Length + Gl(q);")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let k = q.get(0); let c = match k { Some(x) => x.A, None => o }; return 1;")]
    [InlineData("let q = Some(if (b) { Quad { A: o, B: u, C: r, D: r } } else { Quad { A: o, B: u, C: f, D: f } }); return Gl(q);")]
    public void ALetOverARefusedConstruction_HasNoType(string body)
    {
        var siblings = new List<(int Line, int Column)>();
        for (var at = body.IndexOf("B: u, C:", StringComparison.Ordinal); at >= 0; at = body.IndexOf("B: u, C:", at + 1, StringComparison.Ordinal))
            siblings.Add(Place(body, body[(at + 3)..]));
        var diagnostics = OrderedByPlace(Analyze(Program(body))).ToList();
        Assert.All(diagnostics, diagnostic => Assert.Equal(DiagnosticCodes.DistinctAliasMixing, diagnostic.Code));
        Assert.Equal(siblings, diagnostics.Select(diagnostic => (diagnostic.Location.Line, diagnostic.Location.Column)));
    }

    /// <summary>A <c>let</c> over a refused construction that a slot reads keeps a type: a bare
    /// construction the instance its own fields agree on, a value the refused item is added to the
    /// one its receiver gives, and a branch read through another <c>let</c> its own join; the slot
    /// judges it (TRULIC2146) beside the refusals of the construction (§3.3.1), also through a
    /// <c>let</c> over its name, and a member a binder over it reads is judged by that type.</summary>
    [Theory]
    [InlineData("let q = Tri { A: Quad { A: o, B: o, C: 1, D: 2 }, B: Quad { A: o, B: o, C: r, D: r }, C: Quad { A: o, B: u, C: \"x\", D: f } }; return Gt(q);", "2093 2115 2146")]
    [InlineData("let q = [Quad { A: o, B: o, C: 1, D: 1 }].add(Quad { A: o, B: u, C: \"a\", D: \"b\" }); return Gl(q);", "2093 2115 2115 2146")]
    [InlineData("let q = [Quad { A: o, B: o, C: 1, D: 1 }].add(Quad { A: o, B: u, C: \"a\", D: \"b\" }); let bad = match q.get(0) { Some(x) => x.Nope, None => 0 }; return Gl(q);", "2093 2115 2115 2123 2146")]
    [InlineData("let q = [Quad { A: o, B: o, C: 1, D: 1 }].add(Quad { A: o, B: u, C: \"a\", D: \"b\" }); let c = q; return Gl(c);", "2093 2115 2115 2146")]
    [InlineData("let q = if (b) { [Quad { A: o, B: u, C: r, D: r }] } else { [Quad { A: o, B: u, C: f, D: f }] }; let bad = match q.get(0) { Some(x) => x.Nope, None => 0 }; let z = q; return Gl(z);", "2093 2093 2146")]
    [InlineData("let q = if (b) { [Quad { A: o, B: u, C: r, D: r }] } else { [Quad { A: o, B: u, C: f, D: f }] }; let bad = q.map(x => x.Nope); let z = q; return Gl(z);", "2093 2093 2146")]
    [InlineData("let q = Tri { A: Quad { A: o, B: o, C: 1, D: 2 }, B: Quad { A: o, B: o, C: r, D: r }, C: Quad { A: o, B: u, C: \"x\", D: f } }; let bad = match Some(q) { Some(x) => x.Nope, None => 0 }; return Gt(q);", "2093 2115 2123 2146")]
    [InlineData("let q = Tri { A: Quad { A: o, B: o, C: 1, D: 2 }, B: Quad { A: o, B: o, C: r, D: r }, C: Quad { A: o, B: u, C: \"x\", D: f } }; let c = q; return Gt(c);", "2093 2115 2146")]
    [InlineData("let q = Tri { A: Quad { A: o, B: o, C: 1, D: 2 }, B: Quad { A: o, B: o, C: r, D: r }, C: Quad { A: o, B: u, C: \"x\", D: f } }; let c = q; let d = c; return Gt(d);", "2093 2115 2146")]
    [InlineData("let q = [Quad { A: o, B: o, C: 1, D: 1 }].add(Quad { A: o, B: u, C: \"a\", D: \"b\" }); let c = q; let d = c; return Gl(d);", "2093 2115 2115 2146")]
    [InlineData("let q = if (b) { [Quad { A: o, B: u, C: r, D: r }] } else { [Quad { A: o, B: u, C: f, D: f }] }; let z = q; return Gl(z);", "2093 2093 2146")]
    [InlineData("let a1 = []; let z = Go2(a1); let e = []; let x = Gu(e); let c = e; let q = LQ { A: a1, B: c, C: 1, D: \"s\" }; return Glq1(q) + x + z;", "2093 2115")]
    public void ALetOverARefusedConstructionThatASlotReads_KeepsAType(string body, string codes) =>
        Assert.Equal(codes, string.Join(" ", Analyze(Program(body)).Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));

    /// <summary>A value of one instance of a generic union converts to no other instance of it, as
    /// one of a generic shape does not: a typed <c>let</c> at a slot or beside <c>==</c> of another
    /// instance is <c>TRULIC2146</c>, where the host would refuse the program, and so are two
    /// branches that give two instances (§3.3.1).</summary>
    [Theory]
    [InlineData("let e: Opt2<Boolean> = Opt2.Has(true); let k: Opt2<UserId> = e; return 1;", "2146")]
    [InlineData("let e: Opt2<OrderId> = Opt2.Has(o); let k: Opt2<UserId> = e; return 1;", "2146")]
    [InlineData("let e: Opt2<OrderId> = Opt2.Has(o); return if (e == Opt2<UserId>.Has(u)) { 1 } else { 2 };", "2146")]
    [InlineData("let e: Opt2<OrderId> = Opt2.Has(o); let k: Opt2<UserId> = Opt2.Nil; let w = if (b) { e } else { k }; return 1;", "2146")]
    [InlineData("let e: Duo<OrderId, RoomId> = Duo.Both { A: o, B: o, C: r, D: r }; let k: Duo<UserId, RoomId> = e; return 1;", "2146")]
    [InlineData("let e: Opt2<UserId> = Opt2.Has(u); let k: Opt2<UserId> = e; return 1;", "")]
    [InlineData("let e: Opt2<Integer> = Opt2.Has(n); let k: Opt2<Integer> = e; return 1;", "")]
    public void AValueOfAGenericUnion_FillsNoOtherInstance(string body, string codes) =>
        Assert.Equal(codes, string.Join(" ", Analyze(Program(body)).Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));

    /// <summary>A <c>let</c> with no type keeps what does not depend on its open type argument:
    /// <c>q.Length</c> is an <c>Integer</c>, a value built from it has its own type, and a branch
    /// over the name whose results do not read it has theirs. Their own errors stay, as on the
    /// base or in the program with the type written; a use the open argument reaches reports
    /// nothing more (§3.15.3, §3.3.1).</summary>
    [Theory]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let s: String = q.Length; return 1;", "2093 2115")]
    [InlineData("let q = [Opt2.Nil]; let s: String = q.Length; return 1;", "2115 2157")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; return q.Length + \"s\";", "2093 2106")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; return [q.Length].map(x => x + \"s\").Length;", "2093 2106")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; return [q.Length].map(x => x.V).Length;", "2093 2123")]
    [InlineData("let q = Some(Quad { A: o, B: u, C: r, D: r }); let k = match q { Some(x) => Box { V: 1 }, None => Box { V: 0 } }; return Gbs([k]);", "2093 2146")]
    [InlineData("let q = [Opt2.Nil]; let k = [Box { V: q.Length }]; return k.Length;", "2157")]
    [InlineData("let q = [Opt2.Nil]; let k = [Box { V: q.Length }]; return Gbs(k);", "2146 2157")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let k = [Box { V: q.Length }]; return Gbs(k);", "2093 2146")]
    [InlineData("let q = [Quad { A: o, B: u, C: r, D: r }]; let k = [Box { V: q.Length }]; let z = k.add(Box { V: \"s\" }); return 1;", "2093 2115")]
    public void AReadTheOpenArgumentDoesNotReach_KeepsItsType(string body, string codes) =>
        Assert.Equal(codes, string.Join(" ", Analyze(Program(body)).Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));

    /// <summary>Bodies whose later <c>let</c>s, callbacks, binders, branches and blocks read a
    /// retyped <c>let</c>: each builds, as its annotated program does.</summary>
    public static TheoryData<string> LaterReads => new()
    {
        "let q = [Box { V: n }]; let a = q; let c = a; let d = [c, a]; return d.fold(0, acc => l => acc + l.fold(0, acc => x => acc + x.V));",
        "let q = [Box { V: n }]; let f = [n].map(y => q.map(x => x.V)); return f.fold(0, acc => l => acc + l.fold(0, a => z => a + z));",
        "let q = [Box { V: n }]; return if (q.any(x => x.V > 100)) { 0 } else { 1 };",
        "let q = [Box { V: n }]; if (q.fold(0, acc => x => acc + x.V) > 100) { return 0; } return 1;",
        "let q = [Box { V: n }]; if (b) { let r = [Box { V: n }]; return r.fold(0, acc => x => acc + x.V) + q.fold(0, acc => x => acc + x.V); } return q.fold(0, acc => x => acc + x.V);",
        "let q = [Box { V: n }]; let k = 1; return [1].map(y => q.fold(0, acc => x => acc + x.V)).fold(0, acc => x => acc + x);",
        "let q = [Box { V: n }]; let k = q.map(x => x); return k.fold(0, acc => x => acc + x.V);",
        "let q = [Box { V: n }]; let w = q.filter(x => x.V > 0); return w.fold(0, acc => x => acc + x.V);",
        "let q = [Box { V: n }]; let w = q.get(0); return match w { Some(x) => x.V, None => 0 };",
        "let q = [Box { V: n }]; let w = if (b) { q } else { q }; return w.fold(0, acc => x => acc + x.V);",
        "let q = [Box { V: n }]; let k = [q]; return k.fold(0, acc => l => acc + l.fold(0, acc => x => acc + x.V));",
        "let q = [Box { V: n }]; let w = Some(q); return match w { Some(l) => l.fold(0, acc => x => acc + x.V), None => 0 };",
        "let q = [Box { V: n }]; let w = W { X: q }; return w.X.fold(0, acc => x => acc + x.V);",
        "let q = [Box { V: n }]; return match b { true => q.fold(0, acc => x => acc + x.V), false => 0 };",
        "let q = Some(Box { V: n }); let k = 0; return match q { Some(x) => x.V + k, None => k };",
        "let q = [Box { V: n }]; if (b) { if (n > 0) { let k = q; return k.fold(0, acc => x => acc + x.V); } } return 0;",
        "let q = [Box { V: n }]; let r = [Box { V: \"s\" }]; if (b) { let q = r; return q.map(x => x.V.Length).Length + 2; } return q.fold(0, acc => x => acc + x.V);",
        "let q = [Box { V: n }]; return table (b) { (true) => q.fold(0, acc => x => acc + x.V), (false) => 0 };",
        "let q = [Box { V: n }]; let k = q.fold(Box { V: 1 }, acc => x => Box { V: acc.V + x.V }); return k.V;",
        "let q = [Box { V: n }]; let k = q[0]; let c = [k]; return c.fold(1, acc => x => acc + x.V);",
        "let q = [Box { V: n }]; let k = q.map(x => W { X: x }); let m = [k, [W { X: Box { V: 0 } }]]; return m.fold(1, acc => l => acc + l.fold(0, a => w => a + w.X.V));",
        "let q = Some(Box { V: n }); let k = match q { Some(x) => x, None => Box { V: 0 } }; return if (b) { k.V + 1 } else { 0 };",
        "let q = [W { X: Box { V: n } }]; let k = q[0].X; let c = [k, Box { V: 0 }]; return c.fold(1, acc => x => acc + x.V);",
        "let q = [W { X: Box { V: n } }]; let k = q.map(w => w.X); return k.fold(1, acc => x => acc + x.V);",
        "let q = [W { X: [Box { V: n }] }]; let k = q.map(w => w.X); return k.fold(1, acc => l => acc + l.fold(0, a => x => a + x.V));",
        "let q = Some(W { X: Box { V: n } }); let k = match q { Some(w) => w.X, None => Box { V: 0 } }; return k.V + 1;",
        "let q = [Box { V: n }]; let k = q.map(x => x.V); let m = [k, [1]]; return m.fold(1, acc => l => acc + l.Length) + 1;",
        "let k: Box<Integer> = Box { V: n }; let c = [k, Box { V: 0 }]; return c.fold(1, acc => x => acc + x.V);",
        "let q = [W { X: Box { V: n } }]; let k: Box<Integer> = q[0].X; let c = [k, Box { V: 0 }]; return c.fold(1, acc => x => acc + x.V);",
        "let q = [W { X: Box { V: n } }]; let k = q[0].X; let c = [Box { V: 0 }, k]; return c.fold(1, acc => x => acc + x.V);",
        "let q = [Box { V: n }]; let k = q[0].V; return k + 1;",
        "let q = [Box { V: n }]; let k = q[0].V; let c = [Box { V: k }]; return c.fold(1, acc => x => acc + x.V);",
        "let q = [Box { V: n }]; if (b) { let k = q[0]; return k.V + 1; } return 0;",
        "let q = [Box { V: n }]; let k = q.map(x => W { X: x }); return k.fold(1, acc => w => acc + w.X.V);",
        "let q = [W { X: [Box { V: n }] }]; let k = q[0].X; return k.fold(1, acc => x => acc + x.V);",
        "let q = [W { X: Box { V: n } }]; let k = q[0].X; return k.V + 1;",
        "let q = W { X: Box { V: n } }; let k = q.X; return k.V + 1;",
        "let q = [W { X: Box { V: n } }]; return q[0].X.V + 1;",
        "let q = [W { X: Box { V: n } }]; let k = q.map(w => w.X.V); return k.fold(1, acc => x => acc + x);",
        "let q = [Box { V: n }]; return q[0].V;",
        "let q = [Box { V: n }]; let w: List<Box<Integer>> = q; return w.fold(0, acc => x => acc + x.V) + 0 * q.fold(0, acc => x => acc + x.V);",
        "let q = [Box { V: n }]; let w = q.fold(0, acc => x => acc + x.V); return w;",
        "let e = []; let q = [Box { V: n }]; let z = e.add(1); return q.fold(0, acc => x => acc + x.V) + z.Length - 1;",
        "let q = [Box { V: n }]; if (b) { let q = [Box { V: \"abc\" }]; return q.fold(0, acc => x => acc + x.V.Length); } return q.fold(0, acc => x => acc + x.V);",
        "let q = [Box { V: n }]; let r = [Box { V: n }]; return q.fold(0, acc => x => acc + x.V) + r.fold(0, acc => x => acc + x.V);",
    };

    [Theory]
    [MemberData(nameof(LaterReads))]
    public void ALaterReadOfARetypedLet_Builds(string body) => Assert.Empty(Analyze(Program(body)));

    public static TheoryData<string> AuditedBodies()
    {
        var data = new TheoryData<string>();
        foreach (var row in Instances.Concat(Unchanged)) data.Add(Plain((string)row[0]));
        foreach (var row in HolderUses()) data.Add(Plain((string)row[0]));
        foreach (var body in LaterReads) data.Add(body);
        return data;
    }

    /// <summary>The typing pass collects again only the sites a retyped <c>let</c> changes: every
    /// scope type a site gives a name its node reads (and a callback's parameter or an arm's
    /// binders at its body) is the one a full collection with the final <c>let</c> types gives.</summary>
    [Theory]
    [MemberData(nameof(AuditedBodies))]
    public void TheSitesOfRetypedLets_AreTheSitesOfAFullCollection(string body)
    {
        var audit = new Typer.SiteAudit();
        Typer.Audit = audit;
        try { Analyze(Program(body)); }
        finally { Typer.Audit = null; }
        Assert.Empty(audit.Differences);
    }

    /// <summary>Two hundred <c>let</c>s, each with a use after it, collect about as many sites
    /// again as one collection of the body holds, where collecting the body again for each
    /// <c>let</c> collects two hundred times as many.</summary>
    [Fact]
    public void ManyRetypedLets_CollectEachSiteAboutOnce()
    {
        var body = string.Concat(Enumerable.Range(1, 200).Select(i =>
            $"let q{i} = [Box {{ V: n }}]; let a{i} = q{i}.map(x => x.V).fold(0, acc => y => acc + y); "))
            + "return " + string.Join(" + ", Enumerable.Range(1, 200).Select(i => $"a{i}")) + ";";
        var audit = new Typer.SiteAudit();
        Typer.Audit = audit;
        try { Assert.Empty(Analyze(Program(body))); }
        finally { Typer.Audit = null; }
        Assert.InRange(audit.Collected, 1, 4 * audit.Sites);
    }

    /// <summary>Retyping a <c>let</c> marks only the later statements that mention its name, so
    /// lets that no statement reads mark nothing, where scanning every later statement for each
    /// visits a number of nodes that grows with the square of their count.</summary>
    [Fact]
    public void IndependentRetypedLets_MarkNoStatement()
    {
        var body = string.Concat(Enumerable.Range(1, 200).Select(i => $"let q{i} = [Box {{ V: n }}]; ")) + "return 1;";
        var audit = new Typer.SiteAudit();
        Typer.Audit = audit;
        try { Assert.Empty(Analyze(Program(body))); }
        finally { Typer.Audit = null; }
        Assert.InRange(audit.Visits, 0, audit.Sites);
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
