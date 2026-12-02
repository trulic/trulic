using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// An unannotated <c>let</c> whose uses give it sibling types, or that a generic construction
/// holds, is judged as if the type its uses give it were written on it (§3.15.3, §3.3.1, #1473):
/// the program gives the diagnostics of its annotated program, at the same places, with the same
/// codes and messages, whatever the number of binding rounds.
/// </summary>
public class ReadTypedLetEvidenceTests
{
    private const string Header = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\ntype RoomId: Integer\ntype FloorId: Integer\n"
        + "shape LQ<K, V> { A: List<K>, B: List<K>, C: V, D: V }\nshape OQ<K, V> { A: Option<K>, B: Option<K>, C: V, D: V }\n"
        + "shape P2<T, S> { A: T, B: T, C: List<S> }\nunion DL<K, V> { Both(A: List<K>, B: List<K>, C: V, D: V) }\n"
        + "private pure Glq(q: P2<LQ<OrderId, RoomId>, Integer>): Integer { return 1; }\n"
        + "private pure Glql(q: List<LQ<OrderId, RoomId>>): Integer { return 1; }\n"
        + "private pure Glq1(q: LQ<OrderId, RoomId>): Integer { return 1; }\n"
        + "private pure Goq(q: OQ<OrderId, RoomId>): Integer { return 1; }\n"
        + "private pure Gu(e: List<UserId>): Integer { return 1; }\nprivate pure Guo(e: Option<UserId>): Integer { return 1; }\n"
        + "private pure Gli(e: List<OrderId>): Integer { return 1; }\nprivate pure Gb(e: List<Boolean>): Integer { return 1; }\n"
        + "private pure Gio(e: List<Integer>): Integer { return 1; }\n"
        + "shape Quad<K, V> { A: K, B: K, C: V, D: V }\nprivate pure H(q: P2<Quad<OrderId, RoomId>, Integer>): Integer { return 1; }\n"
        + "private pure Gl(q: List<Quad<OrderId, RoomId>>): Integer { return 1; }\nshape Pair<T> { A: T, B: T }\n"
        + "shape Tri<T> { A: T, B: T, C: List<T> }\nshape TO<T> { A: T, B: T, C: Option<T> }\n"
        + "private pure Guo2(e: Option<OrderId>): Integer { return 1; }\nunion UO<K> { Two(A: Option<K>, B: Option<K>, C: List<K>) }\n"
        + "private pure Go2(e: List<OrderId>): Integer { return 1; }\nprivate pure Gr(e: List<RoomId>): Integer { return 1; }\n"
        + "shape W<T> { X: T }\n";

    private const string Users = ": List<UserId>";

    private const string Orders = ": List<OrderId>";

    private const string Rooms = ": List<RoomId>";

    private const string P2Body = "let x = Gu(e); let q = P2 { A: LQ { A: [o], B: [o], C: 1, D: 2 }, "
        + "B: LQ { A: [o], B: e, C: 1, D: \"s\" }, C: [] };";

    /// <summary>Each row is a function body whose <c>@T</c> marks where the annotation goes, the
    /// annotation, and the codes its annotated program gives.</summary>
    public static TheoryData<string, string, string> Late => new()
    {
        // The TRULIC2093 is not lost beside a TRULIC2115, for the pinned `let` as later or first evidence.
        { "let e@T = []; let x = Gu(e); let q = LQ { A: [o], B: e, C: 1, D: \"s\" }; return x;", Users, "2093 2115" },
        { "let e@T = []; let x = Gu(e); let q = LQ { A: e, B: [o], C: 1, D: \"s\" }; return x;", Users, "2093 2115" },
        { "let e@T = None; let x = Guo(e); let q = OQ { A: Some(o), B: e, C: 1, D: \"s\" }; return x;", ": Option<UserId>", "2093 2115" },
        { "let e@T = []; let x = Gu(e); let q = DL.Both { A: [o], B: e, C: 1, D: \"s\" }; return x;", Users, "2093 2115" },
        { "let e@T = []; let x = Gu(e); let q = OQ { A: Some([o]), B: Some(e), C: 1, D: \"s\" }; return x;", Users, "2093 2115" },
        // A read of the construction is not refused, and no field is judged at its slot.
        { "let e@T = []; let x = Gu(e); let q = LQ { A: [o], B: e, C: 1, D: \"s\" }; return Glq1(q) + x;", Users, "2093 2115" },
        { "let e@T = []; let x = Gu(e); let q = LQ { A: [o], B: e, C: \"a\", D: \"b\" }; return Glq1(q) + x;", Users, "2093" },
        { "let e@T = []; let x = Gu(e); let q = LQ { A: [o], B: e, C: f, D: f }; return Glq1(q) + x;", Users, "2093" },
        { "let e@T = None; let x = Guo(e); let q = OQ { A: Some(o), B: e, C: 1, D: \"s\" }; return Goq(q) + x;", ": Option<UserId>", "2093 2115" },
        // A field of a generic construction.
        { "let e@T = []; " + P2Body + " return Glq(q) + x;", Users, "2093 2115" },
        { "let e@T = []; " + P2Body.Replace("C: [] }", "C: [1] }", StringComparison.Ordinal) + " return x;", Users, "2093 2115" },
        // A result of a list: the control's join refusal and the TRULIC2093, or the read's slot refusals.
        { "let e@T = []; let x = Gu(e); let q = [LQ { A: [o], B: [o], C: r, D: r }, LQ { A: [o], B: e, C: f, D: f }]; return x;", Users, "2093 2121" },
        { "let e@T = []; let x = Gu(e); let q = [LQ { A: [o], B: [o], C: r, D: r }, LQ { A: [o], B: e, C: f, D: f }]; return Glql(q) + x;", Users, "2093 2147 2147" },
        // The message names the aliases in evidence order.
        { "let e@T = []; let x = Gu(e); let q = LQ { A: [o], B: e, C: 1, D: 2 }; return x;", Users, "2093" },
        { "let e@T = []; let x = Gu(e); let q = LQ { A: [o], B: e, C: \"x\", D: f }; return x;", Users, "2093 2115" },
        // No sibling refusal: the read's type keeps the base diagnostics.
        { "let e@T = []; let x = Gli(e); let q = LQ { A: [o], B: e, C: 1, D: \"s\" }; return x;", ": List<OrderId>", "2115" },
    };

    [Theory]
    [MemberData(nameof(Late))]
    public void AConstructionRefusedWithTheReadsType_GivesItsAnnotatedProgram(string body, string annotation, string codes)
    {
        var annotated = AsAnnotated(body, ("@T", annotation));
        Assert.Equal(codes, string.Join(" ", annotated.Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));
        Assert.Equal(annotated, OrderedByPlace(Analyze(Program(Plain(body)))));
    }

    /// <summary>Where the other evidence is also a <c>let</c> that a read types, the construction
    /// is refused only once both are pinned; it is judged as the program with both types written
    /// (<c>@T</c> and <c>@O</c>), in either order of the lets and of the fields.</summary>
    [Theory]
    [InlineData("let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); let q = LQ { A: a1, B: e, C: 1, D: \"s\" }; return Glq1(q) + x + z;", "2093 2115")]
    [InlineData("let e@T = []; let x = Gu(e); let a1@O = []; let z = Gli(a1); let q = LQ { A: e, B: a1, C: 1, D: \"s\" }; return Glq1(q) + x + z;", "2093 2115")]
    [InlineData("let a1@O = []; let a2 = a1; let z = Gli(a2); let e@T = []; let x = Gu(e); let q = LQ { A: a1, B: e, C: 1, D: \"s\" }; return Glq1(q) + x + z;", "2093 2115")]
    [InlineData("let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); let q = LQ { A: a1, B: e, C: \"a\", D: \"b\" }; return Glq1(q) + x + z;", "2093")]
    [InlineData("let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); let q = P2 { A: LQ { A: [o], B: [o], C: 1, D: 2 }, "
        + "B: LQ { A: a1, B: e, C: 1, D: \"s\" }, C: [] }; return Glq(q) + x + z;", "2093 2115")]
    // A result of a read list, in either order of the elements: the read's slot refusals at the later element.
    [InlineData("let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); "
        + "let q = [LQ { A: [o], B: [o], C: r, D: r }, LQ { A: a1, B: e, C: f, D: f }]; return Glql(q) + x + z;", "2093 2147 2147")]
    [InlineData("let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); "
        + "let q = [LQ { A: a1, B: e, C: f, D: f }, LQ { A: [o], B: [o], C: r, D: r }]; return Glql(q) + x + z;", "2093 2147 2147")]
    // A `let` held in a branch or a `Some` that a field holds, beside the other `let`.
    [InlineData("let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); let q = LQ { A: a1, B: if (b) { e } else { e }, C: 1, D: 2 }; return x + z;", "2093")]
    [InlineData("let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); let q = LQ { A: a1, B: match n { 1 => e, _ => e }, C: 1, D: 2 }; return x + z;", "2093")]
    [InlineData("let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); let q = LQ { A: a1, B: if (b) { e } else { e }, C: 1, D: \"s\" }; return x + z;", "2093 2115")]
    [InlineData("let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); let q = LQ { A: a1, B: if (b) { e } else { e }, C: 1, D: \"s\" }; return Glq1(q) + x + z;", "2093 2115")]
    [InlineData("let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); let q = OQ { A: Some(a1), B: Some(e), C: 1, D: 2 }; return x + z;", "2093")]
    [InlineData("let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); let q = LQ { A: if (b) { a1 } else { a1 }, B: e, C: 1, D: 2 }; return x + z;", "2093")]
    public void AConstructionRefusedOnlyOnceTwoLetsArePinned_GivesItsAnnotatedProgram(string body, string codes) =>
        AssertAnnotatedProgram(body, codes);

    /// <summary>A <c>let</c> that a read pins, held in a <c>Some</c> or a branch result that a
    /// field holds, gives the construction the instance of the program with its type written
    /// (<c>@O</c>), whichever field comes first and with no sibling pair.</summary>
    [Theory]
    [InlineData("let a1@O = []; let z = Gli(a1); let q = OQ { A: Some(a1), B: Some([o]), C: 1, D: 2 }; return z;", "")]
    [InlineData("let a1@O = []; let z = Gli(a1); let q = OQ { A: Some(a1), B: None, C: 1, D: 2 }; return z;", "")]
    [InlineData("let a1@O = []; let z = Gli(a1); let q = LQ { A: if (b) { a1 } else { a1 }, B: [o], C: 1, D: 2 }; return z;", "")]
    [InlineData("let a1@O = []; let z = Gli(a1); let q = LQ { A: if (b) { a1 } else { a1 }, B: [o], C: 1, D: 2 }; return Glq1(q) + z;", "2146")]
    public void ALetAReadPinsInAHolderOfAField_GivesTheInstanceOfItsAnnotatedProgram(string body, string codes) =>
        AssertAnnotatedProgram(body, codes);

    /// <summary>A construction that only a later round can infer, once a read has pinned its
    /// <c>let</c>s, is not typed by a reader of its own <c>let</c> first: with no sibling pair, it
    /// gives the program with the types written (<c>@T</c> and <c>@O</c>).</summary>
    [Theory]
    [InlineData("let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gb(e); let q = LQ { A: a1, B: e, C: 1, D: \"s\" }; return Glq1(q) + x + z;", "2115 2115 2146")]
    public void AConstructionInferredOnlyOnceItsLetsArePinned_GivesItsAnnotatedProgram(string body, string codes)
    {
        var annotated = AsAnnotated(body, ("@T", ": List<Boolean>"), ("@O", Orders));
        Assert.Equal(codes, string.Join(" ", annotated.Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));
        Assert.Equal(annotated, OrderedByPlace(Analyze(Program(Plain(body)))));
    }

    /// <summary>A <c>let</c> read inside the construction that gives it no evidence at a sibling
    /// type parameter (in a call argument, or in a list at another parameter) is not typed as
    /// written: it keeps the refusals of the slots its own construction's peers give, as in the
    /// program with the two evidence <c>let</c>s annotated (<c>@T</c> and <c>@O</c>).</summary>
    [Theory]
    [InlineData("let q = P2 { A: Quad { A: o, B: o, C: r, D: r }, B: Quad { A: o, B: u, C: f, D: f }, C: [] }; let y = H(q); "
        + "let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); let w = P2 { A: a1, B: e, C: [H(q)] }; return z + x;", "2093 2093 2147 2147")]
    [InlineData("let q = P2 { A: Quad { A: o, B: o, C: r, D: r }, B: Quad { A: o, B: u, C: f, D: f }, C: [] }; let y = H(q); "
        + "let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); let w = P2 { A: a1, B: e, C: [q] }; return y + z + x;", "2093 2093 2147 2147")]
    [InlineData("let q = [Quad { A: o, B: o, C: r, D: r }, Quad { A: o, B: o, C: 1, D: 2 }, Quad { A: o, B: u, C: \"x\", D: f }]; let y = Gl(q); "
        + "let a1@O = []; let z = Gli(a1); let e@T = []; let x = Gu(e); let w = P2 { A: a1, B: e, C: [q] }; return y + z + x;", "2093 2093 2115 2121")]
    public void ALetThatGivesTheRefusedConstructionNoEvidence_KeepsItsOwnRefusals(string body, string codes) =>
        AssertAnnotatedProgram(body, codes);

    /// <summary>With no <c>let</c> in the holder, a field whose join is the parameter itself still
    /// leaves the construction unpinned, as before (TRULIC2157 at the construction).</summary>
    [Fact]
    public void ABaseJoinInAParameterField_StillLeavesTheConstructionUnpinned()
    {
        var diagnostics = Analyze(Program("let q = Pair { A: if (b) { o } else { n }, B: n }; return 1;"));
        Assert.Equal([DiagnosticCodes.TypeNotInferred], diagnostics.Select(diagnostic => diagnostic.Code));
    }

    /// <summary>Only the field that holds the untyped <c>let</c> gives up its evidence: a base
    /// join or a leading <c>None</c> in another field still leaves its parameter unpinned, read
    /// or unread, as on the base and in the program with the <c>let</c>'s type written
    /// (<c>@T</c>).</summary>
    [Theory]
    [InlineData("let e@T = []; let y = Gio(e); let x = Tri { A: if (b) { o } else { n }, B: n, C: if (b) { e } else { e } }; return y;", ": List<Integer>", "2157")]
    [InlineData("let e = []; let x = Tri { A: if (b) { o } else { n }, B: n, C: if (b) { e } else { e } }; return 1;", "", "2121")]
    [InlineData("let e@T = []; let y = Gio(e); let q = OQ { A: None, B: Some(o), C: if (b) { e } else { e }, D: [1] }; return y;", ": List<Integer>", "2157")]
    [InlineData("let e@T = None; let y = Guo2(e); let x = TO { A: if (b) { o } else { n }, B: n, C: if (b) { e } else { e } }; return y;", ": Option<OrderId>", "2157")]
    [InlineData("let e@T = []; let y = Gio(e); let x = Tri { A: if (b) { o } else { n }, B: n, C: [e] }; return y;", ": List<Integer>", "2157")]
    public void AFieldThatHoldsNoUntypedLet_KeepsTheFirstEvidenceRule(string body, string annotation, string codes)
    {
        var annotated = AsAnnotated(body, ("@T", annotation));
        Assert.Equal(codes, string.Join(" ", annotated.Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));
        Assert.Equal(annotated, OrderedByPlace(Analyze(Program(Plain(body)))));
    }

    /// <summary>A late brace variant is typed again from nothing on the restart, its list slots
    /// too: a <c>[]</c> field keeps the TRULIC2157 of the program with the type written
    /// (<c>@T</c>), as the variant with no late <c>let</c> gives it.</summary>
    [Theory]
    [InlineData("let e@T = None; let x = Guo(e); let q = UO.Two { A: Some(o), B: e, C: [] }; return x;", ": Option<UserId>", "2093 2157")]
    [InlineData("let a1@T = None; let z = Guo2(a1); let q = UO.Two { A: a1, B: Some(u), C: [] }; return z;", ": Option<OrderId>", "2093 2157")]
    [InlineData("let e = []; let x = Gu(e); let q = LQ { A: [o], B: e, C: 1, D: 2 }; let w = UO.Two { A: Some(o), B: Some(u), C: [] }; return x;", "", "2093 2093 2157")]
    public void ALateBraceVariant_KeepsTheEmptyListRefusalOfItsAnnotatedProgram(string body, string annotation, string codes)
    {
        var annotated = AsAnnotated(body, ("@T", annotation));
        Assert.Equal(codes, string.Join(" ", annotated.Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));
        Assert.Equal(annotated, OrderedByPlace(Analyze(Program(Plain(body)))));
    }

    private static void AssertAnnotatedProgram(string body, string codes)
    {
        var annotated = AsAnnotated(body, ("@T", Users), ("@O", Orders));
        Assert.Equal(codes, string.Join(" ", annotated.Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));
        Assert.Equal(annotated, OrderedByPlace(Analyze(Program(Plain(body)))));
    }

    /// <summary>A read whose type forms a sibling pair with no slot that a construction's peers
    /// give types nothing as written: the peers' own pair is refused at the later peer, as with
    /// no read (<c>@@</c> marks the place).</summary>
    [Theory]
    [InlineData("let e = []; let x = Gio(e); let q = LQ { A: [o], B: e, C: 1, D: 2 }; let q2 = LQ { A: [u], B: @@e, C: 1, D: 2 }; return x + 1;", "OrderId", "UserId")]
    [InlineData("let e = []; let x = Gb(e); let q = LQ { A: [o], B: e, C: 1, D: 2 }; let q2 = LQ { A: [u], B: @@e, C: 1, D: 2 }; return x;", "OrderId", "UserId")]
    [InlineData("let e = []; let x = Gb(e); let q2 = LQ { A: [u], B: e, C: 1, D: 2 }; let q = LQ { A: [o], B: @@e, C: 1, D: 2 }; return x;", "UserId", "OrderId")]
    public void AReadThatPairsWithNoPeerSlot_TypesNothingAsWritten(string body, string first, string second)
    {
        var marked = Program(body);
        var at = marked.IndexOf("@@", StringComparison.Ordinal);
        var expected = new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            $"sibling aliases `{first}` and `{second}` have no common type; widen each source with a base-annotated `let` before joining them",
            DiagnosticSeverity.Error, new SourceLocation(marked[..at].Count(c => c == '\n') + 1, at - marked.LastIndexOf('\n', at)));
        Assert.Equal([expected], Analyze(marked.Replace("@@", "", StringComparison.Ordinal)));
    }

    /// <summary>More binding rounds before the construction (a chain that a later read types) or
    /// after it (the read through another <c>let</c>) change nothing: the program gives what the
    /// form with no such rounds gives, and what its annotated program gives.</summary>
    [Theory]
    [InlineData("let a = []; let c = a; let e@T = []; " + P2Body + " return Glq(q) + x + Gli(c);")]
    [InlineData("let e@T = []; " + P2Body + " let q2 = q; return Glq(q2) + x;")]
    public void TheJudgementOfALateRefusal_DoesNotDependOnTheRounds(string body)
    {
        var late = OrderedByPlace(Analyze(Program(Plain(body)))).ToList();
        Assert.Equal(AsAnnotated(body, ("@T", Users)), late);
        var once = Analyze(Program("let e = []; " + P2Body + " return Glq(q) + x;"));
        Assert.Equal(Unplaced(once), Unplaced(late));
    }

    /// <summary>Each row is a function body whose <c>@T</c> and <c>@O</c> mark the annotations, the
    /// type that each one writes, and the codes of the annotated program. A written slot types a
    /// shared <c>let</c> before a peer does, wherever each stands; among uses of one kind, the first
    /// in source order does; the uses of every <c>let</c> of a chain count as uses of its first
    /// value (§3.15.3).</summary>
    public static TheoryData<string, string, string, string> Shared => new()
    {
        // A read types the `let` wherever it stands.
        { "let e@T = []; let q = LQ { A: [o], B: e, C: 1, D: \"s\" }; return Gu(e);", Users, "", "2093 2115" },
        { "let e@T = []; let q = LQ { A: [o], B: e, C: 1, D: \"s\" }; return Glq1(q) + Gu(e);", Users, "", "2093 2115" },
        { "let e@T = []; let q = P2 { A: LQ { A: [o], B: [o], C: r, D: r }, B: LQ { A: [o], B: e, C: 1, D: \"s\" }, C: [] }; return Glq(q) + Gu(e);", Users, "", "2093 2115" },
        { "let e@T = []; let q = [LQ { A: [o], B: [o], C: 1, D: 2 }, LQ { A: [o], B: e, C: f, D: f }]; return Gu(e);", Users, "", "2093 2121" },
        { "let e@T = []; let q = [LQ { A: [o], B: [o], C: 1, D: 2 }, LQ { A: [o], B: e, C: f, D: f }]; return Glql(q) + Gu(e);", Users, "", "2093" },
        { "let e@T = None; let q = OQ { A: Some(o), B: e, C: 1, D: \"s\" }; return Guo(e);", ": Option<UserId>", "", "2093 2115" },
        // The order of the fields of one construction does not matter.
        { "let e@T = []; let q = LQ { A: [o], B: e, C: Gu(e), D: 2 }; return 1;", Users, "", "2093" },
        { "let e@T = []; let q = LQ { C: Gu(e), D: 2, A: [o], B: e }; return 1;", Users, "", "2093" },
        // An `add` item and an `==` operand are peers.
        { "let e@T = []; let x = Gu(e); let q = LQ { A: [o], B: e.add(o), C: 1, D: 2 }; return x;", Users, "", "2147" },
        { "let e@T = []; let q = LQ { A: [o], B: e.add(o), C: 1, D: 2 }; return Gu(e);", Users, "", "2147" },
        { "let e@T = []; let x = Gu(e); let l = e.add(o); return x;", Users, "", "2147" },
        { "let e@T = []; let l = e.add(o); let x = Gu(e); return x;", Users, "", "2147" },
        { "let e@T = []; let x = Gu(e); return if (e == [o]) { x } else { 2 };", Users, "", "2093" },
        // A `let` that only peers type: the first peer in source order types it.
        { "let g@T = []; let q0 = LQ { A: [u], B: g, C: 1, D: 2 }; let h@O = []; let q1 = LQ { A: [o], B: h, C: 1, D: 2 }; "
            + "let q = LQ { A: h, B: g, C: 1, D: \"s\" }; return Glq1(q);", Users, Orders, "2093 2115" },
        { "let g@T = []; let q0 = LQ { A: [u], B: g, C: 1, D: 2 }; let q = LQ { A: [o], B: g, C: 1, D: \"s\" }; return 1;", Users, "", "2093 2115" },
        { "let g@T = []; let q0 = LQ { A: [u], B: g, C: 1, D: 2 }; let q = LQ { A: [o], B: g, C: 1, D: \"s\" }; return Glq1(q);", Users, "", "2093 2115" },
        { "let g@T = []; let q0 = LQ { A: [u], B: g, C: 1, D: 2 }; let w = [LQ { A: [o], B: g, C: 1, D: 2 }, LQ { A: [o], B: [o], C: r, D: r }]; return 1;", Users, "", "2093 2121" },
        { "let g@T = []; let q0 = LQ { A: [u], B: g, C: 1, D: 2 }; let w = LQ { A: [o], B: g, C: 1, D: 2 }; return 1;", Users, "", "2093" },
        { "let g@T = []; let q0 = LQ { A: [u], B: g, C: 1, D: 2 }; let w = [LQ { A: [o], B: g, C: r, D: r }, LQ { A: [o], B: [o], C: r, D: r }]; return 1;", Users, "", "2093" },
        { "let e@O = []; let q = LQ { A: [o], B: e, C: 1, D: 2 }; let p = LQ { A: [u], B: e, C: 1, D: 2 }; return 1;", "", Orders, "2093" },
        { "let g@T = []; let q0 = LQ { A: [u], B: g, C: 1, D: 2 }; let a1@O = []; let z = Go2(a1); let q = LQ { A: a1, B: g, C: 1, D: 2 }; return z;", Users, Orders, "2093" },
        // Every later use that disagrees is reported.
        { "let e@T = []; let x = Gu(e); let q = LQ { A: [o], B: e, C: 1, D: 2 }; let y = Gr(e); return x + y;", Users, "", "2093 2093" },
        { "let e@T = []; let x = Gu(e); let y = Go2(e); return x + y;", Users, "", "2093" },
        { "let e@O = []; let y = Go2(e); let x = Gu(e); return x + y;", "", Orders, "2093" },
        // A chain is one `let`.
        { "let a@T = []; let e = a; let x = Gu(e); let q = LQ { A: [o], B: a, C: 1, D: \"s\" }; return x;", Users, "", "2093 2115" },
        { "let e@T = []; let x = Gu(e); let a = e; let q = LQ { A: [o], B: a, C: 1, D: 2 }; return x;", Users, "", "2093" },
        { "let a1@O = []; let z = Go2(a1); let e@T = []; let x = Gu(e); let c = e; let q = LQ { A: a1, B: c, C: 1, D: \"s\" }; return Glq1(q) + x + z;", Users, Orders, "2093 2115" },
        { "let e@T = []; let x = Gu(e); let c = e; let q = LQ { A: [o], B: c, C: 1, D: \"s\" }; return Glq1(q) + x;", Users, "", "2093 2115" },
        { "let a@T = []; let e = a; let q = LQ { A: [o], B: a, C: 1, D: \"s\" }; return Gu(e);", Users, "", "2093 2115" },
        { "let a@T = []; let e = a; let x = Gu(e); let y = Go2(a); return x + y;", Users, "", "2093" },
        // The first peer in source order types the `let`, also where only a later round gives it a type.
        { "let g0 = []; let a0 = LQ { A: [u], B: g0, C: 1, D: 2 }; let g1@T = []; let a1 = LQ { A: g0, B: g1, C: 1, D: 2 }; "
            + "let c1 = LQ { A: [o], B: g1, C: 1, D: 2 }; return 1;", Users, "", "2093" },
        { "let g0 = []; let x0 = Gu(g0); let g1@T = []; let a1 = LQ { A: g0, B: g1, C: 1, D: 2 }; let c1 = LQ { A: [o], B: g1, C: 1, D: 2 }; return x0;", Users, "", "2093" },
        { "let a1 = []; let z = Go2(a1); let e@O = []; let q = LQ { A: a1, B: e, C: 1, D: \"s\" }; let p = LQ { A: [u], B: e, C: 1, D: 2 }; return z;", "", Orders, "2093 2115" },
        { "let g0 = []; let y0 = g0.add(u); let g1@T = []; let c = if (g1 == g0) { 1 } else { 2 }; let y1 = g1.add(o); return c + y0.Length + y1.Length;", Users, "", "2147" },
        { "let g0@T = []; let q0 = LQ { A: [u], B: g0, C: 1, D: 2 }; let g1@T = []; let q1 = LQ { A: g0, B: g1, C: 1, D: 2 }; let g2@T = []; "
            + "let q2 = LQ { A: g1, B: g2, C: 1, D: 2 }; let z = LQ { A: [o], B: g2, C: 1, D: 2 }; return 1;", Users, "", "2093" },
        { "let g0@T = []; let a0 = LQ { A: [u], B: g0, C: 1, D: 2 }; let c0 = LQ { A: [o], B: g0, C: 1, D: 2 }; let g1@T = []; let a1 = LQ { A: g0, B: g1, C: 1, D: 2 }; "
            + "let c1 = LQ { A: [o], B: g1, C: 1, D: 2 }; let g2@T = []; let a2 = LQ { A: g1, B: g2, C: 1, D: 2 }; let c2 = LQ { A: [o], B: g2, C: 1, D: 2 }; return 1;", Users, "", "2093 2093 2093" },
        // A use waits inside a construction that a generic field holds, also for a sibling field of an
        // outer construction, and for a peer of any `let` of its chain.
        { "let g0 = []; let x0 = Gu(g0); let g1@T = []; let w = W { X: LQ { A: g0, B: g1, C: 1, D: 2 } }; let c1 = LQ { A: [o], B: g1, C: 1, D: 2 }; return x0;", Users, "", "2093" },
        { "let g0 = []; let a0 = LQ { A: [u], B: g0, C: 1, D: 2 }; let g1@T = []; let w = W { X: LQ { A: g0, B: g1, C: 1, D: 2 } }; "
            + "let c1 = LQ { A: [o], B: g1, C: 1, D: 2 }; return 1;", Users, "", "2093" },
        { "let g0 = []; let y0 = g0.add(u); let g1@T = []; let h = g1; let c = if (h == g0) { 1 } else { 2 }; let y1 = g1.add(o); return c + y0.Length + y1.Length;", Users, "", "2147" },
        { "let g0 = []; let a0 = LQ { A: [u], B: g0, C: 1, D: 2 }; let g1@T = []; let h = g1; let a1 = LQ { A: g0, B: g1, C: 1, D: 2 }; "
            + "let c1 = LQ { A: [o], B: h, C: 1, D: 2 }; return 1;", Users, "", "2093" },
        { "let g0 = []; let x0 = Gu(g0); let g1@T = []; let w = P2 { A: LQ { A: g0, B: [], C: 1, D: 2 }, B: LQ { A: [], B: g1, C: 1, D: 2 }, C: [1] }; "
            + "let c1 = LQ { A: [o], B: g1, C: 1, D: 2 }; return x0;", Users, "", "2093" },
        { "let g0 = []; let x0 = Gu(g0); let g1@T = []; let w = Tri { A: LQ { A: g0, B: [], C: 1, D: 2 }, B: LQ { A: [], B: g1, C: 1, D: 2 }, C: [] }; "
            + "let c1 = LQ { A: [o], B: g1, C: 1, D: 2 }; return x0;", Users, "", "2093" },
        { "let g0 = []; let x0 = Gu(g0); let g1@T = []; let w = P2 { A: LQ { A: g0, B: [], C: 1, D: 2 }, B: LQ { A: [], B: g1, C: 1, D: 2 }, C: [1] }; "
            + "let c1 = LQ { A: [o], B: g1, C: 1, D: 2 }; return x0 + Glq(w);", Users, "", "2093 2146" },
        { "let g0 = []; let x0 = Gu(g0); let g1@T = []; let w = P2 { A: W { X: LQ { A: g0, B: [], C: 1, D: 2 } }, B: W { X: LQ { A: [], B: g1, C: 1, D: 2 } }, C: [1] }; "
            + "let c1 = LQ { A: [o], B: g1, C: 1, D: 2 }; return x0;", Users, "", "2093" },
        { "let g0 = []; let x0 = Gu(g0); let g1@T = []; let w = P2 { A: P2 { A: LQ { A: g0, B: [], C: 1, D: 2 }, B: LQ { A: [], B: [], C: 1, D: 2 }, C: [1] }, "
            + "B: P2 { A: LQ { A: [], B: [], C: 1, D: 2 }, B: LQ { A: [], B: g1, C: 1, D: 2 }, C: [1] }, C: [1] }; let c1 = LQ { A: [o], B: g1, C: 1, D: 2 }; return x0;", Users, "", "2093" },
        // A field at another type parameter gives no wait, and `let`s that wait for each other are
        // pinned one per round, the first peer in source order first.
        { "let x@R = []; let y@T = []; let z@T = []; let c0 = P2 { A: y, B: y, C: x }; let py = LQ { A: [u], B: y, C: 1, D: 2 }; "
            + "let c1 = LQ { A: y, B: z, C: 1, D: 2 }; let pz = LQ { A: [o], B: z, C: 1, D: 2 }; let px = LQ { A: [r], B: x, C: 1, D: 2 }; return 1;", Users, "", "2093" },
        { "let g@T = []; let h@T = []; let k@T = []; let q0 = LQ { A: g, B: h, C: 1, D: 2 }; let pg = LQ { A: [u], B: g, C: 1, D: 2 }; "
            + "let q1 = LQ { A: g, B: k, C: 1, D: 2 }; let ph = LQ { A: [r], B: h, C: 1, D: 2 }; let pk = LQ { A: [o], B: k, C: 1, D: 2 }; return 1;", Users, "", "2093 2093" },
        { "let g@T = []; let h@T = []; let q = LQ { A: g, B: h, C: 1, D: 2 }; let pg = LQ { A: [u], B: g, C: 1, D: 2 }; let ph = LQ { A: [r], B: h, C: 1, D: 2 }; "
            + "let k@O = []; let m@O = []; let q2 = LQ { A: m, B: k, C: 1, D: 2 }; let pk = LQ { A: [o], B: k, C: 1, D: 2 }; let pm = LQ { A: [f], B: m, C: 1, D: 2 }; return 1;",
            Users, Orders, "2093 2093" },
        { "let g@T = []; let h@T = []; let q = LQ { A: g, B: h, C: 1, D: 2 }; let k@T = []; let m@T = []; let y = P2 { A: q, B: LQ { A: [], B: k, C: 1, D: 2 }, C: [1] }; "
            + "let q2 = LQ { A: k, B: m, C: 1, D: 2 }; let pg = LQ { A: [u], B: g, C: 1, D: 2 }; let pk = LQ { A: [o], B: k, C: 1, D: 2 }; "
            + "let ph = LQ { A: [r], B: h, C: 1, D: 2 }; let pm = LQ { A: [f], B: m, C: 1, D: 2 }; return 1;", Users, "", "2093 2093 2093" },
        // A `let` whose value holds a waiting use is typed after it, at a slot or a peer.
        { "let g@T = []; let h@T = []; let q = LQ { A: g, B: h, C: 1, D: 2 }; let pg = LQ { A: [u], B: g, C: 1, D: 2 }; return Glq1(q);", Users, "", "2146" },
        { "let g@T = []; let h@T = []; let q = LQ { A: g, B: h, C: 1, D: 2 }; let x = Glq1(q); let pg = LQ { A: [u], B: g, C: 1, D: 2 }; return x;", Users, "", "2146" },
        { "let g@T = []; let h@T = []; let q = LQ { A: g, B: h, C: 1, D: 2 }; let pg = LQ { A: [u], B: g, C: 1, D: 2 }; "
            + "let p = P2 { A: q, B: LQ { A: [o], B: [o], C: 1, D: 2 }, C: [1] }; return 1;", Users, "", "2147 2147" },
        // A `let` whose other use a later round types (a branch over it) is not typed by its peer first.
        { "let a1@O = []; let a2 = if (b) { a1 } else { a1 }; let a3 = if (b) { a2 } else { a2 }; let z = Go2(a3); "
            + "let e1 = []; let x1 = Gu(e1); let q1 = LQ { A: a1, B: e1, C: 1, D: 2 }; let e2 = []; let x2 = Gu(e2); let q2 = LQ { A: a2, B: e2, C: 1, D: 2 }; "
            + "let e3 = []; let x3 = Gu(e3); let q3 = LQ { A: a3, B: e3, C: 1, D: 2 }; return z;", "", Orders, "2093 2093 2093" },
    };

    [Theory]
    [MemberData(nameof(Shared))]
    public void ASharedLet_GivesTheProgramWithTheTypeOfItsFirstSlotWritten(string body, string written, string other, string codes)
    {
        var annotated = AsAnnotated(body, ("@T", written), ("@O", other), ("@R", Rooms));
        Assert.Equal(codes, string.Join(" ", annotated.Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));
        Assert.Equal(annotated, OrderedByPlace(Analyze(Program(Plain(body)))));
    }

    /// <summary>A chain whose uses give two types that are not siblings is one TRULIC2157 at the
    /// chain's first value, as a single <c>let</c> with those uses is (§3.15.3).</summary>
    [Theory]
    [InlineData("let a = @@[]; let e = a; let x = Gu(e); let y = Gb(a); return x + y;")]
    [InlineData("let e = @@[]; let x = Gu(e); let y = Gb(e); return x + y;")]
    public void AChainUsedAtTwoTypesThatAreNotSiblings_IsOneRefusalAtItsFirstValue(string body)
    {
        var marked = Program(body);
        var at = marked.IndexOf("@@", StringComparison.Ordinal);
        var diagnostic = Assert.Single(Analyze(marked.Replace("@@", "", StringComparison.Ordinal)));
        Assert.Equal(DiagnosticCodes.TypeNotInferred, diagnostic.Code);
        Assert.Equal(new SourceLocation(marked[..at].Count(c => c == '\n') + 1, at - marked.LastIndexOf('\n', at)), diagnostic.Location);
        Assert.StartsWith("`[]` is used as `List<UserId>` at ", diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>A <c>let</c> whose uses agree, or whose two uses are not siblings, keeps the rule
    /// of §3.15.3: one type, or one TRULIC2157 at the value.</summary>
    [Theory]
    [InlineData("let e = []; let q = LQ { A: [o], B: e, C: 1, D: 2 }; return 1;", "")]
    [InlineData("let e = []; let s = W { X: e }; let x = Gu(e); return x;", "")]
    [InlineData("let e = []; let q = LQ { A: [o], B: e, C: 1, D: 2 }; return Gb(e);", "2157")]
    [InlineData("let e = []; let x = Gb(e); let q = LQ { A: [o], B: e, C: 1, D: 2 }; return x;", "2157")]
    public void ALetWithNoSiblingUses_KeepsTheLetRule(string body, string codes) =>
        Assert.Equal(codes, string.Join(" ", Analyze(Program(body)).Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));

    /// <summary>The diagnostics of the program with each annotation written at its marker, each
    /// at its place in the program without them.</summary>
    private static List<Diagnostic> AsAnnotated(string body, params (string Marker, string Annotation)[] annotations)
    {
        var line = Program("").Count(c => c == '\n');
        var bodyColumn = Program("").Split('\n')[line - 1].Length - 1;
        // Each insertion as the column it starts at in the annotated line, and its length.
        var insertions = new List<(int Column, int Length)>();
        var annotated = body;
        // Each marker may stand at several lets; they are written in source order.
        while (annotations.Select(each => (each.Marker, each.Annotation, At: annotated.IndexOf(each.Marker, StringComparison.Ordinal)))
                   .Where(each => each.At >= 0).OrderBy(each => each.At).ToList() is [var (marker, annotation, at), ..])
        {
            annotated = annotated.Remove(at, marker.Length).Insert(at, annotation);
            insertions.Add((bodyColumn + at, annotation.Length));
        }
        annotated = Plain(annotated);
        return OrderedByPlace(Analyze(Program(annotated)))
            .Select(diagnostic => diagnostic.Location.Line != line ? diagnostic : diagnostic with
            {
                Location = diagnostic.Location with
                {
                    Column = diagnostic.Location.Column - insertions.Where(each => diagnostic.Location.Column > each.Column).Sum(each => each.Length),
                },
            })
            .ToList();
    }

    private static string Plain(string body) =>
        body.Replace("@T", "", StringComparison.Ordinal).Replace("@O", "", StringComparison.Ordinal).Replace("@R", "", StringComparison.Ordinal);

    private static IEnumerable<(string Code, string Message)> Unplaced(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)).Order();

    private static string Program(string body) =>
        Header + $"private pure F(o: OrderId, u: UserId, r: RoomId, f: FloorId, n: Integer, b: Boolean): Integer {{ {body} }}\n";

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static IEnumerable<Diagnostic> OrderedByPlace(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics.OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column).ThenBy(d => d.Code, StringComparer.Ordinal);
}
