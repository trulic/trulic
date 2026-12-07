using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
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
    // 8: an inner branch whose results disagree is two results, a refused one among them too.
    [InlineData("let q = if (b) {{ " + Ok + " }} else {{ if (o == o) {{ Quad {{ A: o, B: o, C: 1, D: \"s\" }} }} else {{ Quad {{ A: o, B: {0}, C: \"x\", D: f }} }} }}; return 1;")]
    [InlineData("let q = if (b) {{ " + Ok + " }} else {{ table (n) {{ (1) => Quad {{ A: o, B: o, C: 1, D: \"s\" }}, (_) => Quad {{ A: o, B: {0}, C: \"x\", D: f }} }} }}; return 1;")]
    [InlineData("let q = if (b) {{ " + Ok + " }} else {{ if (o == o) {{ Quad {{ A: o, B: {0}, C: 1, D: \"s\" }} }} else {{ Quad {{ A: o, B: o, C: \"x\", D: f }} }} }}; return 1;")]
    [InlineData("let q = match n {{ 1 => " + Ok + ", _ => if (o == o) {{ Quad {{ A: o, B: o, C: 1, D: \"s\" }} }} else {{ Quad {{ A: o, B: {0}, C: \"x\", D: f }} }} }}; return 1;")]
    // 1: an open map literal inside a list, a `Some` in a list, an `if` in a list or another map.
    [InlineData("let q = [Map {{ \"a\": " + Ok + ", \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }}]; return 1;")]
    [InlineData("let q = [Map {{ \"a\": " + Ok + ", \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }}, Map {{ \"a\": " + Ok + " }}]; return 1;")]
    [InlineData("let q = [Some(Map {{ \"a\": " + Ok + ", \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }})]; return 1;")]
    [InlineData("let q = [if (b) {{ Map {{ \"a\": " + Ok + ", \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }} }} else {{ Map {{ \"a\": " + Ok + " }} }}]; return 1;")]
    [InlineData("let q = Map {{ \"x\": Map {{ \"a\": " + Ok + ", \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }} }}; return 1;")]
    // 1: an empty open map literal beside a map that holds the refused construction in a list.
    [InlineData("let q = [Map {{ \"a\": [Quad {{ A: o, B: {0}, C: r, D: r }}] }}, Map {{ }}]; return 1;")]
    // 8: a map whose values join keeps the type its values have on their own, so a later use reports.
    [InlineData("let q = Map {{ \"a\": [Quad {{ A: o, B: {0}, C: r, D: r }}] }}; let z = q.Nope; return z;")]
    // 8: a map whose values are refused and disagree keeps its type for a later use.
    [InlineData("let q = Map {{ \"a\": [Quad {{ A: o, B: {0}, C: r, D: r }}], \"b\": [Quad {{ A: o, B: {0}, C: f, D: f }}] }}; let z = q.Nope; return z;")]
    [InlineData("let q = Map {{ \"a\": Some(Quad {{ A: o, B: {0}, C: r, D: r }}), \"b\": Some(Quad {{ A: o, B: {0}, C: f, D: f }}) }}; let z = q.Nope; return z;")]
    // 9: a read form and a generic holder keep item 2's output.
    [InlineData("let q = [" + Ok + ", Quad {{ A: o, B: {0}, C: f, D: f }}]; return Gl(q);")]
    [InlineData("let q = P2 {{ A: " + Ok + ", B: Quad {{ A: o, B: {0}, C: f, D: f }}, C: [1] }}; return 1;")]
    public void ARefusedResult_JoinsAsItsControl(string body)
    {
        var control = Analyze(Program(string.Format(body, "o")));
        var source = Program(string.Format(body, "u"));
        var pairs = Pairs(source);
        Assert.NotEmpty(pairs);
        Assert.Equal(Sorted([.. control.Select(Key), .. pairs]), Sorted(Analyze(source).Select(Key)));
    }

    /// <summary>
    /// Every holder of a refused result (a list, a <c>Some</c>, a list of lists) in every merge with
    /// no slot (a list, <c>if</c>, <c>match</c>, <c>table</c>, open map literal), beside a peer that
    /// agrees or a peer that is refused too, with and without an empty result (<c>[]</c>,
    /// <c>None</c>, <c>[[]]</c>), with the refused result first or last, the merge being the
    /// <c>let</c>'s value or inside a list, a <c>Some</c> or an open map literal that is. Unread, the
    /// program gives its control's diagnostics and a TRULIC2093 at each sibling (criterion 1). Read
    /// by a function of the value's type, it gives the unread program's diagnostics less that
    /// program's join refusals, since the read gives the merge its type and it has no join, and less
    /// its refusal of an empty result that the read types, which the read control does not refuse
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
            var pairs = Pairs(unread);
            Assert.Equal(Sorted([.. Analyze(unread.Replace("B: u", "B: o", StringComparison.Ordinal)).Select(Key), .. pairs]),
                Sorted(Analyze(unread).Select(Key)));
            return;
        }
        var readSource = Module($"let q = {value}; return Rd(q);");
        var readControl = Analyze(readSource.Replace("B: u", "B: o", StringComparison.Ordinal)).Select(Key).ToHashSet();
        Assert.Equal(
            Sorted(Analyze(unread).Where(diagnostic => !IsJoinRefusal(diagnostic)
                && !(RefusesAnEmptyLetResult(diagnostic) && !readControl.Contains(Key(diagnostic)))).Select(Key)),
            Sorted(Analyze(readSource).Select(Key)));
    }

    public static IEnumerable<object[]> Holders() =>
        from merge in new[] { "list", "if", "match", "table", "map" }
        from holder in new[] { "list", "some", "nested" }
        from peerRefused in new[] { false, true }
        from empty in new[] { false, true }
        from refusedLast in new[] { false, true }
        from within in new[] { "let", "list", "some", "map" }
        from read in new[] { false, true }
        select new object[] { merge, holder, peerRefused, empty, refusedLast, within, read };

    /// <summary>
    /// An <c>if</c>, <c>match</c> or <c>table</c> whose results are refused and disagree, bare or in
    /// lists or <c>Some</c>s beside an empty result, in each holder a merge with no slot can give it:
    /// a map value, alone or beside another entry; the field of a generic construction, alone,
    /// after a refused or an unrefused field that pins its parameter, or before a refused one; the
    /// field of a brace variant; an element of a list, a <c>Some</c> payload or an element of a list
    /// of <c>Some</c>s that is a <c>match</c> result beside an empty result; and two holders deep, a
    /// field in a list, a map or a <c>Some</c>, and a list, a <c>Some</c>, a map or another
    /// construction in a field. Unread, the program gives its control's diagnostics, whose codes are
    /// pinned, and a TRULIC2093 at each sibling. A stated limit (§3.3.1): where an earlier field pins
    /// the instance, the refusal of a list or <c>Some</c> result names the partial instance of the
    /// construction it holds.
    /// </summary>
    [Theory]
    [MemberData(nameof(InnerMerges))]
    public void AnInnerMergeInAHolder_JoinsAsItsControl(string holder, string inner)
    {
        const string first = "Quad { A: o, B: u, C: r, D: r }";
        const string second = "Quad { A: o, B: u, C: f, D: f }";
        const string ok = "Quad { A: o, B: o, C: r, D: r }";
        var merge = inner switch
        {
            "if" => $"if (b) {{ {first} }} else {{ {second} }}",
            "match" => $"match n {{ 1 => {first}, _ => {second} }}",
            "table" => $"table (n) {{ (1) => {first}, (_) => {second} }}",
            "match beside []" => $"match n {{ 1 => [{first}], 2 => [{second}], _ => [] }}",
            "match beside None" => $"match n {{ 1 => Some({first}), 2 => Some({second}), _ => None }}",
            _ => $"table (n) {{ (1) => [{first}], (2) => [{second}], (_) => [] }}",
        };
        var value = holder switch
        {
            "map" => $"Map {{ \"a\": {merge} }}",
            "map beside" => $"Map {{ \"a\": {merge}, \"b\": {ok} }}",
            "field" => $"W {{ X: {merge} }}",
            "field after a refused one" => $"W2 {{ X: {first}, Y: {merge} }}",
            "field after an unrefused one" => $"W2 {{ X: {ok}, Y: {merge} }}",
            "field before a refused one" => $"W2 {{ X: {merge}, Y: {first} }}",
            "brace variant" => $"Opt2.Has {{ V: {merge} }}",
            "list" => $"match n {{ 1 => [{merge}], _ => [] }}",
            "some" => $"match n {{ 1 => Some({merge}), _ => None }}",
            "list of some" => $"match n {{ 1 => [Some({merge})], _ => [] }}",
            "field in a list" => $"[W {{ X: {merge} }}]",
            "field in a map" => $"Map {{ \"a\": W {{ X: {merge} }} }}",
            "field in a some" => $"Some(W {{ X: {merge} }})",
            "list in a field" => $"W {{ X: [{merge}] }}",
            "some in a field" => $"W {{ X: Some({merge}) }}",
            "map in a field" => $"W {{ X: Map {{ \"a\": {merge} }} }}",
            _ => $"W {{ X: W {{ X: {merge} }} }}",
        };
        var source = Program($"let q = {value}; return 1;") + "shape W2<T> { X: T, Y: T }\nunion Opt2<T> { Has(V: T), Nil }\n";
        var pairs = Pairs(source);
        Assert.Equal(holder is "field after a refused one" or "field before a refused one" ? 3 : 2, pairs.Count);
        var control = Analyze(source.Replace("B: u", "B: o", StringComparison.Ordinal));
        Assert.Equal(ControlCodes(holder, inner), control.Select(diagnostic => diagnostic.Code).Order(StringComparer.Ordinal));
        var expected = control.ToList();
        // Where a slot judges a list or Some of a refused construction, the message names the
        // construction's partial instance (`List<Quad>`), the control its instance.
        Func<Diagnostic, string> key = holder.StartsWith("field after", StringComparison.Ordinal) && inner.Contains("beside", StringComparison.Ordinal)
            ? diagnostic => diagnostic.Code == DiagnosticCodes.DeclaredTypeMismatch ? Key(diagnostic.Code, (diagnostic.Location.Line, diagnostic.Location.Column), "") : Key(diagnostic)
            : Key;
        Assert.Equal(Sorted([.. expected.Select(key), .. pairs]), Sorted(Analyze(source).Select(key)));
    }

    /// <summary>
    /// A <c>Some</c> of a merge whose results include an empty one, beside <c>None</c>, in a
    /// <c>let</c> that the root names elsewhere: its control's refusal of that <c>None</c> is missing,
    /// the rest is the control's output and a TRULIC2093 at each sibling (a stated limit, §3.3.1).
    /// Where nothing names the <c>let</c>, the cell of <see cref="AnInnerMergeInAHolder_JoinsAsItsControl"/>
    /// gives that refusal too.
    /// </summary>
    [Theory]
    [InlineData("match n { 1 => [R], 2 => [RF], _ => [] }")]
    [InlineData("match n { 1 => Some(R), 2 => Some(RF), _ => None }")]
    [InlineData("table (n) { (1) => [R], (2) => [RF], (_) => [] }")]
    public void ASomeOfAMergeBesideNone_InANamedLet_MissesTheRefusalOfNone(string merge)
    {
        merge = merge.Replace("RF", "Quad { A: o, B: u, C: f, D: f }", StringComparison.Ordinal)
            .Replace("R]", "Quad { A: o, B: u, C: r, D: r }]", StringComparison.Ordinal)
            .Replace("R)", "Quad { A: o, B: u, C: r, D: r })", StringComparison.Ordinal);
        var source = Program($"let q = match n {{ 1 => Some({merge}), _ => None }}; let z = q; return 1;");
        var control = Analyze(source.Replace("B: u", "B: o", StringComparison.Ordinal));
        var none = source.LastIndexOf("None", StringComparison.Ordinal);
        Assert.Contains(control, diagnostic => Index(source, diagnostic) == none);
        Assert.Equal(Sorted([.. control.Where(diagnostic => Index(source, diagnostic) != none).Select(Key), .. Pairs(source)]),
            Sorted(Analyze(source).Select(Key)));
    }

    /// <summary>
    /// An <c>if</c> whose results are refused and disagree, bare or held in a list, a <c>Some</c>,
    /// a map or a construction, as a field of a generic shape or a brace variant declared at
    /// <c>T</c>, <c>List&lt;T&gt;</c>, <c>Option&lt;T&gt;</c> or <c>Map&lt;String, T&gt;</c> (its results
    /// wrapped to match), alone, or before or after a field at <c>T</c> that holds a refused or an
    /// unrefused construction the same way. Unread, the program gives its control's diagnostics and
    /// a TRULIC2093 at each sibling: a shape's field that is the branch leaves the instance to the
    /// other field, as the control's first evidence does, and a held branch or a brace variant's
    /// field gives no evidence. A field declared at a container holds the merge bare or in that
    /// container. Two stated limits (§3.3.1) leave the TRULIC2093s alone: where the other field
    /// holds the refused construction in a list, a <c>Some</c>, a map or a construction, it has no
    /// type here, so nothing pins the instance its control pins; and a shape's field that holds
    /// the merge in the list, <c>Some</c> or map its declared type is, alone or before the other
    /// field, misses the control's TRULIC2157.
    /// </summary>
    [Theory]
    [MemberData(nameof(FieldsBesideAnother))]
    public void ARefusedJoinInAFieldBesideAnother_JoinsAsItsControl(string kind, string declared, string held, string other, bool first)
    {
        string Held(string value) => held switch
        {
            "bare" => value,
            "list" => $"[{value}]",
            "some" => $"Some({value})",
            "map" => $"Map {{ \"a\": {value} }}",
            _ => $"W {{ X: {value} }}",
        };
        string Declared(string value) => declared switch
        {
            "T" => value,
            "List<T>" => $"[{value}]",
            "Option<T>" => $"Some({value})",
            _ => $"Map {{ \"a\": {value} }}",
        };
        var merge = Held($"if (b) {{ {Declared("Quad { A: o, B: u, C: r, D: r }")} }} else {{ {Declared("Quad { A: o, B: u, C: f, D: f }")} }}");
        var peer = Held(other == "refused" ? "Quad { A: o, B: u, C: r, D: r }" : "Quad { A: o, B: o, C: r, D: r }");
        var fields = other == "none" ? $"Y: {merge}" : first ? $"Y: {merge}, X: {peer}" : $"X: {peer}, Y: {merge}";
        var value = (kind, other) switch
        {
            ("shape", "none") => $"S1 {{ {fields} }}",
            ("variant", "none") => $"V1.One {{ {fields} }}",
            ("shape", _) => $"S2 {{ {fields} }}",
            _ => $"V2.Two {{ {fields} }}",
        };
        var source = Program($"let q = {value}; return 1;") + $"shape S1<T> {{ Y: {declared} }}\nshape S2<T> {{ X: T, Y: {declared} }}\n"
            + $"union V1<T> {{ One(Y: {declared}), Nil1 }}\nunion V2<T> {{ Two(X: T, Y: {declared}), Nil2 }}\n";
        var control = Analyze(source.Replace("B: u", "B: o", StringComparison.Ordinal));
        Assert.NotEmpty(control);
        var unpinned = other == "refused" && held != "bare" || kind == "shape" && other != "refused" && first && held == Wrapper(declared);
        Assert.Equal(Sorted([.. (unpinned ? [] : control).Select(Key), .. Pairs(source)]), Sorted(Analyze(source).Select(Key)));
    }

    public static IEnumerable<object[]> FieldsBesideAnother() =>
        from kind in new[] { "shape", "variant" }
        from declared in new[] { "T", "List<T>", "Option<T>", "Map<String, T>" }
        from held in new[] { "bare", "list", "some", "map", "construction" }
        where declared == "T" || held == "bare" || held == Wrapper(declared)
        from other in new[] { "none", "refused", "unrefused" }
        from first in other == "none" ? new[] { true } : new[] { true, false }
        select new object[] { kind, declared, held, other, first };

    /// <summary>
    /// Beside a field that is such a merge, a field whose value, or an item in its list or
    /// <c>Some</c>, has no type for a sibling refusal (a member read off a refused construction)
    /// keeps the construction's unpinned note away, also where the field's written type gives the
    /// list its type: the TRULIC2093s stand alone, and the control's TRULIC2123 at the member is
    /// missed (a stated limit, §3.3.1).
    /// </summary>
    [Theory]
    [InlineData("WN { X: if (b) { R } else { RF }, N: [R.Nope] }")]
    [InlineData("WN { X: if (b) { R } else { RF }, N: [[R, OK].Nope] }")]
    [InlineData("WN { X: if (b) { R } else { RF }, N: [Map { \"a\": R }.Count] }")]
    [InlineData("WO { X: if (b) { R } else { RF }, O: Some(R.Nope) }")]
    [InlineData("WI { X: if (b) { R } else { RF }, I: R.Nope }")]
    public void AFieldWithATypelessItem_KeepsTheUnpinnedNoteAway(string value)
    {
        var source = Program("let q = " + value.Replace("RF", "Quad { A: o, B: u, C: f, D: f }", StringComparison.Ordinal)
                .Replace("OK", "Quad { A: o, B: o, C: r, D: r }", StringComparison.Ordinal)
                .Replace("R ", "Quad { A: o, B: u, C: r, D: r } ", StringComparison.Ordinal)
                .Replace("R,", "Quad { A: o, B: u, C: r, D: r },", StringComparison.Ordinal)
                .Replace("R.", "Quad { A: o, B: u, C: r, D: r }.", StringComparison.Ordinal) + "; return 1;")
            + "shape WN<T> { X: T, N: List<Quad<OrderId, RoomId>> }\nshape WO<T> { X: T, O: Option<Integer> }\nshape WI<T> { X: T, I: Integer }\n";
        var control = Analyze(source.Replace("B: u", "B: o", StringComparison.Ordinal));
        Assert.Equal(DiagnosticCodes.UndeclaredMember, Assert.Single(control).Code);
        Assert.Equal(Sorted(Pairs(source)), Sorted(Analyze(source).Select(Key)));
    }

    /// <summary>
    /// A refused merge nested in another merge's result (in a list or a <c>Some</c> beside an empty
    /// result, or beside <c>[OK]</c>, or in a construction's field there), held bare, in a list, a
    /// <c>Some</c>, a map, a construction, a brace variant or a branch, at a field declared at a list or
    /// <c>Option</c> of <c>T</c> before or after the pinning field, or read straight off; and the
    /// written-type fields and container fields. Each cell gives its control's output and
    /// the TRULIC2093s (<c>c</c>), or its output as before: the TRULIC2093s alone (<c>p</c>), with the
    /// empty result's own TRULIC2157 (<c>e</c>), or with TRULIC2147 at each <c>f</c> (<c>f</c>). Where a
    /// refused merge is both in a construction's field and in another merge's result, it joins as
    /// before, and a stated limit (§3.3.1) names it; so does a construction with such a field,
    /// or a field with a result outside the container it declares, beside a field whose join its
    /// control refuses. The stated limits that give neither are pinned to their output: the control
    /// less its lambda parameter's TRULIC2157 (<c>l</c>), the control's first refusal alone
    /// (<c>1</c>), or TRULIC2157 at a brace variant's merge (<c>u</c>). Each cell that does not give
    /// its control's output carries its issue as data and differs from that output, so a cell a fix
    /// brings to the control fails until its entry is retired; <see cref="TheNestedMergeCells_KeepTheirPopulation"/>
    /// pins each family's count by mode.
    /// </summary>
    [Theory]
    [MemberData(nameof(NestedMergeCells))]
    public void ANestedMerge_JoinsAsItsControlOrAsBefore(string family, string name, string body, string mode, int? issue)
    {
        var source = Program(body.Replace("RF", "Quad { A: o, B: u, C: f, D: f }", StringComparison.Ordinal)
                .Replace("OK", "Quad { A: o, B: o, C: r, D: r }", StringComparison.Ordinal)
                .Replace("R ", "Quad { A: o, B: u, C: r, D: r } ", StringComparison.Ordinal)
                .Replace("R]", "Quad { A: o, B: u, C: r, D: r }]", StringComparison.Ordinal)
                .Replace("R,", "Quad { A: o, B: u, C: r, D: r },", StringComparison.Ordinal)
                .Replace("R.", "Quad { A: o, B: u, C: r, D: r }.", StringComparison.Ordinal)
                .Replace("R)", "Quad { A: o, B: u, C: r, D: r })", StringComparison.Ordinal))
            + "shape W2<T> { X: T, Y: T }\nunion Opt2<T> { Has(V: T), Nil }\nshape WL<T> { X: T, L: List<T> }\nshape WO<T> { X: T, O: Option<T> }\n"
            + "shape WN<T> { X: T, N: List<Quad<OrderId, RoomId>> }\nshape WMQ<T> { X: T, M: Map<String, Quad<OrderId, RoomId>> }\n"
            + "shape WWQ<T> { X: T, C: W<Quad<OrderId, RoomId>> }\nshape WM<T> { X: T, M: Map<String, T> }\nshape W3<T> { X: T, Y: T, Z: T }\n"
            + "union U7<T> { Seven(X: T, N: List<Quad<OrderId, RoomId>>), Empty7 }\n"
            + "union U9<T> { Nine(X: T, N: List<Quad<OrderId, RoomId>>, M: Map<String, Quad<OrderId, RoomId>>), Empty9 }\n"
            + (mode == "u" ? "shape WU<T> { X: T, U: U5<T> }\nunion U5<T> { Five(L: List<T>), Empty5 }\n" : "");
        var line = source.IndexOf("private pure F(", StringComparison.Ordinal);
        var empty = source.Contains("None", StringComparison.Ordinal) ? "None" : "[]";
        var at = source.LastIndexOf(empty, StringComparison.Ordinal);
        var refused = source.IndexOf("C: f", line, StringComparison.Ordinal);
        const string slot = "`f` is `FloorId`, and this slot is `RoomId`: an alias converts to its base, never to another alias";
        var control = Analyze(source.Replace("B: u", "B: o", StringComparison.Ordinal));
        List<string> extra = mode switch
        {
            "c" => [.. control.Select(Key)],
            "l" => [.. control.Where(diagnostic => !diagnostic.Message.Contains("lambda parameter", StringComparison.Ordinal)).Select(Key)],
            "1" => [.. control.OrderBy(diagnostic => (diagnostic.Location.Line, diagnostic.Location.Column)).Take(1).Select(Key)],
            "u" => [.. control.Where(diagnostic => diagnostic.Code == DiagnosticCodes.BoundaryParserUnsupportedType).Select(Key),
                Key(DiagnosticCodes.TypeNotInferred, Place(source, source.IndexOf("if (b)", line, StringComparison.Ordinal)), "the branches of this `if` share no type")],
            "e" => [Key(DiagnosticCodes.TypeNotInferred, Place(source, at), $"the type of `{empty}` cannot be inferred here")],
            "f" => [Key(DiagnosticCodes.DeclaredTypeMismatch, Place(source, refused + 3), slot), Key(DiagnosticCodes.DeclaredTypeMismatch, Place(source, refused + 9), slot)],
            _ => [],
        };
        Assert.False(string.IsNullOrEmpty(family) || string.IsNullOrEmpty(name));
        var actual = Sorted(Analyze(source).Select(Key));
        Assert.Equal(Sorted([.. extra, .. Pairs(source)]), actual);
        if (mode == "c")
        {
            Assert.Null(issue);
            return;
        }
        Assert.Equal(1473, issue);
        Assert.NotEqual(Sorted([.. control.Select(Key), .. Pairs(source)]), actual);
    }

    /// <summary>The cells of <see cref="ANestedMerge_JoinsAsItsControlOrAsBefore"/>, counted by family
    /// and mode, so that a dropped row or a changed mode cannot pass silently, with one name each.</summary>
    [Fact]
    public void TheNestedMergeCells_KeepTheirPopulation()
    {
        var cells = NestedMergeCells().Select(cell => (Family: (string)cell[0]!, Name: (string)cell[1]!, Mode: (string)cell[3]!)).ToList();
        Assert.Equal(cells.Count, cells.Select(cell => cell.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            ["beside 1 1", "beside c 5", "beside e 12", "beside l 3", "beside p 8", "beside u 1",
             "field c 1", "field p 8",
             "grid c 31", "grid e 14", "grid f 1", "grid p 26"],
            cells.GroupBy(cell => $"{cell.Family} {cell.Mode}").Select(group => $"{group.Key} {group.Count()}")
                .Order(StringComparer.Ordinal));
    }

    public static IEnumerable<object?[]> NestedMergeCells()
    {
        const string inner = "if (b) { R } else { RF }";
        // Each row: the outer merge, its kind, the mode of each holder in the order below, and the
        // issue each holder that does not give its control's output resolves to.
        (string Name, string Outer, string Kind, string Modes, int Issue)[] outers =
        [
            ("iflist", "if (b) { [I] } else { [] }", "list", "c c c c e p c p c e p p", 1473),
            ("ifsome", "if (b) { Some(I) } else { None }", "some", "c c c c e p c p c e p e", 1473),
            ("matchlist", "match n { 1 => [I], _ => [] }", "list", "c c c c e p c p c e e e", 1473),
            ("iflistok", "if (b) { [I] } else { [OK] }", "list", "c c c c p f c p c p p c", 1473),
            ("ifwlist", "if (b) { [W { X: I }] } else { [] }", "list", "p p p p e c p p c e c p", 1473),
            ("ifwsome", "if (b) { Some(W { X: I }) } else { None }", "some", "p p p p e c p p c e c e", 1473),
        ];
        foreach (var (name, template, kind, modes, issue) in outers)
        {
            var o = template.Replace("I", inner, StringComparison.Ordinal);
            var (shape, field) = kind == "list" ? ("WL", "L") : ("WO", "O");
            string[] bodies =
            [
                $"let q = {o}; return 1;",
                $"let q = [{o}]; return 1;",
                $"let q = Some({o}); return 1;",
                $"let q = Map {{ \"a\": {o} }}; return 1;",
                $"let q = W {{ X: {o} }}; return 1;",
                $"let q = Opt2.Has {{ V: {o} }}; return 1;",
                $"let q = if (o == o) {{ {o} }} else {{ {o} }}; return 1;",
                $"let q = {shape} {{ {field}: {o}, X: OK }}; return 1;",
                $"let q = {shape} {{ X: OK, {field}: {o} }}; return 1;",
                $"let z = W {{ X: {o} }}.X; return 1;",
                $"let z = Map {{ \"a\": {o} }}.Count; return 1;",
                kind == "list" ? $"let z = ({o}).Length; return 1;" : $"let z = W {{ X: W {{ X: {o} }} }}.X.X; return 1;",
            ];
            var mode = modes.Split(' ');
            if (bodies.Length != mode.Length) throw new InvalidOperationException($"{name}: {mode.Length} modes for {bodies.Length} holders");
            for (var i = 0; i < bodies.Length; i++)
                yield return ["grid", $"{name}-{i}", bodies[i], mode[i], mode[i] == "c" ? null : issue];
        }
        // The written-type fields and container fields; each row carries its mode and its issue.
        (string Name, string Body, string Mode, int? Issue)[] fields =
        [
            ("wn-branch", "let q = WN { X: if (b) { R } else { RF }, N: if (b) { [R.Nope] } else { [] } }; return 1;", "p", 1473),
            ("wmq-map", "let q = WMQ { X: if (b) { R } else { RF }, M: Map { \"a\": R.Nope } }; return 1;", "p", 1473),
            ("wwq-w", "let q = WWQ { X: if (b) { R } else { RF }, C: W { X: R.Nope } }; return 1;", "p", 1473),
            ("wl-bare", "let q = WL { L: if (b) { R } else { RF }, X: OK }; return 1;", "p", 1473),
            ("wo-bare", "let q = WO { O: if (b) { R } else { RF }, X: OK }; return 1;", "p", 1473),
            ("wm-bare", "let q = WM { M: if (b) { R } else { RF }, X: OK }; return 1;", "p", 1473),
            ("wl-match", "let q = WL { L: match n { 1 => R, _ => RF }, X: OK }; return 1;", "p", 1473),
            ("wl-mixed", "let q = WL { L: if (b) { [R] } else { RF }, X: [OK] }; return 1;", "p", 1473),
            ("wl-lists", "let q = WL { L: if (b) { [R] } else { [RF] }, X: OK }; return 1;", "c", null),
        ];
        foreach (var (name, body, mode, issue) in fields)
            yield return ["field", name, body, mode, issue];
        const string one = "if (b) { R } else { RF }", il = "if (b) { [R] } else { [RF] }", nl = $"if (b) {{ [{one}] }} else {{ [] }}";
        const string two = "if (b) { [R, RF] } else { [] }";
        (string Name, string Body, string Mode, int? Issue)[] beside =
        [
            ("nl-il", $"let q = W2 {{ X: {nl}, Y: {il} }}; return 1;", "e", 1473),
            ("nm-il", $"let q = W2 {{ X: match n {{ 1 => [{one}], _ => [] }}, Y: {il} }}; return 1;", "e", 1473),
            ("ns-ifsomes", $"let q = W2 {{ X: if (b) {{ Some({one}) }} else {{ None }}, Y: if (b) {{ Some(R) }} else {{ Some(RF) }} }}; return 1;", "e", 1473),
            ("ntable-il", $"let q = W2 {{ X: table (n) {{ (1) => [{one}], (_) => [] }}, Y: {il} }}; return 1;", "e", 1473),
            ("nl-listi", $"let q = W2 {{ X: {nl}, Y: [{one}] }}; return 1;", "e", 1473),
            ("w3-nl-ok-il", $"let q = W3 {{ X: {nl}, Y: [OK], Z: {il} }}; return 1;", "e", 1473),
            ("nl-il-named", $"let q = W2 {{ X: {nl}, Y: {il} }}; let z = q.X; return 1;", "e", 1473),
            ("il-nl", $"let q = W2 {{ X: {il}, Y: {nl} }}; return 1;", "p", 1473),
            ("wnl-wil", $"let q = W2 {{ X: W {{ X: {nl} }}, Y: W {{ X: {il} }} }}; return 1;", "p", 1473),
            ("nl-wil", $"let q = W2 {{ X: {nl}, Y: W {{ X: {il} }} }}; return 1;", "e", 1473),
            ("wil-wnl", $"let q = W2 {{ X: W {{ X: {il} }}, Y: W {{ X: {nl} }} }}; return 1;", "p", 1473),
            ("letlist-ok", "let a = [OK]; let q = WL { L: if (b) { a } else { [RF] }, X: OK }; return 1;", "c", null),
            ("method-ok", "let q = WL { L: if (b) { [OK].map(x => x) } else { [RF] }, X: OK }; return 1;", "c", null),
            ("member-ok", "let q = WL { L: if (b) { W { X: [OK] }.X } else { [RF] }, X: OK }; return 1;", "c", null),
            ("wo-let-ok", "let a = Some(OK); let q = WO { O: if (b) { a } else { Some(RF) }, X: OK }; return 1;", "c", null),
            ("wm-let-ok", "let a = Map { \"a\": OK }; let q = WM { M: if (b) { a } else { Map { \"a\": RF } }, X: OK }; return 1;", "c", null),
            ("nested-bare-ok", "let q = WL { L: if (b) { if (b) { R } else { R } } else { [RF] }, X: OK }; return 1;", "p", 1473),
            ("il-two", $"let q = W2 {{ X: {il}, Y: {two} }}; return 1;", "p", 1473),
            ("il-empty-r", $"let q = W2 {{ X: {il}, Y: if (b) {{ [] }} else {{ [R] }} }}; return 1;", "p", 1473),
            ("two-il", $"let q = W2 {{ X: {two}, Y: {il} }}; return 1;", "e", 1473),
            ("two-listi", $"let q = W2 {{ X: {two}, Y: [{one}] }}; return 1;", "e", 1473),
            ("listlist-il", "let q = W2 { X: if (b) { [[R], [RF]] } else { [] }, Y: if (b) { [[R]] } else { [[RF]] } }; return 1;", "e", 1473),
            ("matchtwo-il", $"let q = W2 {{ X: match n {{ 1 => [R, RF], _ => [] }}, Y: {il} }}; return 1;", "e", 1473),
            ("u7-nope", $"let q = U7.Seven {{ X: {one}, N: if (b) {{ [R.Nope] }} else {{ [] }} }}; return 1;", "p", 1473),
            ("u9-nope", $"let q = U9.Nine {{ X: {one}, N: [], M: Map {{ \"a\": R.Nope }} }}; return 1;", "p", 1473),
            ("wu", $"let q = WU {{ U: U5.Five {{ L: {il} }}, X: OK }}; return 1;", "u", 1473),
            ("map-filter", $"let z = Map {{ \"a\": {one} }}.filter(kv => true); return 1;", "l", 1473),
            ("list-nl-map", $"let z = [{nl}].map(x => 1); return 1;", "l", 1473),
            ("nl-map", $"let z = ({nl}).map(x => 1); return 1;", "l", 1473),
            ("map-i-nw", $"let q = Map {{ \"a\": {one}, \"b\": if (b) {{ W {{ X: {one} }} }} else {{ W {{ X: R }} }} }}; return 1;", "1", 1473),
        ];
        foreach (var (name, body, mode, issue) in beside)
            yield return ["beside", name, body, mode, issue];
    }

    /// <summary>The holder a field declared at <paramref name="declared"/> takes, beside <c>T</c>.</summary>
    private static string Wrapper(string declared) =>
        declared switch { "List<T>" => "list", "Option<T>" => "some", "Map<String, T>" => "map", _ => "" };

    /// <summary>
    /// A member read straight off a merge whose results are refused and disagree, or off a
    /// construction or a map that holds one or a map of refused constructions in a field or an
    /// entry, bare or in a list, takes the merge or the map as read: the holder keeps its type, and
    /// no refusal of the merge or the holder stands in for the member read. The read's own
    /// TRULIC2123 is missed (<c>none</c>), or lands at the next member, <c>C</c> (a stated limit,
    /// §3.3.1). A holder in a list, in a callback, or at a method's receiver is not read straight
    /// off: it gives its control's output (<c>control</c>).
    /// </summary>
    [Theory]
    [InlineData("let z = W { X: if (b) { R } else { RF } }.X; return 1;", "none")]
    [InlineData("return (if (b) { R } else { RF }).A;", "none")]
    [InlineData("let z = Map { \"a\": if (b) { R } else { RF } }.Count; return 1;", "none")]
    [InlineData("let z = W { X: [if (b) { R } else { RF }] }.X.Length; return 1;", "none")]
    [InlineData("let z = W { X: Map { \"a\": R, \"b\": RF } }.X; return 1;", "none")]
    [InlineData("return W { X: Map { \"a\": R, \"b\": RF } }.X.Count;", "none")]
    [InlineData("let z = W { X: [Map { \"a\": R, \"b\": RF }] }.X; return 1;", "none")]
    [InlineData("let z = W { X: Map { \"a\": [R], \"b\": [RF] } }.X; return 1;", "none")]
    [InlineData("return (if (b) { W { X: OK } } else { W { X: if (b) { R } else { RF } } }).X;", "none")]
    [InlineData("return W { X: match n { 1 => R, _ => RF } }.X.C;", "C")]
    [InlineData("return W2 { X: R, Y: if (b) { R } else { RF } }.X.C;", "C")]
    [InlineData("let z = [W { X: if (b) { R } else { RF } }].Length; return 1;", "control")]
    [InlineData("let z = [1].map(x => W { X: if (b) { R } else { RF } }).Length; return 1;", "control")]
    [InlineData("let z = [W { X: if (b) { R } else { RF } }].map(w => 1); return 1;", "control")]
    [InlineData("let z = [Opt2.Has { V: if (b) { R } else { RF } }].Length; return 1;", "control")]
    [InlineData("let z = [match n { 1 => [R], 2 => [RF], _ => [] }].Length; return 1;", "control")]
    public void AMemberReadOffAnUnreadHolder_KeepsItsType(string body, string expected)
    {
        var source = Program(body.Replace("RF", "Quad { A: o, B: u, C: f, D: f }", StringComparison.Ordinal)
            .Replace("OK", "Quad { A: o, B: o, C: r, D: r }", StringComparison.Ordinal)
            .Replace("R ", "Quad { A: o, B: u, C: r, D: r } ", StringComparison.Ordinal)
            .Replace("R,", "Quad { A: o, B: u, C: r, D: r },", StringComparison.Ordinal)
            .Replace("R]", "Quad { A: o, B: u, C: r, D: r }]", StringComparison.Ordinal))
            + "shape W2<T> { X: T, Y: T }\nunion Opt2<T> { Has(V: T), Nil }\n";
        var control = Analyze(source.Replace("B: u", "B: o", StringComparison.Ordinal));
        if (expected == "none") Assert.Equal(DiagnosticCodes.UndeclaredMember, Assert.Single(control).Code);
        var extra = expected switch
        {
            "control" => [.. control.Select(Key)],
            "C" => [Key(DiagnosticCodes.UndeclaredMember, Place(source, source.LastIndexOf(".C", StringComparison.Ordinal) + 1),
                "Member 'C' is not declared for this value")],
            _ => new List<string>(),
        };
        Assert.Equal(Sorted([.. extra, .. Pairs(source)]), Sorted(Analyze(source).Select(Key)));
    }

    /// <summary>The codes the control of a cell of <see cref="AnInnerMergeInAHolder_JoinsAsItsControl"/>
    /// gives: the refusal of the merge or its empty result where the holder keeps it, the
    /// construction's unpinned instance where a field holds it first, the slot refusals where an
    /// earlier field pins the instance, and an empty result beside the holder.</summary>
    private static string[] ControlCodes(string holder, string inner)
    {
        const string join = DiagnosticCodes.TypeNotInferred, slot = DiagnosticCodes.DeclaredTypeMismatch;
        string[] codes = holder switch
        {
            "map" or "map beside" => [join],
            "field after a refused one" or "field after an unrefused one" => inner == "match beside []" || inner == "match beside None" ? [slot, slot, join] : [slot, slot],
            "list" or "list of some" => [DiagnosticCodes.ListLiteralNeedsElementType, join],
            "some" => [join, join],
            _ => [join],
        };
        return [.. codes.Order(StringComparer.Ordinal)];
    }

    public static IEnumerable<object[]> InnerMerges() =>
        from holder in new[]
        {
            "map", "map beside", "field", "field after a refused one", "field after an unrefused one", "field before a refused one",
            "brace variant", "list", "some", "list of some", "field in a list", "field in a map", "field in a some",
            "list in a field", "some in a field", "map in a field", "field in a field",
        }
        from inner in new[] { "if", "match", "table", "match beside []", "match beside None", "table beside []" }
        select new object[] { holder, inner };

    /// <summary>A refusal of the join of a merge with no slot: a list literal that mixes types, the
    /// branches of an <c>if</c>, <c>match</c> or <c>table</c> (also where they share no type), or
    /// the keys or values of a map that have no common type.</summary>
    private static bool IsJoinRefusal(Diagnostic diagnostic) =>
        diagnostic.Message.StartsWith("List literal mixes ", StringComparison.Ordinal)
        || diagnostic.Message.StartsWith("The branches of this ", StringComparison.Ordinal)
        || diagnostic.Message is "the branches of this `if` share no type" or "the arms of this `match` share no type"
            or "the rows of this `table` share no type"
        || diagnostic.Message.StartsWith("the keys of this map are ", StringComparison.Ordinal)
        || diagnostic.Message.StartsWith("the values of this map are ", StringComparison.Ordinal);

    /// <summary>A refusal of an empty result that the merge's join leaves with no type: an empty
    /// list or <c>None</c> that no use types, as a <c>let</c>'s value or in a merge.</summary>
    private static bool RefusesAnEmptyLetResult(Diagnostic diagnostic) =>
        diagnostic.Message.StartsWith("An empty list literal here is the value of a `let`", StringComparison.Ordinal)
        || diagnostic.Message is "the type of `[]` cannot be inferred here" or "the type of `None` cannot be inferred here"
            or "the type of `[[]]` cannot be inferred here";

    /// <summary>
    /// Two open map literals side by side in an outer merge (a list, an open map literal, an
    /// <c>if</c>, a <c>match</c>, a <c>table</c>): one holds the refused construction directly, in a
    /// list or in a <c>Some</c>, beside a map whose value agrees or is refused too. Unread, the
    /// program gives its control's diagnostics and a TRULIC2093 at each sibling: the outer join reads
    /// each map at its joined instance, not at the type its parts have alone, and gives no map a
    /// slot.
    /// </summary>
    [Theory]
    [MemberData(nameof(MapsSideBySide))]
    public void MapsSideBySide_JoinAsTheirControl(string outer, string holder, bool peerRefused)
    {
        var peer = peerRefused ? "Quad { A: o, B: u, C: f, D: f }" : "Quad { A: o, B: o, C: r, D: r }";
        string Map(string value) => holder switch
        {
            "list" => $"Map {{ \"a\": [{value}] }}",
            "some" => $"Map {{ \"a\": Some({value}) }}",
            _ => $"Map {{ \"a\": {value} }}",
        };
        var (first, second) = (Map("Quad { A: o, B: u, C: r, D: r }"), Map(peer));
        var merged = outer switch
        {
            "list" => $"[{first}, {second}]",
            "map" => $"Map {{ \"x\": {first}, \"y\": {second} }}",
            "if" => $"if (b) {{ {first} }} else {{ {second} }}",
            "match" => $"match n {{ 1 => {first}, _ => {second} }}",
            _ => $"table (n) {{ (1) => {first}, (_) => {second} }}",
        };
        var source = Program($"let q = {merged}; return 1;");
        var pairs = Pairs(source);
        var control = Analyze(source.Replace("B: u", "B: o", StringComparison.Ordinal));
        Assert.Equal(Sorted([.. control.Select(Key), .. pairs]), Sorted(Analyze(source).Select(Key)));
    }

    public static IEnumerable<object[]> MapsSideBySide() =>
        from outer in new[] { "list", "map", "if", "match", "table" }
        from holder in new[] { "list", "some", "direct" }
        from peerRefused in new[] { false, true }
        select new object[] { outer, holder, peerRefused };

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
    // An empty result of an inner branch beside the refused one lands at the outer join.
    [InlineData("let q = if (b) { Some([Quad { A: u, B: u, C: r, D: r }]) } else { if (o == o) { Some([Quad { A: o, B: u, C: r, D: r }]) } else { None } }; return 1;")]
    [InlineData("let q = if (b) { Some([Quad { A: u, B: u, C: r, D: r }]) } else { if (o == o) { Some([Quad { A: u, B: o, C: r, D: r }]) } else { None } }; return 1;")]
    [InlineData("let q = if (b) { [[Quad { A: u, B: u, C: r, D: r }]] } else { if (o == o) { [[Quad { A: o, B: u, C: r, D: r }]] } else { [[]] } }; return 1;")]
    public void TheSiblingParameter_MatchesAnyTypeInTheJoin(string body) =>
        Assert.Equal([DiagnosticCodes.DistinctAliasMixing], Analyze(Program(body)).Select(diagnostic => diagnostic.Code));

    /// <summary>A map whose values are refused constructions, or lists or <c>Some</c>s of them, that
    /// disagree, read at a slot of another type, gives its control's refusal of the map and a
    /// TRULIC2093 at each sibling, as the bare constructions do.</summary>
    [Theory]
    [InlineData("[Quad { A: o, B: {0}, C: r, D: r }]", "[Quad { A: o, B: {0}, C: f, D: f }]")]
    [InlineData("Some(Quad { A: o, B: {0}, C: r, D: r })", "Some(Quad { A: o, B: {0}, C: f, D: f })")]
    [InlineData("Quad { A: o, B: {0}, C: r, D: r }", "Quad { A: o, B: {0}, C: f, D: f }")]
    public void AMapOfRefusedValues_ReadAtAnotherSlot(string first, string second)
    {
        const string G = "private pure G(q: Quad<OrderId, RoomId>): Integer { return 1; }\n";
        string Read(string b) => Program($"let m = Map {{ \"a\": {first.Replace("{0}", b)}, \"b\": {second.Replace("{0}", b)} }}; return G(m);") + G;
        var control = Analyze(Read("o"));
        Assert.Equal([DiagnosticCodes.TypeNotInferred], control.Select(diagnostic => diagnostic.Code));
        var source = Read("u");
        var pairs = Pairs(source);
        Assert.Equal(Sorted([.. control.Select(Key), .. pairs]), Sorted(Analyze(source).Select(Key)));
    }

    /// <summary>A map whose values are refused and disagree, read inside a list, a <c>Some</c> or a
    /// <c>match</c>, read twice at one slot, or read through a <c>let</c> over its name at the slot
    /// its values fill, gives its control's refusal of the map and a TRULIC2093 at each sibling.
    /// Read through such a <c>let</c> at another slot, or at two slots, it keeps the slot refusal
    /// its control lacks (a stated limit, §3.3.1).</summary>
    [Theory]
    [InlineData("let m = [Map {{ \"a\": [Quad {{ A: o, B: {0}, C: r, D: r }}], \"b\": [Quad {{ A: o, B: {0}, C: f, D: f }}] }}]; return Gl(m);")]
    [InlineData("let m = Some(Map {{ \"a\": [Quad {{ A: o, B: {0}, C: r, D: r }}], \"b\": [Quad {{ A: o, B: {0}, C: f, D: f }}] }}); return Go(m);")]
    [InlineData("let m = Some(Map {{ \"a\": Some(Quad {{ A: o, B: {0}, C: r, D: r }}), \"b\": Some(Quad {{ A: o, B: {0}, C: f, D: f }}) }}); return Go(m);")]
    [InlineData("let m = match n {{ 1 => Map {{ \"a\": [Quad {{ A: o, B: {0}, C: r, D: r }}], \"b\": [Quad {{ A: o, B: {0}, C: f, D: f }}] }}, _ => Map {{ }} }}; return G(m);")]
    [InlineData("let m = Map {{ \"a\": [Quad {{ A: o, B: {0}, C: r, D: r }}], \"b\": [Quad {{ A: o, B: {0}, C: f, D: f }}] }}; return G(m) + G(m);")]
    [InlineData("let m = Map {{ \"a\": [Quad {{ A: o, B: {0}, C: r, D: r }}], \"b\": [Quad {{ A: o, B: {0}, C: f, D: f }}] }}; let c = m; return Gml(c);")]
    public void AMapOfRefusedValuesInAHolder_IsReadAsItsControl(string body)
    {
        const string Reads = "private pure G(q: Quad<OrderId, RoomId>): Integer { return 1; }\n"
            + "private pure Go(q: Option<Quad<OrderId, RoomId>>): Integer { return 1; }\n"
            + "private pure Gml(q: Map<String, List<Quad<OrderId, RoomId>>>): Integer { return 1; }\n";
        var control = Analyze(Program(string.Format(body, "o")) + Reads);
        Assert.NotEmpty(control);
        var source = Program(string.Format(body, "u")) + Reads;
        Assert.Equal(Sorted([.. control.Select(Key), .. Pairs(source)]), Sorted(Analyze(source).Select(Key)));
    }

    /// <summary>An unread chain of nested <c>if</c>s over refused results, with and without an empty
    /// result last, joins each branch's own results a number of times that grows with the chain's
    /// depth, not with its square: doubling the depth at most doubles the count, give or take the
    /// rounds of the walk.</summary>
    [Theory]
    [InlineData("[]")]
    [InlineData("[Quad { A: o, B: u, C: r, D: r }]")]
    public void ANestedChainOfBranches_JoinsEachBranchALinearNumberOfTimes(string last)
    {
        long Joins(int depth)
        {
            var chain = last;
            for (var k = depth; k > 0; k--)
                chain = $"if (n == {k}) {{ [Quad {{ A: o, B: u, C: {(k % 2 == 1 ? "r, D: r" : "f, D: f")} }}] }} else {{ {chain} }}";
            var audit = new Typer.SiteAudit();
            Typer.Audit = audit;
            try { Assert.NotEmpty(Analyze(Program($"let q = {chain}; return 1;"))); }
            finally { Typer.Audit = null; }
            return audit.Joins;
        }
        var (shallow, deep) = (Joins(20), Joins(40));
        Assert.InRange(deep, 1, 2 * shallow + 20);
    }

    /// <summary>A <c>let</c> whose map holds a value with no inferred type, read at a slot of another
    /// type, gives the value's TRULIC2157 and a refusal of the read that names the type the map holds,
    /// as the list form does.</summary>
    [Theory]
    [InlineData("Map { \"a\": [Box.Empty] }", "Map<String, List<Integer>>", "Map<String, List<Box>>")]
    [InlineData("[Box.Empty]", "List<Integer>", "List<Box>")]
    public void AnUninferredValueInALet_IsRefusedAtTheRead(string value, string slot, string named)
    {
        var source = "module Probe\nunion Box<T> {\n  Full(V: T)\n  Empty\n}\n"
            + $"private pure G(q: {slot}): Integer {{ return 1; }}\n"
            + $"private pure F(): Integer {{ let x = {value}; return G(x); }}\n";
        Assert.Equal(
            Sorted([
                Key(DiagnosticCodes.DeclaredTypeMismatch, Place(source, source.IndexOf("G(x)", StringComparison.Ordinal) + 2),
                    $"A value of type `{named}` cannot fill the `{slot}` slot required here by parameter 'q' of function 'G': "
                    + "it holds `Box` where `Integer` is required: one is a declared type and the other is built in, "
                    + $"and neither converts to the other. Pass a value of type `{slot}`, or declare the slot as `{named}`."),
                Key(DiagnosticCodes.TypeNotInferred, Place(source, source.IndexOf("Box.Empty", StringComparison.Ordinal)),
                    "cannot infer `T` of `Box` for `Box.Empty`: nothing here pins it. Write `Box<…>.Empty`, or use the value where a slot states its type"),
            ]),
            Sorted(Analyze(source).Select(Key)));
    }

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
    /// in the merge (criteria 5–7, and 10's guards). A result that is a branch joining through the
    /// merge (<paramref name="nestedJoin"/>) adds no join refusal of its own.</summary>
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
    // 5: an inner `if` or `table` whose own results disagree is two results too; it joins through
    // the outer `if`, which gives the one join refusal for both.
    [InlineData("let q = if (b) { Quad { A: o, B: o, C: r, D: r } } else { if (o == o) { " + OneS + " } else { " + Xc + " } }; return 1;",
        Fix, "if (o == o) { " + OneS + " } else { " + Xc + " }", true)]
    [InlineData("let q = if (b) { Quad { A: o, B: o, C: r, D: r } } else { table (n) { (1) => " + OneS + ", (_) => " + Xc + " } }; return 1;",
        Fix, "table (n) { (1) => " + OneS + ", (_) => " + Xc + " }", true)]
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
    public void AJoinRefusalAndASlotRefusal_HideNeitherOther(string body, string fixes, string results, bool nestedJoin = false)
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
            expected.AddRange(Analyze(alone).Where(diagnostic => !(nestedJoin && IsJoinRefusal(diagnostic))).Select(diagnostic =>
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

    /// <summary>The TRULIC2093 that each later sibling (<c>B: u</c>) in <paramref name="source"/> gives.</summary>
    private static List<string> Pairs(string source)
    {
        var pairs = new List<string>();
        for (var at = source.IndexOf("B: u", StringComparison.Ordinal); at >= 0; at = source.IndexOf("B: u", at + 1, StringComparison.Ordinal))
            pairs.Add(Key(DiagnosticCodes.DistinctAliasMixing, Place(source, at + 3), Sibling("OrderId", "UserId")));
        return pairs;
    }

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
