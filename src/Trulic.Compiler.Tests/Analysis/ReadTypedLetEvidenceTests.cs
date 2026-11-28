using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A generic construction that holds an unannotated <c>let</c> whose type a read gives first is
/// judged as if that type were written on the <c>let</c> (§3.3.1, #1473): where that type makes the
/// construction a sibling refusal, the program gives the diagnostics of its annotated program, at
/// the same places, with the same codes and messages, whatever the number of binding rounds.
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
        + "private pure Gli(e: List<OrderId>): Integer { return 1; }\n";

    private const string Users = ": List<UserId>";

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
        var annotated = AsAnnotated(body, annotation);
        Assert.Equal(codes, string.Join(" ", annotated.Select(diagnostic => diagnostic.Code["TRULIC".Length..]).Order(StringComparer.Ordinal)));
        Assert.Equal(annotated, OrderedByPlace(Analyze(Program(body.Replace("@T", "", StringComparison.Ordinal)))));
    }

    /// <summary>More binding rounds before the construction (a chain that a later read types) or
    /// after it (the read through another <c>let</c>) change nothing: the program gives what the
    /// form with no such rounds gives, and what its annotated program gives.</summary>
    [Theory]
    [InlineData("let a = []; let c = a; let e@T = []; " + P2Body + " return Glq(q) + x + Gli(c);")]
    [InlineData("let e@T = []; " + P2Body + " let q2 = q; return Glq(q2) + x;")]
    public void TheJudgementOfALateRefusal_DoesNotDependOnTheRounds(string body)
    {
        var late = OrderedByPlace(Analyze(Program(body.Replace("@T", "", StringComparison.Ordinal)))).ToList();
        Assert.Equal(AsAnnotated(body, Users), late);
        var once = Analyze(Program("let e = []; " + P2Body + " return Glq(q) + x;"));
        Assert.Equal(Unplaced(once), Unplaced(late));
    }

    /// <summary>A read after the construction is the <c>let</c> rule's: the construction types the
    /// <c>let</c> and the read is refused, at the codes and places of the program annotated with
    /// the construction's type.</summary>
    [Fact]
    public void AReadAfterTheConstruction_KeepsTheLetRule()
    {
        const string body = "let e@T = []; let q = LQ { A: [o], B: e, C: 1, D: \"s\" }; return Gu(e);";
        var late = Analyze(Program(body.Replace("@T", "", StringComparison.Ordinal)));
        Assert.Equal(
            AsAnnotated(body, ": List<OrderId>").Select(diagnostic => (diagnostic.Code, diagnostic.Location)),
            OrderedByPlace(late).Select(diagnostic => (diagnostic.Code, diagnostic.Location)));
    }

    /// <summary>The diagnostics of the program with <paramref name="annotation"/> written at
    /// <c>@T</c>, each at its place in the program without it.</summary>
    private static List<Diagnostic> AsAnnotated(string body, string annotation)
    {
        var line = Program("").Count(c => c == '\n');
        var prefix = Program(body)[..Program(body).IndexOf("@T", StringComparison.Ordinal)];
        var column = prefix.Length - prefix.LastIndexOf('\n');
        return OrderedByPlace(Analyze(Program(body.Replace("@T", annotation, StringComparison.Ordinal))))
            .Select(diagnostic => diagnostic.Location.Line == line && diagnostic.Location.Column > column
                ? diagnostic with { Location = diagnostic.Location with { Column = diagnostic.Location.Column - annotation.Length } }
                : diagnostic)
            .ToList();
    }

    private static IEnumerable<(string Code, string Message)> Unplaced(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)).Order();

    private static string Program(string body) =>
        Header + $"private pure F(o: OrderId, u: UserId, r: RoomId, f: FloorId, n: Integer, b: Boolean): Integer {{ {body} }}\n";

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static IEnumerable<Diagnostic> OrderedByPlace(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics.OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column).ThenBy(d => d.Code, StringComparer.Ordinal);
}
