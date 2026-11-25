using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Repeated generic evidence (a construction whose two fields give a type parameter two sibling
/// aliases) is TRULIC2093 at the later field, and a reader's type is no target (§3.3.1). The
/// class property: a route that re-types the construction at a type a later read gives it
/// (a receiver of <c>add</c>/<c>set</c>, empty, non-empty or with an open element; a fold's
/// accumulator; <c>List.Repeat</c>; a wrapper; a branch) gives the same single refusal as the
/// same binding left unread. The grid crosses the construction with the route and the reader;
/// the controls write the target on the <c>let</c>, where each field lands at its slot.
/// </summary>
public class ReaderTypedEvidenceRouteTests
{
    private const string Header = "type UserId: Integer\ntype OrderId: Integer\n"
        + "shape Pair<T> { A: T, B: T }\nunion Two<T> {\n Both(X: T, Y: T)\n None2\n}\n";

    private sealed record Construction(string Evidence, string Filler, string Name, string Second);

    private static Construction ConstructionOf(string name) => name == "shape"
        ? new("Pair { A: u, B: o }", "Pair { A: 1, B: 1 }", "Pair", "B: o")
        : new("Two.Both { X: u, Y: o }", "Two.None2", "Two", "Y: o");

    /// <summary>A route: its value over the evidence <c>E</c> and a filler <c>F</c>, the slot a
    /// reader gives it over the instance <c>G</c>, and whether the value leaves an open builder
    /// that, unread, has a type of its own to miss (TRULIC2157/TRULIC2121, another cause).</summary>
    private sealed record Route(string Value, string Slot, bool OpenWhenUnread);

    private static Route RouteOf(string name) => name switch
    {
        "nonempty-set" => new("Map { \"a\": E }.set(\"b\", F)", "Map<String, G>", false),
        "nonempty-add" => new("[E].add(F)", "List<G>", false),
        "open-element-add" => new("[[]].add([E])", "List<List<G>>", true),
        "open-element-set" => new("Map { \"a\": [] }.set(\"b\", [E])", "Map<String, List<G>>", true),
        "open-option-add" => new("[None].add(Some(E))", "List<Option<G>>", true),
        "nested-open-set" => new("Map { \"x\": Map {} }.set(\"y\", Map { \"a\": E })", "Map<String, Map<String, G>>", true),
        "branch-set" => new("if (c) { Map { \"a\": E }.set(\"b\", F) } else { Map { \"a\": F } }", "Map<String, G>", false),
        "fold-add" => new("[1].fold([], acc => x => acc.add(E))", "List<G>", true),
        "fold-set" => new("[1].fold(Map {}, acc => x => acc.set(\"a\", E))", "Map<String, G>", true),
        "empty-add" => new("[].add(E)", "List<G>", true),
        "repeat" => new("List.Repeat(E, 1)", "List<G>", false),
        "some" => new("Some(E)", "Option<G>", false),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static readonly string[] Routes = ["nonempty-set", "nonempty-add", "open-element-add", "open-element-set",
        "open-option-add", "nested-open-set", "branch-set", "fold-add", "fold-set", "empty-add", "repeat", "some"];

    public static IEnumerable<object[]> Cells() =>
        from construction in new[] { "shape", "brace-variant" }
        from route in Routes
        from reader in new[] { "return", "annotated-let", "argument" }
        select new object[] { construction, route, reader };

    [Fact]
    public void Population() => Assert.Equal(2 * 12 * 3, Cells().Count());

    private static string Source(Construction construction, Route route, string reader, bool written)
    {
        var value = route.Value.Replace("E", construction.Evidence, StringComparison.Ordinal)
            .Replace("F", construction.Filler, StringComparison.Ordinal);
        var slot = route.Slot.Replace("G", construction.Name + "<Integer>", StringComparison.Ordinal);
        var (returns, read) = reader switch
        {
            "return" => (slot, "return x;"),
            "annotated-let" => (slot, $"let n: {slot} = x; return n;"),
            "argument" => ("Integer", "return Take(x);"),
            _ => ("Integer", "return 1;"),
        };
        return "module Probe\n" + Header
            + $"private pure Take(v: {slot}): Integer {{ return 1; }}\n"
            + $"private pure F(c: Boolean, u: UserId, o: OrderId): {returns}\n"
            + $"{{ let x{(written ? ": " + slot : "")} = {value}; {read} }}";
    }

    private static Diagnostic Refusal(Construction construction, string source)
    {
        var at = source.LastIndexOf(construction.Second, StringComparison.Ordinal) + construction.Second.Length - 1;
        return new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "sibling aliases `UserId` and `OrderId` have no common type; widen each source with a base-annotated `let` before joining them",
            DiagnosticSeverity.Error, new(source[..at].Count(c => c == '\n') + 1, at - source.LastIndexOf('\n', at)));
    }

    /// <summary>
    /// Read by a typed slot, the construction's evidence is one TRULIC2093. The same binding
    /// unread is refused with at most one diagnostic for the pair, the same TRULIC2093, unless
    /// an open value stands in front of it: an empty builder, or a variant like <c>Two.None2</c>
    /// that a refused branch leaves unpinned, has a type of its own to miss
    /// (TRULIC2157/TRULIC2121). A fold whose seed is <c>[]</c> then judges no step at all.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void RepeatedEvidenceRetypedByAReader_IsTheUnreadRefusal(string construction, string route, string reader)
    {
        var c = ConstructionOf(construction);
        var r = RouteOf(route);
        var read = Source(c, r, reader, written: false);
        Assert.Equal([Refusal(c, read)], SemanticAnalyzer.Analyze([TrulicParser.Parse(read)]).Diagnostics);

        var unread = Source(c, r, "none", written: false);
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(unread)]).Diagnostics;
        var open = r.OpenWhenUnread || (construction == "brace-variant" && route == "branch-set");
        var pair = diagnostics.Where(d => d.Code == DiagnosticCodes.DistinctAliasMixing).ToList();
        var others = diagnostics.Where(d => d.Code != DiagnosticCodes.DistinctAliasMixing).ToList();
        if (!open)
        {
            Assert.Equal([Refusal(c, unread)], diagnostics);
            return;
        }
        Assert.NotEmpty(diagnostics);
        Assert.True(pair.Count == 0 || pair.SequenceEqual([Refusal(c, unread)]), string.Join(" | ", pair));
        Assert.Single(others);
        Assert.Contains(others[0].Code, new[] { DiagnosticCodes.TypeNotInferred, DiagnosticCodes.ListLiteralNeedsElementType });
    }

    public static IEnumerable<object[]> WrittenCells() =>
        from construction in new[] { "shape", "brace-variant" }
        from route in Routes.Where(route => route != "branch-set")
        select new object[] { construction, route };

    /// <summary>The target written on the <c>let</c>: each field lands at <c>Integer</c>.</summary>
    [Theory]
    [MemberData(nameof(WrittenCells))]
    public void TheSameValueWithTheTargetWrittenOnTheLet_IsAccepted(string construction, string route)
    {
        var source = Source(ConstructionOf(construction), RouteOf(route), "return", written: true);
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }
}
