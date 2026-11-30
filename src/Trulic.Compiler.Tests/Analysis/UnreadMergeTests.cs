using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A merge with no slot (§3.3.1, #1473): a list, <c>if</c>, <c>match</c>, <c>table</c> or open map
/// literal joins its results. A construction refused for a sibling pair takes part in the join with
/// the instance its own fields agree on, so the program gives its control's diagnostics and the
/// pair's TRULIC2093; and a join refusal and a slot refusal inside a result do not hide each other,
/// so a program gives what the merge gives with each refused field fixed and what each result
/// gives on its own.
/// </summary>
public class UnreadMergeTests
{
    private const string Header = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\ntype RoomId: Integer\ntype FloorId: Integer\n"
        + "shape Quad<K, V> { A: K, B: K, C: V, D: V }\nshape P2<T, S> { A: T, B: T, C: List<S> }\nshape W<T> { X: T }\n"
        + "private pure Gl(q: List<Quad<OrderId, RoomId>>): Integer { return 1; }\n"
        + "private pure Gll(q: List<List<Quad<OrderId, RoomId>>>): Integer { return 1; }\n";

    private static string Program(string body) =>
        Header + $"private pure F(o: OrderId, u: UserId, r: RoomId, f: FloorId, n: Integer, b: Boolean): Integer {{ {body} }}\n";

    private const string Ok = "Quad {{ A: o, B: o, C: r, D: r }}";
    private const string Int = "Quad {{ A: o, B: o, C: 1, D: 2 }}";
    private const string Xc = "Quad { A: o, B: o, C: \"x\", D: f }";

    /// <summary>The sibling form (<c>B: u</c>) gives its control's diagnostics (<c>B: o</c>) and one
    /// TRULIC2093 at each later sibling, read or unread (criteria 1–3, 8, 9).</summary>
    [Theory]
    // 1: the control's join refusal appears beside the TRULIC2093, in either position.
    [InlineData("let q = [" + Ok + ", Quad {{ A: o, B: {0}, C: f, D: f }}]; return 1;")]
    [InlineData("let q = [Quad {{ A: o, B: {0}, C: f, D: f }}, " + Ok + "]; return 1;")]
    [InlineData("let q = [" + Ok + ", Quad {{ A: o, B: {0}, C: \"x\", D: \"y\" }}]; return 1;")]
    [InlineData("let q = if (b) {{ " + Ok + " }} else {{ Quad {{ A: o, B: {0}, C: f, D: f }} }}; return 1;")]
    [InlineData("let q = match n {{ 1 => " + Ok + ", _ => Quad {{ A: o, B: {0}, C: f, D: f }} }}; return 1;")]
    [InlineData("let q = table (n) {{ (1) => " + Ok + ", (_) => Quad {{ A: o, B: {0}, C: f, D: f }} }}; return 1;")]
    [InlineData("let q = Map {{ \"a\": " + Ok + ", \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }}; return 1;")]
    // 2: one holder deep; no message names `List<Quad>`.
    [InlineData("let q = [[" + Ok + "], [Quad {{ A: o, B: {0}, C: f, D: f }}]]; return 1;")]
    [InlineData("let q = [[" + Ok + "], [Quad {{ A: o, B: {0}, C: r, D: r }}]]; return 1;")]
    [InlineData("let q = [Some(" + Ok + "), Some(Quad {{ A: o, B: {0}, C: r, D: r }})]; return 1;")]
    // 2: an element whose own join is refused gives the outer join no type; the others type it.
    [InlineData("let q = [[Quad {{ A: o, B: {0}, C: r, D: r }}, Quad {{ A: o, B: {0}, C: f, D: f }}], [" + Ok + "]]; return 1;")]
    [InlineData("let q = [[" + Ok + "], [Quad {{ A: o, B: {0}, C: r, D: r }}, Quad {{ A: o, B: {0}, C: f, D: f }}]]; return 1;")]
    [InlineData("let q = [[if (b) {{ Quad {{ A: o, B: {0}, C: r, D: r }} }} else {{ Quad {{ A: o, B: {0}, C: f, D: f }} }}], [" + Ok + "]]; return 1;")]
    [InlineData("let q = [Some(if (b) {{ Quad {{ A: o, B: {0}, C: r, D: r }} }} else {{ Quad {{ A: o, B: {0}, C: f, D: f }} }}), Some(" + Ok + ")]; return 1;")]
    [InlineData("let q = [[Quad {{ A: o, B: {0}, C: r, D: r }}, Quad {{ A: o, B: {0}, C: f, D: f }}], [Quad {{ A: o, B: {0}, C: r, D: r }}]]; return 1;")]
    [InlineData("let q = [[[Quad {{ A: o, B: {0}, C: r, D: r }}, Quad {{ A: o, B: {0}, C: f, D: f }}]], [[" + Ok + "]]]; return 1;")]
    [InlineData("let q = [[[Quad {{ A: o, B: {0}, C: r, D: r }}, Quad {{ A: o, B: {0}, C: f, D: f }}], [Quad {{ A: o, B: {0}, C: r, D: r }}]], [[" + Ok + "]]]; return 1;")]
    [InlineData("let q = [Some([Quad {{ A: o, B: {0}, C: r, D: r }}, Quad {{ A: o, B: {0}, C: f, D: f }}]), Some([" + Ok + "])]; return 1;")]
    [InlineData("let q = [[Quad {{ A: o, B: {0}, C: r, D: r }}, Quad {{ A: o, B: {0}, C: f, D: f }}], [Quad {{ A: o, B: {0}, C: f, D: f }}, Quad {{ A: o, B: {0}, C: r, D: r }}]]; return 1;")]
    [InlineData("let q = [[Quad {{ A: o, B: {0}, C: r, D: r }}, Quad {{ A: o, B: {0}, C: f, D: f }}], [], [" + Ok + "]]; return 1;")]
    [InlineData("let q = [match n {{ 1 => [Quad {{ A: o, B: {0}, C: r, D: r }}], _ => [Quad {{ A: o, B: {0}, C: f, D: f }}] }}, [" + Ok + "]]; return 1;")]
    [InlineData("let q = [if (b) {{ Quad {{ A: o, B: {0}, C: r, D: r }} }} else {{ " + Ok + " }}, Quad {{ A: o, B: {0}, C: f, D: f }}]; return 1;")]
    [InlineData("let q = [[Quad {{ A: o, B: {0}, C: r, D: r }}], if (b) {{ [Quad {{ A: o, B: {0}, C: f, D: f }}] }} else {{ [] }}]; return 1;")]
    [InlineData("let q = [if (b) {{ [Quad {{ A: o, B: {0}, C: r, D: r }}] }} else {{ [] }}, [Quad {{ A: o, B: {0}, C: f, D: f }}]]; return 1;")]
    [InlineData("let q = if (n == 1) {{ [if (b) {{ Quad {{ A: o, B: {0}, C: r, D: r }} }} else {{ Quad {{ A: o, B: {0}, C: f, D: f }} }}] }} else {{ [] }}; return 1;")]
    // 3: a join refusal between other results, and two refused results.
    [InlineData("let q = [" + Ok + ", " + Int + ", Quad {{ A: o, B: {0}, C: \"x\", D: f }}]; return 1;")]
    [InlineData("let q = [Quad {{ A: o, B: {0}, C: r, D: r }}, Quad {{ A: o, B: {0}, C: f, D: f }}]; return 1;")]
    [InlineData("let q = if (b) {{ Quad {{ A: o, B: {0}, C: r, D: r }} }} else {{ Quad {{ A: o, B: {0}, C: f, D: f }} }}; return 1;")]
    [InlineData("let q = match n {{ 1 => Quad {{ A: o, B: {0}, C: r, D: r }}, _ => Quad {{ A: o, B: {0}, C: f, D: f }} }}; return 1;")]
    [InlineData("let q = table (n) {{ (1) => Quad {{ A: o, B: {0}, C: r, D: r }}, (_) => Quad {{ A: o, B: {0}, C: f, D: f }} }}; return 1;")]
    [InlineData("let q = Map {{ \"a\": Quad {{ A: o, B: {0}, C: r, D: r }}, \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }}; return 1;")]
    // 1 and 3A: `[]` and `None` beside results that disagree stay as in the control.
    [InlineData("let q = [[Quad {{ A: o, B: {0}, C: f, D: f }}], [], [" + Ok + "]]; return 1;")]
    [InlineData("let q = [[" + Ok + "], [], [Quad {{ A: o, B: {0}, C: f, D: f }}]]; return 1;")]
    [InlineData("let q = [Some(Quad {{ A: o, B: {0}, C: f, D: f }}), None, Some(" + Ok + ")]; return 1;")]
    [InlineData("let q = if (b) {{ [Quad {{ A: o, B: {0}, C: f, D: f }}] }} else {{ if (o == o) {{ [] }} else {{ [" + Ok + "] }} }}; return 1;")]
    // 1 and 3A: beside results that are all refused and disagree, an open result takes no type.
    [InlineData("let q = [[Quad {{ A: o, B: {0}, C: r, D: r }}], [Quad {{ A: o, B: {0}, C: f, D: f }}], []]; return 1;")]
    [InlineData("let q = [Some(Quad {{ A: o, B: {0}, C: r, D: r }}), Some(Quad {{ A: o, B: {0}, C: f, D: f }}), None]; return 1;")]
    [InlineData("let q = [[], [Quad {{ A: o, B: {0}, C: r, D: r }}], [Quad {{ A: o, B: {0}, C: f, D: f }}]]; return 1;")]
    [InlineData("let q = [[Quad {{ A: o, B: {0}, C: r, D: r }}], [], [Quad {{ A: o, B: {0}, C: f, D: f }}]]; return 1;")]
    [InlineData("let q = [[[Quad {{ A: o, B: {0}, C: r, D: r }}]], [[Quad {{ A: o, B: {0}, C: f, D: f }}]], [[]]]; return 1;")]
    [InlineData("let q = if (b) {{ [Quad {{ A: o, B: {0}, C: r, D: r }}] }} else {{ if (o == o) {{ [Quad {{ A: o, B: {0}, C: f, D: f }}] }} else {{ [] }} }}; return 1;")]
    [InlineData("let q = match n {{ 1 => [Quad {{ A: o, B: {0}, C: r, D: r }}], 2 => [Quad {{ A: o, B: {0}, C: f, D: f }}], _ => [] }}; return 1;")]
    // 1 and 3A: `[]` and `None` beside a refused result whose other results agree land at their
    // type, as in the control.
    [InlineData("let q = [[Quad {{ A: o, B: {0}, C: r, D: r }}], [" + Ok + "], []]; return 1;")]
    [InlineData("let q = [[Quad {{ A: o, B: {0}, C: r, D: r }}], [], [" + Ok + "]]; return 1;")]
    [InlineData("let q = [Some(Quad {{ A: o, B: {0}, C: r, D: r }}), None, Some(" + Ok + ")]; return 1;")]
    [InlineData("let q = match n {{ 1 => [Quad {{ A: o, B: {0}, C: r, D: r }}], 2 => [" + Ok + "], _ => [] }}; return 1;")]
    // 8: with criterion 5's control.
    [InlineData("let q = if (b) {{ " + Int + " }} else {{ Quad {{ A: o, B: {0}, C: \"x\", D: f }} }}; return 1;")]
    [InlineData("let q = [" + Int + ", Quad {{ A: o, B: {0}, C: \"x\", D: f }}]; return 1;")]
    [InlineData("let q = [" + Ok + ", Quad {{ A: o, B: {0}, C: 1, D: \"s\" }}]; return 1;")]
    [InlineData("let q = if (b) {{ " + Ok + " }} else {{ if (o == o) {{ " + Int + " }} else {{ Quad {{ A: o, B: {0}, C: \"x\", D: f }} }} }}; return 1;")]
    [InlineData("let q = if (b) {{ " + Ok + " }} else {{ if (o == o) {{ " + Ok + " }} else {{ Quad {{ A: o, B: {0}, C: \"x\", D: f }} }} }}; return 1;")]
    [InlineData("let q = match n {{ 1 => " + Ok + ", 2 => " + Int + ", _ => Quad {{ A: o, B: {0}, C: \"x\", D: f }} }}; return 1;")]
    // 1: an open map literal inside a list, a `Some` in a list, an `if` in a list or another map.
    [InlineData("let q = [Map {{ \"a\": " + Ok + ", \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }}]; return 1;")]
    [InlineData("let q = [Map {{ \"a\": " + Ok + ", \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }}, Map {{ \"a\": " + Ok + " }}]; return 1;")]
    [InlineData("let q = [Some(Map {{ \"a\": " + Ok + ", \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }})]; return 1;")]
    [InlineData("let q = [if (b) {{ Map {{ \"a\": " + Ok + ", \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }} }} else {{ Map {{ \"a\": " + Ok + " }} }}]; return 1;")]
    [InlineData("let q = Map {{ \"x\": Map {{ \"a\": " + Ok + ", \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }} }}; return 1;")]
    // 8: a merge whose results join has its control's type, so a later use reports as the control's.
    [InlineData("let q = Map {{ \"a\": [Quad {{ A: o, B: {0}, C: r, D: r }}] }}; let z = q.Nope; return z;")]
    [InlineData("let q = [[Quad {{ A: o, B: {0}, C: r, D: r }}], [" + Ok + "]]; let z = q.Nope; return z;")]
    // 9: a read form and a generic holder keep item 2's output.
    [InlineData("let q = [" + Ok + ", Quad {{ A: o, B: {0}, C: f, D: f }}]; return Gl(q);")]
    [InlineData("let q = P2 {{ A: " + Ok + ", B: Quad {{ A: o, B: {0}, C: f, D: f }}, C: [1] }}; return 1;")]
    public void ARefusedResult_JoinsAsItsControl(string body)
    {
        var control = Analyze(Program(string.Format(body, "o")));
        var source = Program(string.Format(body, "u"));
        var pairs = new List<string>();
        for (var at = source.IndexOf("B: u", StringComparison.Ordinal); at >= 0; at = source.IndexOf("B: u", at + 1, StringComparison.Ordinal))
            pairs.Add(Key(DiagnosticCodes.DistinctAliasMixing, Place(source, at + 3), Sibling("OrderId", "UserId")));
        Assert.NotEmpty(pairs);
        Assert.Equal(Sorted([.. control.Select(Key), .. pairs]), Sorted(Analyze(source).Select(Key)));
    }

    /// <summary>
    /// Every holder of a refused result (a list, a <c>Some</c>, a list of lists) in every merge with
    /// no slot (a list, <c>if</c>, <c>match</c>, <c>table</c>, open map literal), beside a peer that
    /// agrees or a peer that is refused too, with and without an empty result (<c>[]</c>,
    /// <c>None</c>, <c>[[]]</c>), with the refused result first or last, the merge being the
    /// <c>let</c>'s value or inside a list, a <c>Some</c> or an open map literal that is, less the
    /// cells of <see cref="LeftOut"/>. Unread, the program gives its control's
    /// diagnostics and a TRULIC2093 at each sibling (criterion 1), except the cells of
    /// <see cref="Unjoined"/>, which are pinned to their output. Read by a function of the value's
    /// type, it gives the unread program's diagnostics less that program's join refusals and its
    /// refusal of the empty result, since the read gives the merge its type and it has no join
    /// (criterion 9, as item 2's rule judges the read form).
    /// </summary>
    [Theory]
    [MemberData(nameof(Holders))]
    public void AHolderOfARefusedResult_JoinsUnreadAndHasNoJoinRead(
        string merge, string holder, bool peerRefused, bool empty, bool refusedLast, string within, bool read)
    {
        const string refused = "Quad { A: o, B: u, C: r, D: r }";
        var peer = peerRefused ? "Quad { A: o, B: u, C: f, D: f }" : "Quad { A: o, B: o, C: r, D: r }";
        string Hold(string value) => holder switch
        {
            "list" => $"[{value}]",
            "some" => $"Some({value})",
            _ => $"[[{value}]]",
        };
        var none = holder switch { "list" => "[]", "some" => "None", _ => "[[]]" };
        List<string> results = refusedLast
            ? [Hold(peer), .. empty ? [none] : Array.Empty<string>(), Hold(refused)]
            : [Hold(refused), Hold(peer), .. empty ? [none] : Array.Empty<string>()];
        var merged = (merge, results.Count) switch
        {
            ("list", _) => $"[{string.Join(", ", results)}]",
            ("map", _) => $"Map {{ {string.Join(", ", results.Select((result, index) => $"\"{index}\": {result}"))} }}",
            ("if", 2) => $"if (b) {{ {results[0]} }} else {{ {results[1]} }}",
            ("if", _) => $"if (b) {{ {results[0]} }} else {{ if (o == o) {{ {results[1]} }} else {{ {results[2]} }} }}",
            ("match", 2) => $"match n {{ 1 => {results[0]}, _ => {results[1]} }}",
            ("match", _) => $"match n {{ 1 => {results[0]}, 2 => {results[1]}, _ => {results[2]} }}",
            (_, 2) => $"table (n) {{ (1) => {results[0]}, (_) => {results[1]} }}",
            _ => $"table (n) {{ (1) => {results[0]}, (2) => {results[1]}, (_) => {results[2]} }}",
        };
        var held = holder switch
        {
            "list" => "List<Quad<OrderId, RoomId>>",
            "some" => "Option<Quad<OrderId, RoomId>>",
            _ => "List<List<Quad<OrderId, RoomId>>>",
        };
        var mergeType = merge switch { "list" => $"List<{held}>", "map" => $"Map<String, {held}>", _ => held };
        var (value, type) = within switch
        {
            "list" => ($"[{merged}]", $"List<{mergeType}>"),
            "some" => ($"Some({merged})", $"Option<{mergeType}>"),
            "map" => ($"Map {{ \"x\": {merged} }}", $"Map<String, {mergeType}>"),
            _ => (merged, mergeType),
        };
        string Module(string body) => Header + $"private pure Rd(q: {type}): Integer {{ return 1; }}\n"
            + $"private pure F(o: OrderId, u: UserId, r: RoomId, f: FloorId, n: Integer, b: Boolean): Integer {{ {body} }}\n";
        var unread = Module($"let q = {value}; return 1;");
        if (!read)
        {
            var pairs = new List<string>();
            for (var at = unread.IndexOf("B: u", StringComparison.Ordinal); at >= 0; at = unread.IndexOf("B: u", at + 1, StringComparison.Ordinal))
                pairs.Add(Key(DiagnosticCodes.DistinctAliasMixing, Place(unread, at + 3), Sibling("OrderId", "UserId")));
            var clean = Sorted([.. Analyze(unread.Replace("B: u", "B: o", StringComparison.Ordinal)).Select(Key), .. pairs]);
            var actual = Analyze(unread);
            if (Unjoined.TryGetValue(Cell(merge, holder, peerRefused, empty, refusedLast, within), out var baseline))
            {
                // A cell that is not clean is pinned to its output and linked to its issue.
                Assert.Equal(1473, baseline.Issue);
                Assert.NotEqual(clean, Sorted(actual.Select(Key)));
                Assert.Equal(baseline.Output, string.Join(" ", Sorted(actual.Select(Brief))));
                return;
            }
            Assert.Equal(clean, Sorted(actual.Select(Key)));
            return;
        }
        Assert.Equal(
            Sorted(Analyze(unread).Where(diagnostic => !IsJoinRefusal(diagnostic) && !RefusesAnEmptyLetResult(diagnostic)).Select(Key)),
            Sorted(Analyze(Module($"let q = {value}; return Rd(q);")).Select(Key)));
    }

    public static IEnumerable<object[]> Holders() =>
        from merge in new[] { "list", "if", "match", "table", "map" }
        from holder in new[] { "list", "some", "nested" }
        from peerRefused in new[] { false, true }
        from empty in new[] { false, true }
        from refusedLast in new[] { false, true }
        from within in new[] { "let", "list", "some", "map" }
        from read in new[] { false, true }
        where !LeftOut(merge, peerRefused, empty, within, read)
        select new object[] { merge, holder, peerRefused, empty, refusedLast, within, read };

    /// <summary>
    /// The cells the grid leaves out, each giving the output it gave before #1473. Unread, an
    /// <c>if</c>, <c>match</c> or <c>table</c> as a map value whose results are all refused misses
    /// its control's refusal of the branch (a known limit in §3.3.1). Read, a map with an empty
    /// value inside a list or a <c>Some</c> keeps its refusal of the empty value, which the unread
    /// program's oracle leaves out.
    /// </summary>
    private static bool LeftOut(string merge, bool peerRefused, bool empty, string within, bool read) =>
        !read && peerRefused && within == "map" && merge is "if" or "match" or "table"
        || read && empty && merge == "map" && within is "list" or "some";

    private static string Cell(string merge, string holder, bool peerRefused, bool empty, bool refusedLast, string within) =>
        $"{merge} {holder} {(peerRefused ? "refused" : "agrees")} {(empty ? "empty" : "full")} {(refusedLast ? "last" : "first")} {within}";

    /// <summary>
    /// The unread cells that are not clean, each pinned to its issue and its output (code and
    /// column, on the line of <c>F</c>), as §3.3.1 records the limit: an <c>if</c>, <c>match</c>
    /// or <c>table</c> whose results are all refused and disagree, held in lists or <c>Some</c>s,
    /// beside an empty result, misses its control's join refusal (lists of lists), gives it at
    /// another result (<c>if</c> with the empty result before the last refused one), or misses the
    /// control's refusal of the empty result (<c>match</c> over <c>Some</c> or lists of lists, and
    /// over lists where the merge is inside a list or a <c>Some</c>). Open under #1473.
    /// </summary>
    private static readonly Dictionary<string, (int Issue, string Output)> Unjoined = new()
    {
        ["if list refused empty last let"] = (1473, "TRULIC2093@131 TRULIC2093@200 TRULIC2121@171 TRULIC2146@183"),
        ["if list refused empty last list"] = (1473, "TRULIC2093@132 TRULIC2093@201 TRULIC2146@184"),
        ["if list refused empty last some"] = (1473, "TRULIC2093@136 TRULIC2093@205 TRULIC2146@188"),
        ["if nested refused empty first let"] = (1473, "TRULIC2093@132 TRULIC2093@191"),
        ["if nested refused empty first list"] = (1473, "TRULIC2093@133 TRULIC2093@192"),
        ["if nested refused empty first some"] = (1473, "TRULIC2093@137 TRULIC2093@196"),
        ["if nested refused empty last let"] = (1473, "TRULIC2093@132 TRULIC2093@205"),
        ["if nested refused empty last list"] = (1473, "TRULIC2093@133 TRULIC2093@206"),
        ["if nested refused empty last some"] = (1473, "TRULIC2093@137 TRULIC2093@210"),
        ["if some refused empty last let"] = (1473, "TRULIC2093@135 TRULIC2093@210 TRULIC2146@189"),
        ["if some refused empty last list"] = (1473, "TRULIC2093@136 TRULIC2093@211 TRULIC2146@190"),
        ["if some refused empty last some"] = (1473, "TRULIC2093@140 TRULIC2093@215 TRULIC2146@194"),
        ["match list refused empty first list"] = (1473, "TRULIC2093@138 TRULIC2093@178 TRULIC2146@161"),
        ["match list refused empty first some"] = (1473, "TRULIC2093@142 TRULIC2093@182 TRULIC2146@165"),
        ["match list refused empty last list"] = (1473, "TRULIC2093@138 TRULIC2093@187 TRULIC2146@170"),
        ["match list refused empty last some"] = (1473, "TRULIC2093@142 TRULIC2093@191 TRULIC2146@174"),
        ["match nested refused empty first let"] = (1473, "TRULIC2093@138 TRULIC2093@180"),
        ["match nested refused empty first list"] = (1473, "TRULIC2093@139 TRULIC2093@181"),
        ["match nested refused empty first some"] = (1473, "TRULIC2093@143 TRULIC2093@185"),
        ["match nested refused empty last let"] = (1473, "TRULIC2093@138 TRULIC2093@191"),
        ["match nested refused empty last list"] = (1473, "TRULIC2093@139 TRULIC2093@192"),
        ["match nested refused empty last some"] = (1473, "TRULIC2093@143 TRULIC2093@196"),
        ["match some refused empty first let"] = (1473, "TRULIC2093@141 TRULIC2093@185 TRULIC2146@164"),
        ["match some refused empty first list"] = (1473, "TRULIC2093@142 TRULIC2093@186 TRULIC2146@165"),
        ["match some refused empty first some"] = (1473, "TRULIC2093@146 TRULIC2093@190 TRULIC2146@169"),
        ["match some refused empty last let"] = (1473, "TRULIC2093@141 TRULIC2093@196 TRULIC2146@175"),
        ["match some refused empty last list"] = (1473, "TRULIC2093@142 TRULIC2093@197 TRULIC2146@176"),
        ["match some refused empty last some"] = (1473, "TRULIC2093@146 TRULIC2093@201 TRULIC2146@180"),
        ["table nested refused empty first let"] = (1473, "TRULIC2093@142 TRULIC2093@186"),
        ["table nested refused empty first list"] = (1473, "TRULIC2093@143 TRULIC2093@187"),
        ["table nested refused empty first some"] = (1473, "TRULIC2093@147 TRULIC2093@191"),
        ["table nested refused empty last let"] = (1473, "TRULIC2093@142 TRULIC2093@199"),
        ["table nested refused empty last list"] = (1473, "TRULIC2093@143 TRULIC2093@200"),
        ["table nested refused empty last some"] = (1473, "TRULIC2093@147 TRULIC2093@204"),
    };

    /// <summary>The pinned cells are the ones the record names: each is a cell of the grid, and
    /// their number is exact.</summary>
    [Fact]
    public void TheUnjoinedCells_AreCellsOfTheGrid()
    {
        var cells = Holders().Select(row => Cell((string)row[0], (string)row[1], (bool)row[2], (bool)row[3], (bool)row[4], (string)row[5])).ToHashSet();
        Assert.All(Unjoined.Keys, key => Assert.Contains(key, cells));
        Assert.All(Unjoined.Values, baseline => Assert.Equal(1473, baseline.Issue));
        Assert.Equal(UnjoinedCount, Unjoined.Count);
    }

    private const int UnjoinedCount = 34;

    private static string Brief(Diagnostic diagnostic) => $"{diagnostic.Code}@{diagnostic.Location.Column}";

    /// <summary>A refusal of the join of a merge with no slot: a list literal that mixes types, the
    /// branches of an <c>if</c>, <c>match</c> or <c>table</c>, or the keys or values of a map that
    /// have no common type.</summary>
    private static bool IsJoinRefusal(Diagnostic diagnostic) =>
        diagnostic.Message.StartsWith("List literal mixes ", StringComparison.Ordinal)
        || diagnostic.Message.StartsWith("The branches of this ", StringComparison.Ordinal)
        || diagnostic.Message.StartsWith("the keys of this map are ", StringComparison.Ordinal)
        || diagnostic.Message.StartsWith("the values of this map are ", StringComparison.Ordinal);

    /// <summary>A refusal of an empty result that the merge's join leaves with no type: an empty
    /// list or <c>None</c> that no use types, as a <c>let</c>'s value or in a merge.</summary>
    private static bool RefusesAnEmptyLetResult(Diagnostic diagnostic) =>
        diagnostic.Message.StartsWith("An empty list literal here is the value of a `let`", StringComparison.Ordinal)
        || diagnostic.Message is "the type of `[]` cannot be inferred here" or "the type of `None` cannot be inferred here"
            or "the type of `[[]]` cannot be inferred here";

    /// <summary>The parameter with the sibling pair matches any type in the join: the pair is one
    /// TRULIC2093 and no join refusal, in either field order (criterion 4).</summary>
    [Theory]
    [InlineData("let q = [Quad { A: u, B: u, C: r, D: r }, Quad { A: o, B: u, C: r, D: r }]; return 1;")]
    [InlineData("let q = [Quad { A: u, B: u, C: r, D: r }, Quad { A: u, B: o, C: r, D: r }]; return 1;")]
    [InlineData("let q = [Quad { A: o, B: o, C: r, D: r }, Quad { A: o, B: u, C: r, D: r }]; return 1;")]
    // One holder deep: a list, a `Some`, and an `if` of lists, in both field orders.
    [InlineData("let q = [[Quad { A: u, B: u, C: r, D: r }], [Quad { A: o, B: u, C: r, D: r }]]; return 1;")]
    [InlineData("let q = [[Quad { A: u, B: u, C: r, D: r }], [Quad { A: u, B: o, C: r, D: r }]]; return 1;")]
    [InlineData("let q = [Some(Quad { A: u, B: u, C: r, D: r }), Some(Quad { A: o, B: u, C: r, D: r })]; return 1;")]
    [InlineData("let q = [Some(Quad { A: u, B: u, C: r, D: r }), Some(Quad { A: u, B: o, C: r, D: r })]; return 1;")]
    [InlineData("let q = if (b) { [Quad { A: u, B: u, C: r, D: r }] } else { [Quad { A: o, B: u, C: r, D: r }] }; return 1;")]
    [InlineData("let q = if (b) { [Quad { A: u, B: u, C: r, D: r }] } else { [Quad { A: u, B: o, C: r, D: r }] }; return 1;")]
    public void TheSiblingParameter_MatchesAnyTypeInTheJoin(string body) =>
        Assert.Equal([DiagnosticCodes.DistinctAliasMixing], Analyze(Program(body)).Select(diagnostic => diagnostic.Code));

    /// <summary>An empty list lands at the type its peer joins at, not at one read from a refused
    /// construction's syntax, so beside a list of that construction it gives no join refusal, read
    /// or unread: the pair is one TRULIC2093, as on item 2's head.</summary>
    [Theory]
    [InlineData("return 1;")]
    [InlineData("return Gll(q);")]
    public void AnEmptyListBesideARefusedResult_GivesNoJoinRefusal(string result) =>
        Assert.Equal([DiagnosticCodes.DistinctAliasMixing],
            Analyze(Program("let q = [[], [Quad { A: o, B: u, C: \"x\", D: \"y\" }]]; " + result)).Select(diagnostic => diagnostic.Code));

    /// <summary>With no sibling pair, a merge gives the join refusal it gives with each refused field
    /// fixed (<paramref name="fixes"/>, <c>old=&gt;new</c> separated by <c>|</c>) and the refusals
    /// each of <paramref name="results"/> gives as the value of its own <c>let</c>, at their places
    /// in the merge (criteria 5–7, and 10's guards).</summary>
    [Theory]
    // 5: a join refusal hides no slot refusal inside a result.
    [InlineData("let q = if (b) { Quad { A: o, B: o, C: 1, D: 2 } } else { " + Xc + " }; return 1;", Fix, Xc)]
    [InlineData("let q = [Quad { A: o, B: o, C: 1, D: 2 }, " + Xc + "]; return 1;", Fix, Xc)]
    [InlineData("let q = match n { 1 => Quad { A: o, B: o, C: 1, D: 2 }, _ => " + Xc + " }; return 1;", Fix, Xc)]
    [InlineData("let q = table (n) { (1) => Quad { A: o, B: o, C: 1, D: 2 }, (_) => " + Xc + " }; return 1;", Fix, Xc)]
    [InlineData("let q = match n { 1 => Quad { A: o, B: o, C: 1, D: 2 }, 2 => " + Xc + ", _ => Quad { A: o, B: o, C: r, D: r } }; return 1;", Fix, Xc)]
    [InlineData("let q = match n { 1 => " + Xc + ", 2 => Quad { A: o, B: o, C: 1, D: 2 }, _ => Quad { A: o, B: o, C: r, D: r } }; return 1;", Fix, Xc)]
    [InlineData("let q = if (b) { Quad { A: o, B: o, C: r, D: r } } else { if (o == o) { Quad { A: o, B: o, C: 1, D: 2 } } else { " + Xc + " } }; return 1;", Fix, Xc)]
    [InlineData("let q = match n { 1 => Quad { A: o, B: o, C: r, D: r }, 2 => Quad { A: o, B: o, C: 1, D: 2 }, _ => " + Xc + " }; return 1;", Fix, Xc)]
    // 5: a result is one level down, so an `if` that joins inside an `if` is one result, as the list form's inner list.
    [InlineData("let q = if (b) { Quad { A: o, B: o, C: r, D: r } } else { " + NestedIf + " }; return 1;", Fix, NestedIf)]
    [InlineData("let q = match n { 1 => Quad { A: o, B: o, C: r, D: r }, _ => " + NestedIf + " }; return 1;", Fix, NestedIf)]
    [InlineData("let q = [[Quad { A: o, B: o, C: r, D: r }], [" + OneInt + ", " + Xc + "]]; return 1;", Fix, "[" + OneInt + ", " + Xc + "]")]
    [InlineData("let q = [P2 { A: Quad { A: o, B: o, C: 1, D: 2 }, B: Quad { A: o, B: o, C: 1, D: 2 }, C: [1] }, " + Pf + "]; return 1;",
        "C: f, D: f=>C: r, D: r", Pf)]
    [InlineData("let q = [" + OneS + ", " + Xc + "]; return 1;", Fix + "|D: \"s\"=>D: 2", OneS + "|" + Xc)]
    // 5: a branch refusal of another code (TRULIC2147 different declarations, TRULIC2115 different types).
    [InlineData("let q = if (b) { " + Xc + " } else { P2 { A: 1, B: 2, C: [1] } }; return 1;", Fix, Xc)]
    [InlineData("let q = if (b) { " + Xc + " } else { 1 }; return 1;", Fix, Xc)]
    // 10: another rule's error at the disagreeing result's place is no join refusal.
    [InlineData("let q = if (b) { Quad { A: o, B: o, C: 1, D: 2 } } else { Quad { A: o, C: \"x\", D: f } }; return 1;", Fix,
        "Quad { A: o, C: \"x\", D: f }")]
    // 6: a slot refusal hides no join refusal (the map).
    [InlineData("let q = Map { \"a\": Quad { A: o, B: o, C: 1, D: 2 }, \"b\": " + Xc + " }; return 1;", Fix, Xc)]
    // 7: the same holds elsewhere in the statement.
    [InlineData("let q = W { X: [[Quad { A: o, B: o, C: 1, D: 2 }, Quad { A: o, B: o, C: \"x\", D: \"y\" }], [" + Xc + "]] }; return 1;", Fix, Xc)]
    // 10: results that join, and two statements, are unchanged.
    [InlineData("let q = if (b) { Quad { A: o, B: o, C: \"y\", D: \"z\" } } else { " + Xc + " }; return 1;", Fix, Xc)]
    [InlineData("let w = [Quad { A: o, B: o, C: 1, D: 2 }, Quad { A: o, B: o, C: \"x\", D: \"y\" }]; let q = " + Xc + "; return 1;", Fix, Xc)]
    public void AJoinRefusalAndASlotRefusal_HideNeitherOther(string body, string fixes, string results)
    {
        var source = Program(body);
        var expected = new List<string>();
        var joinAlone = source;
        var shifts = new List<(int At, int By)>();
        foreach (var fix in fixes.Split('|'))
        {
            var (old, fixedText) = (fix[..fix.IndexOf("=>", StringComparison.Ordinal)], fix[(fix.IndexOf("=>", StringComparison.Ordinal) + 2)..]);
            var at = joinAlone.IndexOf(old, StringComparison.Ordinal);
            Assert.True(at >= 0 && joinAlone.IndexOf(old, at + 1, StringComparison.Ordinal) < 0, old);
            joinAlone = joinAlone[..at] + fixedText + joinAlone[(at + old.Length)..];
            shifts.Add((at, fixedText.Length - old.Length));
        }
        foreach (var diagnostic in Analyze(joinAlone))
        {
            var index = Index(joinAlone, diagnostic);
            foreach (var (at, by) in Enumerable.Reverse(shifts))
                if (index > at) index -= by;
            expected.Add(Key(diagnostic.Code, Place(source, index), diagnostic.Message));
        }
        foreach (var result in results.Split('|'))
        {
            var at = source.IndexOf(result, StringComparison.Ordinal);
            Assert.True(at >= 0 && source.IndexOf(result, at + 1, StringComparison.Ordinal) < 0, result);
            var alone = Program($"let q = {result}; return 1;");
            var from = alone.IndexOf(result, StringComparison.Ordinal);
            expected.AddRange(Analyze(alone).Select(diagnostic =>
                Key(diagnostic.Code, Place(source, Index(alone, diagnostic) - from + at), diagnostic.Message)));
        }
        Assert.Equal(Sorted(expected.Distinct()), Sorted(Analyze(source).Select(Key)));
    }

    private const string Fix = "C: \"x\", D: f=>C: \"x\", D: \"y\"";
    private const string Pf = "P2 { A: Quad { A: o, B: o, C: r, D: r }, B: Quad { A: o, B: o, C: f, D: f }, C: [1] }";
    private const string OneS = "Quad { A: o, B: o, C: 1, D: \"s\" }";
    private const string OneInt = "Quad { A: o, B: o, C: \"x\", D: 1 }";
    private const string NestedIf = "if (o == o) { " + OneInt + " } else { " + Xc + " }";

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static string Sibling(string first, string second) =>
        $"sibling aliases `{first}` and `{second}` have no common type; widen each source with a base-annotated `let` before joining them";

    private static string Key(Diagnostic diagnostic) =>
        Key(diagnostic.Code, (diagnostic.Location.Line, diagnostic.Location.Column), diagnostic.Message);

    private static string Key(string code, (int Line, int Column) place, string message) =>
        $"{code} {place.Line}:{place.Column} {message}";

    private static List<string> Sorted(IEnumerable<string> keys) => [.. keys.Order(StringComparer.Ordinal)];

    /// <summary>The index in <paramref name="source"/> of the diagnostic's place.</summary>
    private static int Index(string source, Diagnostic diagnostic)
    {
        var index = 0;
        for (var line = 1; line < diagnostic.Location.Line; line++)
            index = source.IndexOf('\n', index) + 1;
        return index + diagnostic.Location.Column - 1;
    }

    /// <summary>The line and column of <paramref name="index"/> in <paramref name="source"/>.</summary>
    private static (int Line, int Column) Place(string source, int index) =>
        (source[..index].Count(c => c == '\n') + 1, index - source.LastIndexOf('\n', index - 1));
}
