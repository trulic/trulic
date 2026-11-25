using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A sibling pair inside a field of a generic construction (an inner construction's repeated
/// evidence, or an inferred list merge) is TRULIC2093 at the pair (§3.3.1). The instance the
/// outer construction infers from another field, or a fold's accumulator infers from its seed,
/// is no target, so the pair is refused in either field order. The class property holds: read by
/// a typed slot or left unread, the binding has the same single diagnostic for the pair, and an
/// outer construction whose instance the refused field cannot pin adds no TRULIC2157 of its own.
/// A target written at the merge is a target: the controls are accepted.
/// </summary>
public class NestedConstructionEvidenceTests
{
    private const string Header = "type UserId: Integer\ntype OrderId: Integer\n"
        + "shape Pair<T> { A: T, B: T }\nshape Box<T> { V: T }\nunion Two<T> {\n Both(X: T, Y: T)\n None2\n}\n"
        + "union One<T> {\n Has(V: T)\n Nada\n}\n";

    /// <summary>A form: its value with the refused pair first and, where it has two fields,
    /// with the clean field first; the marker that ends at the pair's later leaf; the slot a
    /// reader gives the value; and whether an open builder adds its own TRULIC2157 unread.</summary>
    private sealed record Form(string DirtyFirst, string? CleanFirst, string Second, string Slot, bool OpenWhenUnread = false);

    private static Form FormOf(string name) => name switch
    {
        "shape-in-shape" => new("Pair { A: Pair { A: u, B: o }, B: Pair { A: 1, B: 1 } }",
            "Pair { A: Pair { A: 1, B: 1 }, B: Pair { A: u, B: o } }", "B: o", "Pair<Pair<Integer>>"),
        "variant-in-variant" => new("Two.Both { X: Two.Both { X: u, Y: o }, Y: Two.Both { X: 1, Y: 1 } }",
            "Two.Both { X: Two.Both { X: 1, Y: 1 }, Y: Two.Both { X: u, Y: o } }", "Y: o", "Two<Two<Integer>>"),
        "shape-in-variant" => new("Two.Both { X: Pair { A: u, B: o }, Y: Pair { A: 1, B: 1 } }",
            "Two.Both { X: Pair { A: 1, B: 1 }, Y: Pair { A: u, B: o } }", "B: o", "Two<Pair<Integer>>"),
        "variant-in-shape" => new("Pair { A: Two.Both { X: u, Y: o }, B: Two.Both { X: 1, Y: 1 } }",
            "Pair { A: Two.Both { X: 1, Y: 1 }, B: Two.Both { X: u, Y: o } }", "Y: o", "Pair<Two<Integer>>"),
        // The clean field holds the alias itself, so the peer instance is the alias's: the inner pair
        // first lands at `UserId` there, and that slot refusal stands aside for the evidence's one
        // TRULIC2093. The reader reads the alias instance, so nothing else differs.
        "shape-in-shape-aliased" => new("Pair { A: Pair { A: u, B: o }, B: Pair { A: u, B: u } }",
            "Pair { A: Pair { A: u, B: u }, B: Pair { A: u, B: o } }", "B: o", "Pair<Pair<UserId>>"),
        "variant-in-variant-aliased" => new("Two.Both { X: Two.Both { X: u, Y: o }, Y: Two.Both { X: u, Y: u } }",
            "Two.Both { X: Two.Both { X: u, Y: u }, Y: Two.Both { X: u, Y: o } }", "Y: o", "Two<Two<UserId>>"),
        // A positional generic variant in a field: its argument at a type parameter has no written
        // slot either, though its variant is known only when the call is typed.
        "positional-in-shape" => new("Pair { A: One.Has(Pair { A: u, B: o }), B: One.Has(Pair { A: 1, B: 1 }) }",
            "Pair { A: One.Has(Pair { A: 1, B: 1 }), B: One.Has(Pair { A: u, B: o }) }", "B: o", "Pair<One<Pair<Integer>>>"),
        "positional-in-variant" => new("Two.Both { X: One.Has(Pair { A: u, B: o }), Y: One.Has(Pair { A: 1, B: 1 }) }",
            "Two.Both { X: One.Has(Pair { A: 1, B: 1 }), Y: One.Has(Pair { A: u, B: o }) }", "B: o", "Two<One<Pair<Integer>>>"),
        "positional-list" => new("Pair { A: One.Has([u, o]), B: One.Has([1]) }", "Pair { A: One.Has([1]), B: One.Has([u, o]) }",
            ", o", "Pair<One<List<Integer>>>"),
        "positional-branch" => new("Pair { A: One.Has(if (c) { u } else { o }), B: One.Has(1) }",
            "Pair { A: One.Has(1), B: One.Has(if (c) { u } else { o }) }", "else { o", "Pair<One<Integer>>"),
        "positional-fold-step" => new("[1].fold(One.Has(1), acc => x => One.Has(if (c) { u } else { o }))", null, "else { o", "One<Integer>"),
        "box-wrapped" => new("Pair { A: Box { V: Pair { A: u, B: o } }, B: Box { V: Pair { A: 1, B: 1 } } }",
            "Pair { A: Box { V: Pair { A: 1, B: 1 } }, B: Box { V: Pair { A: u, B: o } } }", "B: o", "Pair<Box<Pair<Integer>>>"),
        "box-single" => new("Box { V: Pair { A: u, B: o } }", null, "B: o", "Box<Pair<Integer>>"),
        "list-in-variant" => new("Two.Both { X: [u, o], Y: [1] }", "Two.Both { X: [1], Y: [u, o] }", ", o", "Two<List<Integer>>"),
        "list-in-shape" => new("Pair { A: [u, o], B: [1] }", "Pair { A: [1], B: [u, o] }", ", o", "Pair<List<Integer>>"),
        "box-list" => new("Box { V: [u, o] }", null, ", o", "Box<List<Integer>>"),
        "some-wrapper" => new("Some(Two.Both { X: Pair { A: u, B: o }, Y: Pair { A: 1, B: 1 } })",
            "Some(Two.Both { X: Pair { A: 1, B: 1 }, Y: Pair { A: u, B: o } })", "B: o", "Option<Two<Pair<Integer>>>"),
        "list-wrapper" => new("[Pair { A: Pair { A: u, B: o }, B: Pair { A: 1, B: 1 } }]",
            "[Pair { A: Pair { A: 1, B: 1 }, B: Pair { A: u, B: o } }]", "B: o", "List<Pair<Pair<Integer>>>"),
        "builder-item" => new("[].add(Pair { A: Pair { A: u, B: o }, B: Pair { A: 1, B: 1 } })",
            "[].add(Pair { A: Pair { A: 1, B: 1 }, B: Pair { A: u, B: o } })", "B: o", "List<Pair<Pair<Integer>>>", OpenWhenUnread: true),
        "fold-step" => new("[1].fold(Pair { A: 1, B: 1 }, acc => x => Pair { A: u, B: o })", null, "B: o", "Pair<Integer>"),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static readonly string[] Forms = ["shape-in-shape", "variant-in-variant", "shape-in-variant", "variant-in-shape",
        "shape-in-shape-aliased", "variant-in-variant-aliased",
        "positional-in-shape", "positional-in-variant", "positional-list", "positional-branch", "positional-fold-step",
        "box-wrapped", "box-single", "list-in-variant", "list-in-shape", "box-list", "some-wrapper", "list-wrapper",
        "builder-item", "fold-step"];

    public static IEnumerable<object[]> Cells() =>
        from form in Forms
        from cleanFirst in FormOf(form).CleanFirst is null ? new[] { false } : new[] { false, true }
        from reader in new[] { "return", "argument", "annotated-let" }
        select new object[] { form, cleanFirst, reader };

    [Fact]
    public void Population() => Assert.Equal((16 * 2 + 4) * 3, Cells().Count());

    private static string Source(Form form, bool cleanFirst, string reader, bool written)
    {
        var value = cleanFirst ? form.CleanFirst! : form.DirtyFirst;
        var (returns, read) = reader switch
        {
            "return" => (form.Slot, "return x;"),
            "annotated-let" => (form.Slot, $"let n: {form.Slot} = x; return n;"),
            "argument" => ("Integer", "return Take(x);"),
            _ => ("Integer", "return 1;"),
        };
        return "module Probe\n" + Header
            + $"private pure Take(v: {form.Slot}): Integer {{ return 1; }}\n"
            + $"private pure F(c: Boolean, u: UserId, o: OrderId): {returns}\n"
            + $"{{ let x{(written ? ": " + form.Slot : "")} = {value}; {read} }}";
    }

    private static Diagnostic Refusal(Form form, string source)
    {
        var at = source.LastIndexOf(form.Second, StringComparison.Ordinal) + form.Second.Length - 1;
        return new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "sibling aliases `UserId` and `OrderId` have no common type; widen each source with a base-annotated `let` before joining them",
            DiagnosticSeverity.Error, new(source[..at].Count(c => c == '\n') + 1, at - source.LastIndexOf('\n', at)));
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void ANestedSiblingPair_IsOneRefusalReadOrUnread(string form, bool cleanFirst, string reader)
    {
        var f = FormOf(form);
        var read = Source(f, cleanFirst, reader, written: false);
        Assert.Equal([Refusal(f, read)], SemanticAnalyzer.Analyze([TrulicParser.Parse(read)]).Diagnostics);

        var unread = Source(f, cleanFirst, "none", written: false);
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(unread)]).Diagnostics;
        if (!f.OpenWhenUnread)
        {
            Assert.Equal([Refusal(f, unread)], diagnostics);
            return;
        }
        // An unread `[]` has no element of its own to infer: that is its TRULIC2157, beside the pair's one refusal.
        Assert.Equal([Refusal(f, unread)], diagnostics.Where(d => d.Code == DiagnosticCodes.DistinctAliasMixing));
        Assert.All(diagnostics.Where(d => d.Code != DiagnosticCodes.DistinctAliasMixing),
            d => Assert.Equal(DiagnosticCodes.TypeNotInferred, d.Code));
    }

    // A sibling list literal in a generic field is TRULIC2121 even under a written instance, on main
    // as here (the list check takes a type-parameter field for no target), so the list forms have no
    // written control.
    public static IEnumerable<object[]> WrittenCells() =>
        // An aliased form written at its alias instance refuses the sibling at that slot (TRULIC2147).
        from form in Forms.Where(form => form is not ("list-in-variant" or "list-in-shape" or "box-list" or "positional-list"
            or "shape-in-shape-aliased" or "variant-in-variant-aliased"))
        from cleanFirst in FormOf(form).CleanFirst is null ? new[] { false } : new[] { false, true }
        select new object[] { form, cleanFirst };

    /// <summary>The target written on the <c>let</c>: each leaf lands at its slot.</summary>
    [Theory]
    [MemberData(nameof(WrittenCells))]
    public void TheSameValueWithTheTargetWrittenOnTheLet_IsAccepted(string form, bool cleanFirst)
    {
        var source = Source(FormOf(form), cleanFirst, "return", written: true);
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    /// <summary>A fieldless case of a generic union beside a field whose pair is refused: the
    /// instance that field would pin is unknown because of the pair, so the case adds no
    /// TRULIC2157 of its own, and the pair keeps its one diagnostic, read or unread.</summary>
    private static Form FieldlessOf(string name) => name switch
    {
        "none2" => new("Pair { A: Two.None2, B: Two.Both { X: u, Y: o } }", null, "Y: o", "Pair<Two<Integer>>"),
        "nada-pair" => new("Pair { A: One.Nada, B: One.Has(Pair { A: u, B: o }) }", null, "B: o", "Pair<One<Pair<Integer>>>"),
        "nada-branch" => new("Pair { A: One.Nada, B: One.Has(if (c) { u } else { o }) }", null, "else { o", "Pair<One<Integer>>"),
        "nada-nested" => new("Pair { A: One.Nada, B: One.Has(One.Has(Pair { A: u, B: o })) }", null, "B: o",
            "Pair<One<One<Pair<Integer>>>>"),
        "none2-in-variant" => new("Two.Both { X: Two.None2, Y: Two.Both { X: u, Y: o } }", null, "Y: o", "Two<Two<Integer>>"),
        // The same in a list or map element join.
        "list-nada" => new("[One.Nada, One.Has(Pair { A: u, B: o })]", null, "B: o", "List<One<Pair<Integer>>>"),
        "list-nada-reverse" => new("[One.Has(Pair { A: u, B: o }), One.Nada]", null, "B: o", "List<One<Pair<Integer>>>"),
        "list-nada-branch" => new("[One.Nada, One.Has(if (c) { u } else { o })]", null, "else { o", "List<One<Integer>>"),
        "map-nada" => new("Map { \"a\": One.Nada, \"b\": One.Has(Pair { A: u, B: o }) }", null, "B: o", "Map<String, One<Pair<Integer>>>"),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    public static IEnumerable<object[]> FieldlessCells() =>
        from row in new[] { "none2", "nada-pair", "nada-branch", "nada-nested", "none2-in-variant",
            "list-nada", "list-nada-reverse", "list-nada-branch", "map-nada" }
        from reader in new[] { "return", "annotated-let", "none" }
        select new object[] { row, reader };

    [Theory]
    [MemberData(nameof(FieldlessCells))]
    public void AFieldlessCaseBesideARefusedPeer_AddsNoDiagnosticOfItsOwn(string row, string reader)
    {
        var f = FieldlessOf(row);
        var source = Source(f, cleanFirst: false, reader, written: false);
        Assert.Equal([Refusal(f, source)], SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    /// <summary>The #1241 path: nested evidence that decides nothing takes the reader's instance.</summary>
    [Fact]
    public void NestedOpenEvidence_TakesTheReadersInstance()
    {
        var source = "module Probe\n" + Header
            + "private pure F(): Pair<Box<List<Integer>>>\n{ let p = Pair { A: Box { V: [] }, B: Box { V: [] } }; return p; }";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }
}
