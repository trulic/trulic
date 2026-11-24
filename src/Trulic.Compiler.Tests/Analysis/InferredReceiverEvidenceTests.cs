using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// An <c>add</c>/<c>set</c> receiver is a target for the added item only when its type is
/// declared (a parameter, an annotated <c>let</c>, a function's return, a field declared at a
/// fixed type or read off a declared value, or what <c>filter</c>/<c>drop</c>/<c>add</c>, an
/// unannotated <c>let</c>, a callback or a fold takes from one), or when the receiver value is
/// typed at the call's written slot (§3.3.1). Any other receiver is typed by its own items: a
/// literal, a chain on one, an <c>if</c> join, a <c>map</c> result, <c>List.Repeat</c>, an
/// accumulator its seed infers, a callback's element of an inferred list, a field of an
/// unannotated construction. A sibling pair in the item is then TRULIC2093 at the pair, read or
/// unread. The declared receivers, through the same chains, are targets and each leaf lands.
/// </summary>
public class InferredReceiverEvidenceTests
{
    private const string Header = "type UserId: Integer\ntype OrderId: Integer\nunion Id(UserId, OrderId)\n"
        + "shape Pair<T> { A: T, B: T }\nshape Box<T> { V: T }\nshape Tagged<T> { Tags: List<Pair<Integer>>, V: T }\n"
        + "union Two<T> {\n Both(X: T, Y: T)\n None2\n}\n"
        + "private pure MkL(): List<Pair<Integer>> { return [Pair { A: 1, B: 1 }]; }\n"
        + "private pure MkM(): Map<String, Pair<Integer>> { return Map { \"a\": Pair { A: 1, B: 1 } }; }\n";

    private const string Parameters = "c: Boolean, u: UserId, o: OrderId, dl: List<Pair<Integer>>, "
        + "dn: List<List<Pair<Integer>>>, dm: Map<String, Pair<Integer>>, dt: Tagged<Integer>";

    private const string P11 = "Pair { A: 1, B: 1 }";
    private const string Puo = "Pair { A: u, B: o }";
    private const string Branch = "if (c) { u } else { o }";

    /// <summary>A receiver form: statements before the value, the value, the slot a reader
    /// gives it, and the text that ends at the pair's later leaf.</summary>
    private sealed record Receiver(string Before, string Value, string Slot, string Second = "B: o");

    private const string PairList = "List<Pair<Integer>>";

    private static Receiver ReceiverOf(string name) => name switch
    {
        "list-literal" => new("", $"[{P11}].add({Puo})", PairList),
        "unannotated-let" => new($"let r = [{P11}];", $"r.add({Puo})", PairList),
        "map-literal" => new("", $"Map {{ \"k\": {P11} }}.set(\"j\", {Puo})", "Map<String, Pair<Integer>>"),
        "chain" => new("", $"[{P11}].add({P11}).add({Puo})", PairList),
        "variant-receiver" => new("", "[Two.Both { X: 1, Y: 1 }].add(Two.Both { X: u, Y: o })", "List<Two<Integer>>", "Y: o"),
        "filter" => new("", $"[{P11}].filter(p => true).add({Puo})", PairList),
        "map-identity" => new("", $"[{P11}].map(p => p).add({Puo})", PairList),
        "drop" => new("", $"[{P11}].drop(0).add({Puo})", PairList),
        "repeat" => new("", $"List.Repeat({P11}, 2).add({Puo})", PairList),
        "if-join" => new("", $"(if (c) {{ [{P11}] }} else {{ [{P11}] }}).add({Puo})", PairList),
        "if-join-branch" => new("", $"(if (c) {{ [1] }} else {{ [2] }}).add({Branch})", "List<Integer>", "else { o"),
        "filter-branch" => new("", $"[1].filter(i => true).add({Branch})", "List<Integer>", "else { o"),
        "fold-seed" => new("", $"[1].fold([{P11}], acc => x => acc.add({Puo}))", PairList),
        "fold-seed-branch" => new("", $"[1].fold([1], acc => x => acc.add({Branch}))", "List<Integer>", "else { o"),
        "fold-seed-map" => new("", $"[1].fold(Map {{ \"a\": {P11} }}, acc => x => acc.set(\"b\", {Puo}))", "Map<String, Pair<Integer>>"),
        "callback" => new("", $"[[{P11}]].map(r => r.add({Puo}))", "List<List<Pair<Integer>>>"),
        "construction-field" => new($"let p = Pair {{ A: [{P11}], B: [{P11}] }};", $"p.A.add({Puo})", PairList),
        "box-field" => new("", $"Box {{ V: [{P11}] }}.V.add({Puo})", PairList),
        "let-of-chain" => new($"let r = [{P11}].filter(p => true);", $"r.add({Puo})", PairList),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static readonly string[] Receivers = ["list-literal", "unannotated-let", "map-literal", "chain", "variant-receiver",
        "filter", "map-identity", "drop", "repeat", "if-join", "if-join-branch", "filter-branch", "fold-seed", "fold-seed-branch",
        "fold-seed-map", "callback", "construction-field", "box-field", "let-of-chain"];

    public static IEnumerable<object[]> Cells() =>
        from receiver in Receivers
        from reader in new[] { "return", "argument", "annotated-let" }
        select new object[] { receiver, reader };

    [Fact]
    public void Population() => Assert.Equal(19 * 3, Cells().Count());

    private static string Source(Receiver receiver, string reader)
    {
        var (returns, read) = reader switch
        {
            "return" => (receiver.Slot, "return x;"),
            "annotated-let" => (receiver.Slot, $"let n: {receiver.Slot} = x; return n;"),
            "argument" => ("Integer", "return Take(x);"),
            _ => ("Integer", "return 1;"),
        };
        return "module Probe\n" + Header
            + $"private pure Take(v: {receiver.Slot}): Integer {{ return 1; }}\n"
            + $"private pure F({Parameters}): {returns}\n"
            + $"{{ {receiver.Before} let x = {receiver.Value}; {read} }}";
    }

    private static Diagnostic Refusal(string source, string second)
    {
        var at = source.LastIndexOf(second, StringComparison.Ordinal) + second.Length - 1;
        return new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "sibling aliases `UserId` and `OrderId` have no common type; widen each source with a base-annotated `let` before joining them",
            DiagnosticSeverity.Error, new(source[..at].Count(c => c == '\n') + 1, at - source.LastIndexOf('\n', at)));
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void AnItemAddedToAReceiverItsItemsType_IsOneRefusalReadOrUnread(string receiver, string reader)
    {
        var r = ReceiverOf(receiver);
        var read = Source(r, reader);
        Assert.Equal([Refusal(read, r.Second)], SemanticAnalyzer.Analyze([TrulicParser.Parse(read)]).Diagnostics);
        var unread = Source(r, "none");
        Assert.Equal([Refusal(unread, r.Second)], SemanticAnalyzer.Analyze([TrulicParser.Parse(unread)]).Diagnostics);
    }

    /// <summary>A name or a field bound elsewhere does not sit at the call's written slot: the
    /// annotation on the result does not type that receiver.</summary>
    [Theory]
    [InlineData("construction-field")]
    [InlineData("box-field")]
    [InlineData("callback")]
    [InlineData("unannotated-let")]
    public void AReceiverBoundElsewhere_IsNoTargetUnderAWrittenResult(string receiver)
    {
        var r = ReceiverOf(receiver);
        var source = "module Probe\n" + Header + $"private pure F({Parameters}): Integer\n"
            + $"{{ {r.Before} let x: {r.Slot} = {r.Value}; return 1; }}";
        Assert.Equal([Refusal(source, r.Second)], SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    public static IEnumerable<object[]> Controls() =>
    [
        // Declared receivers: an annotated `let`, a parameter, a function's return.
        [$"let r: {PairList} = [{P11}]; let x = r.add({Puo});"],
        [$"let x = dl.add({Puo});"],
        [$"let x = MkL().add({Puo});"],
        // ... through the same chains: filter, drop, an unannotated `let` of one.
        [$"let x = dl.filter(p => true).drop(0).add({Puo});"],
        [$"let x = MkL().filter(p => true).add({Puo});"],
        [$"let r: {PairList} = [{P11}]; let x = r.filter(p => true).add({Puo});"],
        [$"let r = dl; let x = r.add({Puo});"],
        // ... a fold whose seed is declared, a callback over a declared list, a declared map.
        [$"let x = [1].fold(MkL(), acc => x => acc.add({Puo}));"],
        [$"let x = [1].fold(dl, acc => x => acc.add({Puo}));"],
        [$"let x = dn.map(r => r.add({Puo}));"],
        [$"let x = dm.set(\"b\", {Puo});"],
        [$"let x = [1].fold(MkM(), acc => x => acc.set(\"b\", {Puo}));"],
        // ... a field declared at a fixed type, read off a declared or a literal value.
        [$"let x = dt.Tags.add({Puo});"],
        [$"let x = Tagged {{ Tags: [{P11}], V: 1 }}.Tags.add({Puo});"],
        // Receiver values typed at the call's written slot, and a written accumulator.
        [$"let x: {PairList} = [{P11}].filter(p => true).add({Puo});"],
        [$"let x: {PairList} = (if (c) {{ [{P11}] }} else {{ [{P11}] }}).add({Puo});"],
        [$"let x: List<Integer> = [1].filter(i => true).add({Branch});"],
        [$"let x: {PairList} = [1].fold([{P11}], acc => x => acc.add({Puo}));"],
        [$"let x: {PairList} = [].add({Puo});"],
        // A union of the aliases as the declared element: each leaf keeps its case.
        [$"let r: List<Pair<Id>> = [Pair {{ A: u, B: u }}]; let x = r.filter(p => true).add({Puo});"],
        // No sibling pair: the same alias, and an alias beside its base.
        [$"let x = [{P11}].filter(p => true).add(Pair {{ A: u, B: u }});"],
        [$"let x = [{P11}].filter(p => true).add(Pair {{ A: u, B: 1 }});"],
        [$"let x = [1].fold([{P11}], acc => x => acc.add(Pair {{ A: u, B: 1 }}));"],
    ];

    [Theory]
    [MemberData(nameof(Controls))]
    public void ADeclaredOrWrittenReceiver_IsATarget(string body)
    {
        var source = "module Probe\n" + Header + $"private pure F({Parameters}): Integer\n{{ {body} return 1; }}";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    /// <summary>The #1241 path: an open builder read by a typed slot takes the reader's instance.</summary>
    [Fact]
    public void AnOpenBuilderReadByATypedSlot_TakesTheReadersInstance()
    {
        var source = "module Probe\n" + Header
            + $"private pure F({Parameters}): List<Pair<UserId>>\n{{ let r = [].add(Pair {{ A: u, B: u }}); return r; }}";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }
}
