using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The evidence for a type parameter of a user-declared generic is judged as one set (§3.3.1,
/// #1473): each later argument that holds a sibling of an earlier distinct evidence type is
/// TRULIC2093 there, once for each parameter and each sibling pair, in a shape construction, a
/// brace variant, a call variant and a verify row of a generic union, whatever the argument
/// order. A row argument after the pin is evidence too, typed at its instantiated slot, and the
/// refusal hides no other refusal. Programs with no sibling pair in their evidence keep their
/// diagnostics.
/// </summary>
public class GenericEvidenceSetTests
{
    private const string Aliases = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\ntype RoomId: Integer\ntype FloorId: Integer\n";

    private const string Values = "private pure O(): OrderId { return 2; }\nprivate pure U(): UserId { return 3; }\n"
        + "private pure R(): RoomId { return 5; }\nprivate pure Fl(): FloorId { return 6; }\nprivate pure N(): Integer { return 4; }\n"
        + "private pure Os(): List<OrderId> { return [O()]; }\nprivate pure Us(): List<UserId> { return [U()]; }\n"
        + "private pure Ns(): List<Integer> { return [1]; }\nshape Pair<T> { A: T, B: T }\nshape Hold { A: Integer, B: Integer }\n";

    private const string Parameters = "o: OrderId, u: UserId, r: RoomId, f: FloorId, "
        + "ma: Map<OrderId, RoomId>, mb: Map<UserId, FloorId>, ra: Result<OrderId, RoomId>, rb: Result<UserId, FloorId>";

    private const string Constructions = "shape Quad<K, V> { A: K, B: K, C: V, D: V }\n"
        + "union Duo<K, V> { Both(A: K, B: K, C: V, D: V) }\nshape Triple<T> { A: T, B: T, C: T }\n"
        + "shape Two<K, V> { A: Result<K, V>, B: Result<K, V> }\n";

    /// <summary>A generic union with one parameter and a transition of the given parameters,
    /// and one verify row.</summary>
    private static string Box(string parameters, string row) =>
        "union Box<T> {\n  Empty\n  Full(V: T)\n  transitions {\n"
        + $"    Fill({parameters}): Empty => Full(x)\n    Swap(x: T, y: T): Full => Full(x)\n    verify \"r\" {{ {row} }}\n  }}\n}}\n";

    /// <summary>As <see cref="Box"/>, with two parameters.</summary>
    private static string Box2(string row) =>
        "union Box2<K, V> {\n  Empty\n  Full(X: K, Y: V)\n  transitions {\n"
        + $"    Fill(a: K, b: K, c: V, d: V): Empty => Full {{ X: a, Y: c }}\n"
        + $"    Swap(x: K, y: K, z: V): Full => Full {{ X: x, Y: z }}\n    verify \"r\" {{ {row} }}\n  }}\n}}\n";

    private static string Construction(string value) =>
        Aliases + Constructions + $"private pure F({Parameters}): Integer {{ let x = {value}; return 1; }}\n";

    private static string Sibling(string first, string second) =>
        $"sibling aliases `{first}` and `{second}` have no common type; widen each source with a base-annotated `let` before joining them";

    // A row argument after the pin is evidence.

    public static IEnumerable<object[]> RowOrders() =>
        from order in new[] { "nou", "nuo", "onu", "oun", "uno", "uon" }
        from stored in new[] { false, true }
        select new object[] { order, stored };

    [Theory]
    [MemberData(nameof(RowOrders))]
    public void ARowArgumentAfterThePin_IsEvidence(string order, bool stored)
    {
        string Spelled(char item) => (item, stored) switch
        {
            ('n', false) => "1",
            ('n', true) => "Ns()",
            ('o', false) => "O()",
            ('o', true) => "Os()",
            (_, false) => "U()",
            _ => "Us()",
        };
        var later = Math.Max(order.IndexOf('o'), order.IndexOf('u'));
        var arguments = order.Select((item, index) => (index == later ? "@@" : "") + Spelled(item)).ToArray();
        var marked = Aliases + Values
            + Box("x: T, y: T, z: T", $"Fill(Empty, {string.Join(", ", arguments)}) == Box.Full({Spelled(order[0])})");
        var first = order.IndexOf('o') < order.IndexOf('u') ? "OrderId" : "UserId";
        var second = first == "OrderId" ? "UserId" : "OrderId";
        Assert.Equal([AtMarker(marked, DiagnosticCodes.DistinctAliasMixing, Sibling(first, second))], Analyze(marked));
    }

    // A repeat of a sibling type is evidence too: each argument whose type is a sibling of an
    // earlier, different evidence type reports TRULIC2093, also when an earlier argument has
    // its type, in every order.

    public static IEnumerable<object[]> RepeatedSiblingOrders() =>
        from order in new[] { "ouu", "uou", "uuo", "uoo", "ouo", "oou" }
        from form in new[] { "row", "triple" }
        select new object[] { order, form };

    [Theory]
    [MemberData(nameof(RepeatedSiblingOrders))]
    public void ARepeatOfASiblingType_ReportsAtEachLaterArgument(string order, string form)
    {
        string Spelled(char item) => (item, form) switch
        {
            ('o', "row") => "O()",
            (_, "row") => "U()",
            ('o', _) => "o",
            _ => "u",
        };
        string Module(int marked)
        {
            var arguments = order.Select((item, index) => (index == marked ? "@@" : "") + Spelled(item)).ToArray();
            return form == "row"
                ? Aliases + Values + Box("x: T, y: T, z: T", $"Fill(Empty, {string.Join(", ", arguments)}) == Box.Full({Spelled(order[0])})")
                : Aliases + Constructions
                    + $"private pure F({Parameters}): Integer {{ let x = Triple {{ A: {arguments[0]}, B: {arguments[1]}, C: {arguments[2]} }}; return 1; }}\n";
        }
        var first = order[0] == 'o' ? "OrderId" : "UserId";
        var second = first == "OrderId" ? "UserId" : "OrderId";
        // An argument reports when an earlier argument has the other type.
        var expected = Enumerable.Range(0, order.Length)
            .Where(index => order[..index].Any(earlier => earlier != order[index]))
            .Select(index => AtMarker(Module(index), DiagnosticCodes.DistinctAliasMixing, Sibling(first, second)));
        Assert.Equal(OrderedByPlace(expected), OrderedByPlace(Analyze(Module(-1))));
    }

    // Each independent conflict reports.

    public static IEnumerable<object[]> QuadOrders() =>
        from fields in Permutations("ABCD")
        from form in new[] { "Quad", "Duo.Both" }
        select new object[] { fields, form };

    [Theory]
    [MemberData(nameof(QuadOrders))]
    public void EachParameterOfAConstruction_ReportsItsOwnConflict(string fields, string form)
    {
        var value = $"{form} {{ {string.Join(", ", fields.Select(field => $"{field}: {QuadValue(field)}"))} }}";
        var source = Construction(value);
        var keyLater = fields.IndexOf('A') < fields.IndexOf('B') ? 'B' : 'A';
        var valueLater = fields.IndexOf('C') < fields.IndexOf('D') ? 'D' : 'C';
        var expected = new[]
        {
            (fields.IndexOf(keyLater), At(source, $"{keyLater}: {QuadValue(keyLater)}", 3, DiagnosticCodes.DistinctAliasMixing,
                keyLater == 'B' ? Sibling("OrderId", "UserId") : Sibling("UserId", "OrderId"))),
            (fields.IndexOf(valueLater), At(source, $"{valueLater}: {QuadValue(valueLater)}", 3, DiagnosticCodes.DistinctAliasMixing,
                valueLater == 'D' ? Sibling("RoomId", "FloorId") : Sibling("FloorId", "RoomId"))),
        }.OrderBy(entry => entry.Item1).Select(entry => entry.Item2);
        Assert.Equal(expected, Analyze(source));
    }

    private static string QuadValue(char field) => field switch { 'A' => "o", 'B' => "u", 'C' => "r", _ => "f" };

    public static IEnumerable<object[]> TwoParameterRows() =>
        from keys in new[] { "ou", "uo" }
        from values in new[] { "rf", "fr" }
        select new object[] { keys, values };

    [Theory]
    [MemberData(nameof(TwoParameterRows))]
    public void EachParameterOfARow_ReportsItsOwnConflict(string keys, string values)
    {
        static string Call(char item) => item switch { 'o' => "O()", 'u' => "U()", 'r' => "R()", _ => "Fl()" };
        static string Type(char item) => item switch { 'o' => "OrderId", 'u' => "UserId", 'r' => "RoomId", _ => "FloorId" };
        var arguments = $"{Call(keys[0])}, @@{Call(keys[1])}, {Call(values[0])}, @@{Call(values[1])}";
        var marked = Aliases + Values
            + Box2($"Fill(Empty, {arguments}) == Box2.Full {{ X: {Call(keys[0])}, Y: {Call(values[0])} }}");
        var secondMarker = marked.Remove(marked.IndexOf("@@", StringComparison.Ordinal), 2);
        Assert.Equal(
            [AtMarker(marked, DiagnosticCodes.DistinctAliasMixing, Sibling(Type(keys[0]), Type(keys[1]))),
                AtMarker(secondMarker, DiagnosticCodes.DistinctAliasMixing, Sibling(Type(values[0]), Type(values[1])))],
            Analyze(marked));
    }

    [Fact]
    public void ThreeSiblingsInAConstruction_ReportAtEachLaterOne()
    {
        var source = Construction("Triple { A: o, B: u, C: r }");
        Assert.Equal(
            [At(source, "B: u", 3, DiagnosticCodes.DistinctAliasMixing, Sibling("OrderId", "UserId")),
                At(source, "C: r", 3, DiagnosticCodes.DistinctAliasMixing, Sibling("OrderId", "RoomId"))],
            Analyze(source));
    }

    [Fact]
    public void ThreeSiblingsInARow_ReportAtEachLaterOne()
    {
        var marked = Aliases + Values + Box("x: T, y: T, z: T", "Fill(Empty, O(), @@U(), @@R()) == Box.Full(O())");
        var secondMarker = marked.Remove(marked.IndexOf("@@", StringComparison.Ordinal), 2);
        Assert.Equal(
            [AtMarker(marked, DiagnosticCodes.DistinctAliasMixing, Sibling("OrderId", "UserId")),
                AtMarker(secondMarker, DiagnosticCodes.DistinctAliasMixing, Sibling("OrderId", "RoomId"))],
            Analyze(marked));
    }

    // Two conflicts in one argument both report.

    [Theory]
    [InlineData("Two { A: ra, B: rb }", "B: rb", false)]
    [InlineData("Two { A: rb, B: ra }", "B: ra", true)]
    [InlineData("Pair { A: ma, B: mb }", "B: mb", false)]
    [InlineData("Pair { A: mb, B: ma }", "B: ma", true)]
    public void TwoConflictsInOneArgument_BothReport(string value, string later, bool reversed)
    {
        var source = Aliases + Constructions + "shape Pair<T> { A: T, B: T }\n"
            + $"private pure F({Parameters}): Integer {{ let x = {value}; return 1; }}\n";
        Assert.Equal(
            [At(source, later, 3, DiagnosticCodes.DistinctAliasMixing, reversed ? Sibling("UserId", "OrderId") : Sibling("OrderId", "UserId")),
                At(source, later, 3, DiagnosticCodes.DistinctAliasMixing, reversed ? Sibling("FloorId", "RoomId") : Sibling("RoomId", "FloorId"))],
            Analyze(source));
    }

    // A sibling refusal hides no other refusal.

    [Theory]
    [InlineData("A: o, B: u, C: 1, D: \"s\"")]
    [InlineData("C: 1, D: \"s\", A: o, B: u")]
    public void ASiblingRefusalInAConstruction_HidesNoOtherRefusal(string fields)
    {
        var source = Construction($"Quad {{ {fields} }}");
        var control = Analyze(Construction($"Quad {{ {fields.Replace("B: u", "B: o", StringComparison.Ordinal)} }}"));
        var scalar = Assert.Single(control);
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, scalar.Code);
        Assert.Equal(
            OrderedByPlace([At(source, "B: u", 3, DiagnosticCodes.DistinctAliasMixing, Sibling("OrderId", "UserId")), scalar]),
            OrderedByPlace(Analyze(source)));
    }

    [Fact]
    public void ASiblingRefusalAtAnInheritedSlot_HidesNoOtherRefusal()
    {
        static string Module(string second) => Aliases + Constructions + "shape Pair<T> { A: T, B: T }\n"
            + $"private pure F({Parameters}): Integer {{ let q = Pair {{ A: Quad {{ A: o, B: o, C: r, D: r }}, "
            + $"B: Quad {{ A: o, B: {second}, C: f, D: f }} }}; return 1; }}\n";
        var control = Analyze(Module("o"));
        Assert.Equal(2, control.Count);
        Assert.All(control, diagnostic => Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, diagnostic.Code));
        var source = Module("u");
        Assert.Equal(
            OrderedByPlace([At(source, "B: u", 3, DiagnosticCodes.DistinctAliasMixing, Sibling("OrderId", "UserId")), .. control]),
            OrderedByPlace(Analyze(source)));
    }

    /// <summary>At a reader's pin the refused construction keeps no instance of its own, so no field
    /// is refused at the reader's slot: the pair is one TRULIC2093, as on b93b880. The fixed program,
    /// with <c>B: o</c>, is one TRULIC2146 at the reader.</summary>
    [Fact]
    public void ASiblingRefusalAtAReadersPin_RefusesNoFieldAtTheReadersSlot()
    {
        static string Module(string second) => Aliases + Constructions
            + "private pure G(q: Quad<OrderId, RoomId>): Integer { return 1; }\n"
            + $"private pure F({Parameters}): Integer {{ let q = Quad {{ A: o, B: {second}, C: f, D: f }}; return G(q); }}\n";
        Assert.Equal([DiagnosticCodes.GenericTypeArgumentMismatch], Analyze(Module("o")).Select(diagnostic => diagnostic.Code));
        var source = Module("u");
        Assert.Equal([At(source, "B: u", 3, DiagnosticCodes.DistinctAliasMixing, Sibling("OrderId", "UserId"))], Analyze(source));
    }

    /// <summary>A field of another kind is not refused at the reader's slot either: the reader's
    /// <c>RoomId</c> is no slot of the refused construction, so the program has the diagnostics of
    /// the program with <c>return 1;</c>. The fixed program is one TRULIC2146.</summary>
    [Fact]
    public void ASiblingRefusalAtAReadersPin_RefusesNoFieldOfAnotherKind()
    {
        static string Module(string second, string read) => Aliases + Constructions
            + "private pure G(q: Quad<OrderId, RoomId>): Integer { return 1; }\n"
            + $"private pure F({Parameters}): Integer {{ let q = Quad {{ A: o, B: {second}, C: \"a\", D: \"b\" }}; return {read}; }}\n";
        Assert.Equal([DiagnosticCodes.GenericTypeArgumentMismatch], Analyze(Module("o", "G(q)")).Select(diagnostic => diagnostic.Code));
        AssertTheUnreadProgram(read => Module("u", read), "G(q)");
    }

    /// <summary>Two refused constructions that only the reader types give each other no slot: the
    /// program has the diagnostics of the program with <c>return 1;</c>.</summary>
    [Fact]
    public void TwoSiblingRefusalsAtAReadersPin_GiveEachOtherNoSlot()
    {
        static string Module(string read) => Aliases + Constructions + "shape Pair<T> { A: T, B: T }\n"
            + "private pure H(q: Pair<Quad<OrderId, RoomId>>): Integer { return 1; }\n"
            + $"private pure F({Parameters}): Integer {{ let q = Pair {{ A: Quad {{ A: o, B: u, C: f, D: f }}, "
            + $"B: Quad {{ A: o, B: u, C: f, D: f }} }}; return {read}; }}\n";
        Assert.Equal(2, AssertTheUnreadProgram(Module, "H(q)").Count(d => d.Code == DiagnosticCodes.DistinctAliasMixing));
    }

    /// <summary>A merge whose results hold refused constructions, directly or in a list or a
    /// <c>Some</c>, and that only the reader types, also inside a list or a <c>Some</c> value, has
    /// the diagnostics of the program with <c>return 1;</c> less that program's join refusal and its
    /// refusal of an empty result: the read gives the merge its type, so it has no join (§3.3.1,
    /// criterion 9).</summary>
    [Theory]
    [InlineData("Gl", "[{0}, {1}]", 2)]
    [InlineData("G", "if (b) {{ {0} }} else {{ {1} }}", 2)]
    [InlineData("G", "match n {{ 1 => {0}, _ => {1} }}", 2)]
    [InlineData("Gm", "Map {{ \"a\": {0}, \"b\": {1} }}", 2)]
    // A branch whose results hold the refused constructions in a list or a `Some`, with and
    // without an empty result: the read gives the empty result its type too.
    [InlineData("Gl", "if (b) {{ [{0}] }} else {{ [{1}] }}", 2)]
    [InlineData("Go", "if (b) {{ Some({0}) }} else {{ Some({1}) }}", 2)]
    [InlineData("Gl", "table (n) {{ (1) => [{0}], (_) => [{1}] }}", 2)]
    [InlineData("Gl", "if (b) {{ [Quad {{ A: o, B: o, C: r, D: r }}] }} else {{ [{1}] }}", 1)]
    [InlineData("Gll", "if (b) {{ [[{0}]] }} else {{ [[{1}]] }}", 2)]
    [InlineData("Gl", "match n {{ 1 => [{0}], 2 => [{1}], _ => [] }}", 2)]
    [InlineData("Gl", "match n {{ 1 => [{0}], 2 => [{1}] }}", 2)]
    [InlineData("Gl", "table (n) {{ (1) => [{0}], (2) => [{1}], (_) => [] }}", 2)]
    [InlineData("Go", "match n {{ 1 => Some({0}), 2 => Some({1}), _ => None }}", 2)]
    [InlineData("Gl", "if (b) {{ [Quad {{ A: o, B: u, C: \"x\", D: \"y\" }}] }} else {{ if (o == o) {{ [{1}] }} else {{ [] }} }}", 2)]
    // A branch inside a list or a `Some` value, at any depth.
    [InlineData("Gl", "[if (b) {{ {0} }} else {{ {1} }}]", 2)]
    [InlineData("Gl", "[match n {{ 1 => {0}, _ => {1} }}]", 2)]
    [InlineData("Go", "Some(if (b) {{ {0} }} else {{ {1} }})", 2)]
    [InlineData("Go", "Some(table (n) {{ (1) => {0}, (_) => {1} }})", 2)]
    [InlineData("Gll", "[if (b) {{ [{0}] }} else {{ [{1}] }}]", 2)]
    [InlineData("Gs", "[if (b) {{ Some({0}) }} else {{ Some({1}) }}]", 2)]
    [InlineData("Gll", "[[if (b) {{ {0} }} else {{ {1} }}]]", 2)]
    public void AMergeOfSiblingRefusalsAtAReadersPin_HasNoJoin(string reader, string value, int pairs)
    {
        string Module(string read) => Aliases + Constructions
            + "private pure G(q: Quad<OrderId, RoomId>): Integer { return 1; }\n"
            + "private pure Gl(q: List<Quad<OrderId, RoomId>>): Integer { return 1; }\n"
            + "private pure Gm(q: Map<String, Quad<OrderId, RoomId>>): Integer { return 1; }\n"
            + "private pure Go(q: Option<Quad<OrderId, RoomId>>): Integer { return 1; }\n"
            + "private pure Gll(q: List<List<Quad<OrderId, RoomId>>>): Integer { return 1; }\n"
            + "private pure Gs(q: List<Option<Quad<OrderId, RoomId>>>): Integer { return 1; }\n"
            + $"private pure F({Parameters}, n: Integer, b: Boolean): Integer {{ let q = "
            + $"{string.Format(value, "Quad { A: o, B: u, C: r, D: r }", "Quad { A: o, B: u, C: f, D: f }")}; return {read}; }}\n";
        Assert.Equal(1, OrderedByPlace(Analyze(Module("1"))).Count(IsJoinRefusal));
        Assert.Equal(pairs, AssertTheUnreadProgram(Module, $"{reader}(q)", RefusesAnEmptyLetResult)
            .Count(d => d.Code == DiagnosticCodes.DistinctAliasMixing));
    }

    /// <summary>A <c>Some</c> of a refused construction is no merge, and neither its payload nor a
    /// list of such <c>Some</c>s takes the reader's slot: a read of it keeps the diagnostics of the
    /// program with <c>return 1;</c>, as on item 2's head.</summary>
    [Theory]
    [InlineData("Go", "Some(Quad { A: o, B: u, C: \"a\", D: \"b\" })")]
    [InlineData("Go", "Some(Quad { A: o, B: u, C: 1, D: \"s\" })")]
    [InlineData("Gs", "[Some(Quad { A: o, B: u, C: \"x\", D: \"y\" }), None]")]
    [InlineData("Gs", "[Some(Quad { A: o, B: u, C: \"x\", D: \"y\" }), Some(Quad { A: o, B: u, C: \"x\", D: \"y\" })]")]
    [InlineData("Gs", "[Some(Quad { A: o, B: u, C: \"x\", D: \"y\" }), Some(Quad { A: o, B: u, C: f, D: f })]")]
    public void ASomeOfASiblingRefusalAtAReadersPin_KeepsItsUnreadOutput(string reader, string value)
    {
        string Module(string read) => Aliases + Constructions
            + "private pure Go(q: Option<Quad<OrderId, RoomId>>): Integer { return 1; }\n"
            + "private pure Gs(q: List<Option<Quad<OrderId, RoomId>>>): Integer { return 1; }\n"
            + $"private pure F({Parameters}): Integer {{ let q = {value}; return {read}; }}\n";
        Assert.NotEqual(0, AssertTheUnreadProgram(Module, $"{reader}(q)").Count(d => d.Code == DiagnosticCodes.DistinctAliasMixing));
    }

    /// <summary>A peer's own type is the type it has with no slot, in every binding round: a later
    /// round reads no slot type that an earlier pinned walk recorded on the peer. With the chain
    /// <c>let a = []; let c = a;</c> after it, the function binds its lets in three rounds, and the
    /// literal peer (<c>V = Integer</c>) still gives the slot it gives in two.</summary>
    [Theory]
    [InlineData("H", "P2 {{ A: Quad {{ A: o, B: o, C: 1, D: 2 }}, B: Quad {{ A: o, B: u, C: 1, D: \"s\" }}, C: [] }}")]
    [InlineData("Gl", "[Quad {{ A: o, B: o, C: 1, D: 2 }}, Quad {{ A: o, B: u, C: f, D: f }}]")]
    [InlineData("G", "if (o == o) {{ Quad {{ A: o, B: o, C: 1, D: 2 }} }} else {{ Quad {{ A: o, B: u, C: f, D: f }} }}")]
    [InlineData("Gm", "Map {{ \"a\": Quad {{ A: o, B: o, C: 1, D: 2 }}, \"b\": Quad {{ A: o, B: u, C: \"x\", D: \"y\" }} }}")]
    public void ASiblingRefusalAtAReadersPin_IsJudgedAlikeInEveryBindingRound(string reader, string value)
    {
        string Module(bool chain) => Aliases + Constructions
            + "shape P2<T, S> { A: T, B: T, C: List<S> }\n"
            + "private pure G(q: Quad<OrderId, RoomId>): Integer { return 1; }\n"
            + "private pure H(q: P2<Quad<OrderId, RoomId>, Integer>): Integer { return 1; }\n"
            + "private pure Gl(q: List<Quad<OrderId, RoomId>>): Integer { return 1; }\n"
            + "private pure Gm(q: Map<String, Quad<OrderId, RoomId>>): Integer { return 1; }\n"
            + "private pure Gli(q: List<OrderId>): Integer { return 1; }\n"
            + $"private pure F({Parameters}): Integer {{ let q = {string.Format(value)}; "
            + $"{(chain ? "let a = []; let c = a; " : "")}return {reader}(q) + {(chain ? "Gli(c)" : "1")}; }}\n";
        var twoRounds = OrderedByPlace(Analyze(Module(false))).ToList();
        Assert.Equal(1, twoRounds.Count(d => d.Code == DiagnosticCodes.DistinctAliasMixing));
        Assert.Equal(twoRounds, OrderedByPlace(Analyze(Module(true))));
    }

    /// <summary>A peer's own type is the type it has in the round with no slot, whichever binding
    /// round first pins the <c>let</c>: read directly or through <c>let w = q;</c>, the peer
    /// <c>a</c> (a <c>[]</c> that only <c>Gl(a)</c> types) gives no slot, so the program has the
    /// diagnostics of the program with no read.</summary>
    [Theory]
    [InlineData("", "q")]
    [InlineData("let w = q; ", "w")]
    [InlineData("let w = q; let w2 = w; ", "w2")]
    public void ASiblingRefusalAtAReadersPin_IsJudgedAlikeWhicheverLetReadsIt(string lets, string reader)
    {
        string Module(string read) => Aliases + Constructions
            + "shape P2<T, S> { A: T, B: T, C: List<S> }\n"
            + "private pure Gl(q: List<Quad<OrderId, RoomId>>): Integer { return 1; }\n"
            + "private pure Hl(q: P2<List<Quad<OrderId, RoomId>>, Integer>): Integer { return 1; }\n"
            + $"private pure F({Parameters}): Integer {{ let a = []; "
            + $"let q = P2 {{ A: a, B: [Quad {{ A: o, B: u, C: f, D: f }}], C: [] }}; {lets}return {read} + Gl(a); }}\n";
        Assert.Equal(1, AssertTheUnreadProgram(Module, $"Hl({reader})").Count(d => d.Code == DiagnosticCodes.DistinctAliasMixing));
    }

    /// <summary>A peer gives the slot its own type gives, whatever the reader's slot is: read as a
    /// <c>List&lt;Quad&lt;OrderId, Integer&gt;&gt;</c>, the refused construction beside
    /// <c>Quad { A: o, B: o, C: r, D: r }</c> is judged at that peer's <c>RoomId</c>, as when the
    /// read is the peer's own type, where the program has its control's diagnostics and the
    /// pair's TRULIC2093.</summary>
    [Theory]
    [InlineData("List<Quad<OrderId, Integer>>", "List<Quad<OrderId, RoomId>>",
        "[Quad {{ A: o, B: o, C: r, D: r }}, Quad {{ A: o, B: {0}, C: \"x\", D: \"y\" }}]")]
    [InlineData("P2<Quad<OrderId, Integer>, Integer>", "P2<Quad<OrderId, RoomId>, Integer>",
        "P2 {{ A: Quad {{ A: o, B: o, C: r, D: r }}, B: Quad {{ A: o, B: {0}, C: \"x\", D: \"y\" }}, C: [] }}")]
    public void ASiblingRefusalAtAReadersPin_TakesThePeersOwnSlot(string read, string own, string value)
    {
        string Module(string slot, string second) => Aliases + Constructions
            + "shape P2<T, S> { A: T, B: T, C: List<S> }\n"
            + $"private pure H(q: {slot}): Integer {{ return 1; }}\n"
            + $"private pure F({Parameters}): Integer {{ let q = {string.Format(value, second)}; return H(q); }}\n";
        var control = Analyze(Module(own, "o"));
        Assert.Equal(2, control.Count);
        Assert.All(control, diagnostic =>
        {
            Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, diagnostic.Code);
            Assert.Contains("`RoomId`", diagnostic.Message, StringComparison.Ordinal);
        });
        AssertTheControlAndThePair(Module(own, "u"), control);
        AssertTheControlAndThePair(Module(read, "u"), control);
    }

    /// <summary>Other results whose own types disagree give no slot: beside a <c>RoomId</c> peer and
    /// an <c>Integer</c> peer, which have no join, the refused construction has the diagnostics of
    /// the program with no read, in either order of the two peers. The read settles the type of
    /// the merge, so the unread program's join refusal is not expected (§3.3.1).</summary>
    [Theory]
    [InlineData("Gl", "[{0}, {1}, Quad {{ A: o, B: u, C: \"x\", D: f }}]", false)]
    [InlineData("Gl", "[{0}, {1}, Quad {{ A: o, B: u, C: \"x\", D: f }}]", true)]
    [InlineData("G", "match n {{ 1 => {0}, 2 => {1}, _ => Quad {{ A: o, B: u, C: \"x\", D: f }} }}", false)]
    [InlineData("G", "match n {{ 1 => {0}, 2 => {1}, _ => Quad {{ A: o, B: u, C: \"x\", D: f }} }}", true)]
    [InlineData("Gm", "Map {{ \"a\": {0}, \"b\": {1}, \"c\": Quad {{ A: o, B: u, C: \"x\", D: f }} }}", false)]
    [InlineData("Gm", "Map {{ \"a\": {0}, \"b\": {1}, \"c\": Quad {{ A: o, B: u, C: \"x\", D: f }} }}", true)]
    public void ASiblingRefusalAtAReadersPin_TakesNoSlotFromPeersThatDisagree(string reader, string value, bool swapped)
    {
        const string roomPeer = "Quad { A: o, B: o, C: r, D: r }";
        const string integerPeer = "Quad { A: o, B: o, C: 1, D: 2 }";
        string Module(string read) => Aliases + Constructions
            + "private pure G(q: Quad<OrderId, RoomId>): Integer { return 1; }\n"
            + "private pure Gl(q: List<Quad<OrderId, RoomId>>): Integer { return 1; }\n"
            + "private pure Gm(q: Map<String, Quad<OrderId, RoomId>>): Integer { return 1; }\n"
            + $"private pure F({Parameters}, n: Integer): Integer {{ let q = "
            + $"{string.Format(value, swapped ? integerPeer : roomPeer, swapped ? roomPeer : integerPeer)}; return {read}; }}\n";
        Assert.Equal(1, OrderedByPlace(Analyze(Module("1"))).Count(IsJoinRefusal));
        Assert.Equal(1, AssertTheUnreadProgram(Module, $"{reader}(q)").Count(d => d.Code == DiagnosticCodes.DistinctAliasMixing));
    }

    /// <summary>Where a field of the refused construction gives the reader's slot (<c>C: r</c>), the
    /// slot is the construction's own, so another field is still refused there, as with <c>B: o</c>.</summary>
    [Fact]
    public void ASiblingRefusalAtAReadersPin_KeepsARefusalAtASlotOfItsOwn()
    {
        static string Module(string second) => Aliases + Constructions
            + "private pure G(q: Quad<OrderId, RoomId>): Integer { return 1; }\n"
            + $"private pure F({Parameters}): Integer {{ let q = Quad {{ A: o, B: {second}, C: r, D: \"b\" }}; return G(q); }}\n";
        var control = Analyze(Module("o"));
        Assert.Equal([DiagnosticCodes.ScalarSlotTypeMismatch], control.Select(diagnostic => diagnostic.Code));
        AssertTheControlAndThePair(Module("u"), control);
    }

    /// <summary>A field that is wrong at the instance the refused construction's own fields agree
    /// on is refused there, read or unread, and the message names that instance: a slot the reader
    /// alone gives is no slot of the construction (§3.3.1). The program with <c>return 1;</c> is
    /// the expectation. In the last row <c>D: r</c> has the reader's type, but <c>C: "x"</c> makes
    /// <c>V</c> a <c>String</c>.</summary>
    [Theory]
    [InlineData("G", "Quad {{ A: o, B: {0}, C: 1, D: \"s\" }}", "Integer")]
    [InlineData("Gd", "Duo.Both {{ A: o, B: {0}, C: 1, D: \"s\" }}", "Integer")]
    [InlineData("Gl", "QL {{ A: o, B: {0}, C: [1], D: \"s\" }}", "Integer")]
    [InlineData("G", "Quad {{ A: o, B: {0}, C: if (o == o) {{ 1 }} else {{ 2 }}, D: if (o == o) {{ \"s\" }} else {{ \"t\" }} }}", "Integer")]
    [InlineData("G", "Quad {{ A: o, B: {0}, C: \"x\", D: r }}", "String")]
    public void ASiblingRefusalAtAReadersPin_StillRefusesAFieldAtItsAgreeingInstance(string reader, string value, string slot)
    {
        string Module(string read) => Aliases + Constructions
            + "shape QL<K, V> { A: K, B: K, C: List<V>, D: V }\n"
            + "private pure G(q: Quad<OrderId, RoomId>): Integer { return 1; }\n"
            + "private pure Gd(q: Duo<OrderId, RoomId>): Integer { return 1; }\n"
            + "private pure Gl(q: QL<OrderId, RoomId>): Integer { return 1; }\n"
            + $"private pure F({Parameters}): Integer {{ let q = {string.Format(value, "u")}; return {read}; }}\n";
        var unread = AssertTheUnreadProgram(Module, $"{reader}(q)");
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, unread[0].Code);
        Assert.NotEmpty(unread.Skip(1));
        Assert.All(unread.Skip(1), diagnostic =>
        {
            Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, diagnostic.Code);
            Assert.Contains($"`{slot}`", diagnostic.Message, StringComparison.Ordinal);
        });
    }

    /// <summary>An open map literal under a reader's pin gives the slot its other entry gives, as a
    /// list does, at the top and in a field, for a field of another kind and for an alias.</summary>
    [Theory]
    [InlineData("Map<String, Quad<OrderId, RoomId>>",
        "Map {{ \"a\": Quad {{ A: o, B: o, C: r, D: r }}, \"b\": Quad {{ A: o, B: {0}, C: \"x\", D: \"y\" }} }}",
        DiagnosticCodes.ScalarSlotTypeMismatch)]
    [InlineData("Map<String, Quad<OrderId, RoomId>>",
        "Map {{ \"a\": Quad {{ A: o, B: o, C: r, D: r }}, \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }}",
        DiagnosticCodes.DeclaredTypeMismatch)]
    [InlineData("P2<Map<String, Quad<OrderId, RoomId>>, Integer>",
        "P2 {{ A: Map {{ \"a\": Quad {{ A: o, B: o, C: r, D: r }}, \"b\": Quad {{ A: o, B: {0}, C: \"x\", D: \"y\" }} }}, "
        + "B: Map {{ \"c\": Quad {{ A: o, B: o, C: r, D: r }} }}, C: [] }}",
        DiagnosticCodes.ScalarSlotTypeMismatch)]
    [InlineData("P2<Map<String, Quad<OrderId, RoomId>>, Integer>",
        "P2 {{ A: Map {{ \"a\": Quad {{ A: o, B: o, C: r, D: r }}, \"b\": Quad {{ A: o, B: {0}, C: f, D: f }} }}, "
        + "B: Map {{ \"c\": Quad {{ A: o, B: o, C: r, D: r }} }}, C: [] }}",
        DiagnosticCodes.DeclaredTypeMismatch)]
    public void ASiblingRefusalInAMapAtAReadersPin_HidesNoOtherRefusal(string read, string value, string code)
    {
        string Module(string second) => Aliases + Constructions
            + "shape P2<T, S> { A: T, B: T, C: List<S> }\n"
            + $"private pure H(q: {read}): Integer {{ return 1; }}\n"
            + $"private pure F({Parameters}): Integer {{ let q = {string.Format(value, second)}; return H(q); }}\n";
        var control = Analyze(Module("o"));
        Assert.Equal(2, control.Count);
        Assert.All(control, diagnostic => Assert.Equal(code, diagnostic.Code));
        AssertTheControlAndThePair(Module("u"), control);
    }

    /// <summary>Under a reader's pin, a refused construction nested in a field keeps the slot that
    /// the enclosing construction's own evidence gives it, so its other fields are refused there,
    /// as in the program with <c>B: o</c>.</summary>
    [Fact]
    public void ASiblingRefusalNestedAtAReadersPin_HidesNoOtherRefusal()
    {
        static string Module(string second) => Aliases + Constructions
            + "shape P2<T, S> { A: T, B: T, C: List<S> }\n"
            + "private pure H(q: P2<Quad<OrderId, RoomId>, Integer>): Integer { return 1; }\n"
            + $"private pure F({Parameters}): Integer {{ let q = P2 {{ A: Quad {{ A: o, B: o, C: r, D: r }}, "
            + $"B: Quad {{ A: o, B: {second}, C: f, D: f }}, C: [] }}; return H(q); }}\n";
        var control = Analyze(Module("o"));
        Assert.Equal(2, control.Count);
        Assert.All(control, diagnostic => Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, diagnostic.Code));
        AssertTheControlAndThePair(Module("u"), control);
    }

    /// <summary>A list or a branch under a reader's pin gives the slot its other result gives, so
    /// the refused construction's other fields are refused there, as in the program with
    /// <c>B: o</c>.</summary>
    [Theory]
    [InlineData("List<Quad<OrderId, RoomId>>", "[Quad {{ A: o, B: o, C: r, D: r }}, Quad {{ A: o, B: {0}, C: f, D: f }}]")]
    [InlineData("Quad<OrderId, RoomId>", "if (o == o) {{ Quad {{ A: o, B: o, C: r, D: r }} }} else {{ Quad {{ A: o, B: {0}, C: f, D: f }} }}")]
    [InlineData("Quad<OrderId, RoomId>", "match n {{ 1 => Quad {{ A: o, B: o, C: r, D: r }}, _ => Quad {{ A: o, B: {0}, C: f, D: f }} }}")]
    [InlineData("Quad<OrderId, RoomId>", "table (n) {{ (1) => Quad {{ A: o, B: o, C: r, D: r }}, (_) => Quad {{ A: o, B: {0}, C: f, D: f }} }}")]
    public void ASiblingRefusalInAMergeAtAReadersPin_HidesNoOtherRefusal(string read, string value)
    {
        string Module(string second) => Aliases + Constructions
            + $"private pure H(q: {read}): Integer {{ return 1; }}\n"
            + $"private pure F({Parameters}, n: Integer): Integer {{ let q = {string.Format(value, second)}; return H(q); }}\n";
        var control = Analyze(Module("o"));
        Assert.Equal(2, control.Count);
        Assert.All(control, diagnostic => Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, diagnostic.Code));
        AssertTheControlAndThePair(Module("u"), control);
    }

    /// <summary>A refusal at a slot that a peer gives names that slot, and a field has one refusal:
    /// the pair adds its TRULIC2093 to the program with <c>B: o</c>, whose one TRULIC2115 names the
    /// peer's <c>RoomId</c>, whether the peer comes before or after the refused construction, and
    /// where the refused construction's own fields agree on another instance.</summary>
    [Theory]
    [InlineData("P2<Quad<OrderId, RoomId>, Integer>",
        "P2 {{ A: Quad {{ A: o, B: o, C: r, D: r }}, B: Quad {{ A: o, B: {0}, C: 1, D: \"s\" }}, C: [] }}")]
    [InlineData("P2<Quad<OrderId, RoomId>, Integer>",
        "P2 {{ A: Quad {{ A: o, B: {0}, C: 1, D: \"s\" }}, B: Quad {{ A: o, B: o, C: r, D: r }}, C: [] }}")]
    [InlineData("Map<String, Quad<OrderId, RoomId>>",
        "Map {{ \"a\": Quad {{ A: o, B: o, C: r, D: r }}, \"b\": Quad {{ A: o, B: {0}, C: 1, D: \"s\" }} }}")]
    [InlineData("P2<Quad<OrderId, RoomId>, Integer>",
        "P2 {{ A: Quad {{ A: o, B: o, C: r, D: r }}, B: Quad {{ A: o, B: {0}, C: \"x\", D: r }}, C: [] }}")]
    public void ASiblingRefusalAtAPeersSlot_NamesThatSlotOnce(string read, string value)
    {
        string Module(string second) => Aliases + Constructions
            + "shape P2<T, S> { A: T, B: T, C: List<S> }\n"
            + $"private pure H(q: {read}): Integer {{ return 1; }}\n"
            + $"private pure F({Parameters}): Integer {{ let q = {string.Format(value, second)}; return H(q); }}\n";
        var control = Analyze(Module("o"));
        var scalar = Assert.Single(control);
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, scalar.Code);
        Assert.Contains("`RoomId`", scalar.Message, StringComparison.Ordinal);
        AssertTheControlAndThePair(Module("u"), control);
    }

    /// <summary>The program built with <paramref name="read"/> as its result gives the diagnostics
    /// of the program built with <c>1</c>, which has no read, less that program's join refusals: the
    /// read gives the merge its type, so it has no join (§3.3.1), and less what
    /// <paramref name="alsoLeftOut"/> names; returns those.</summary>
    private static List<Diagnostic> AssertTheUnreadProgram(Func<string, string> module, string read,
        Func<Diagnostic, bool>? alsoLeftOut = null)
    {
        var unread = OrderedByPlace(Analyze(module("1")))
            .Where(diagnostic => !IsJoinRefusal(diagnostic) && alsoLeftOut?.Invoke(diagnostic) != true).ToList();
        Assert.Equal(unread, OrderedByPlace(Analyze(module(read))));
        return unread;
    }

    /// <summary>A refusal of the join of a merge with no slot: a list literal that mixes types, the
    /// branches of an <c>if</c>, <c>match</c> or <c>table</c>, or the keys or values of a map that
    /// have no common type.</summary>
    private static bool IsJoinRefusal(Diagnostic diagnostic) =>
        diagnostic.Message.StartsWith("List literal mixes ", StringComparison.Ordinal)
        || diagnostic.Message.StartsWith("The branches of this ", StringComparison.Ordinal)
        || diagnostic.Message.StartsWith("the keys of this map are ", StringComparison.Ordinal)
        || diagnostic.Message.StartsWith("the values of this map are ", StringComparison.Ordinal);

    /// <summary>The unread program's refusal of an empty result (<c>[]</c> or <c>None</c>) that the
    /// merge's join leaves with no type: the read gives the merge, and so that result, its type.</summary>
    private static bool RefusesAnEmptyLetResult(Diagnostic diagnostic) =>
        diagnostic.Message.StartsWith("An empty list literal here is the value of a `let`", StringComparison.Ordinal)
        || diagnostic.Message is "the type of `[]` cannot be inferred here" or "the type of `None` cannot be inferred here";

    /// <summary>The program with <c>B: u</c> gives the diagnostics of its control, the program
    /// with <c>B: o</c>, and the pair's TRULIC2093 at <c>u</c>.</summary>
    private static void AssertTheControlAndThePair(string source, IReadOnlyList<Diagnostic> control) =>
        Assert.Equal(
            OrderedByPlace([At(source, "B: u", 3, DiagnosticCodes.DistinctAliasMixing, Sibling("OrderId", "UserId")), .. control]),
            OrderedByPlace(Analyze(source)));

    /// <summary>A slot refusal under the argument blocks it, so the evidence pair adds nothing and
    /// the refusal keeps its code.</summary>
    [Theory]
    [InlineData("Pair { A: [o], B: [u].add(o) }")]
    [InlineData("Duo2.Both { A: [o], B: [u].add(o) }")]
    public void ASlotRefusalUnderAnArgument_KeepsItsCode(string value)
    {
        var source = Aliases + "shape Pair<T> { A: T, B: T }\nunion Duo2<T> { Both(A: T, B: T) }\n"
            + $"private pure F({Parameters}): Integer {{ let q = {value}; return 1; }}\n";
        Assert.Equal([At(source, "add(o)", 4, DiagnosticCodes.DeclaredTypeMismatch,
            "`o` is `OrderId`, and this slot is `UserId`: an alias converts to its base, never to another alias")], Analyze(source));
    }

    [Fact]
    public void ASiblingRefusalInARow_HidesNoOtherRefusal()
    {
        var marked = Aliases + Values + Box2("Fill(Empty, O(), @@U(), 1, \"s\") == Box2.Full { X: O(), Y: 1 }");
        var control = Analyze(Aliases + Values + Box2("Fill(Empty, O(), O(), 1, \"s\") == Box2.Full { X: O(), Y: 1 }"));
        var scalar = Assert.Single(control);
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, scalar.Code);
        Assert.Equal(
            OrderedByPlace([AtMarker(marked, DiagnosticCodes.DistinctAliasMixing, Sibling("OrderId", "UserId")), scalar]),
            OrderedByPlace(Analyze(marked)));
    }

    // Equal evidence is compared in linear time.

    [Fact]
    public void EqualEvidence_IsNeverComparedAgain()
    {
        var (parameter, integer) = (Parameter("T"), BuiltIn("Integer"));
        var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
        var calls = 0;
        for (var i = 0; i < 2400; i++)
            ModuleAnalysis.BindTypeParameters(parameter, integer with { }, "Probe", "Wide", bindings, (_, _) => { calls++; return false; });
        Assert.Equal(0, calls);
        Assert.True(ModuleAnalysis.SameType(integer, Assert.Single(bindings["T"])));
    }

    [Fact]
    public void DistinctEvidence_IsComparedOncePerPair()
    {
        var parameter = Parameter("T");
        var distinct = new[] { "Integer", "String", "Boolean", "Decimal" }.Select(BuiltIn).ToList();
        var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
        var calls = 0;
        for (var round = 0; round < 100; round++)
            foreach (var type in distinct)
                ModuleAnalysis.BindTypeParameters(parameter, type with { }, "Probe", "Wide", bindings, (_, _) => { calls++; return false; });
        Assert.Equal(distinct.Count * (distinct.Count - 1) / 2, calls);
        Assert.Equal(distinct.Count, bindings["T"].Count);
        Assert.All(distinct.Zip(bindings["T"]), pair => Assert.True(ModuleAnalysis.SameType(pair.First, pair.Second)));
    }

    [Fact]
    public void AWideConstructionOfOneType_StaysClean()
    {
        var fields = Enumerable.Range(0, 2400).Select(i => $"F{i}").ToList();
        var source = "module Probe\n"
            + $"shape Wide<T> {{ {string.Join(", ", fields.Select(field => $"{field}: T"))} }}\n"
            + $"private pure F(): Integer {{ let w = Wide {{ {string.Join(", ", fields.Select(field => $"{field}: 1"))} }}; return 1; }}\n";
        Assert.Empty(Analyze(source));
    }

    private static BoundType Parameter(string name) =>
        new(TypeRef.Simple(name), new BoundTypeIdentity.TypeParameter("Probe", "Wide", name), []);

    private static BoundType BuiltIn(string name) => new(TypeRef.Simple(name), new BoundTypeIdentity.BuiltIn(name), []);

    // A row argument keeps its contextual typing.

    public static IEnumerable<object[]> ContextualRows() =>
    [
        ["nested-pairs", "x: T, y: T, z: T",
            "Fill(Empty, Pair { A: 1, B: 1 }, Pair { A: O(), B: 1 }, Pair { A: U(), B: 1 }) == Box.Full(Pair { A: 1, B: 1 })"],
        ["pair-slot", "x: T, y: Pair<T>, z: Pair<T>", "Fill(Empty, 1, Pair { A: O(), B: 1 }, Pair { A: U(), B: 1 }) == Box.Full(1)"],
        ["hold", "x: T, y: Hold", "Fill(Empty, 1, Hold { A: O(), B: U() }) == Box.Full(1)"],
        ["map-receiver", "x: T, y: T", "Fill(Empty, [N()], [O()].map(i => i)) == Box.Full([N()])"],
        ["add-receiver", "x: T, y: T",
            "Fill(Empty, [Pair { A: 1.5, B: 1.5 }], [Pair { A: 1, B: 1 }].add(Pair { A: 1, B: 1 })) == Box.Full([Pair { A: 1.5, B: 1.5 }])"],
        ["nested-some-pairs", "x: T, y: T",
            "Fill(Empty, Some(Some(Pair { A: 1.5, B: 1.5 })), Some(Some(Pair { A: 1, B: 1 }))) == Box.Full(Some(Some(Pair { A: 1.5, B: 1.5 })))"],
        ["nested-some", "x: T, y: T", "Fill(Empty, Some(Some(N())), Some(Some(O()))) == Box.Full(Some(Some(N())))"],
        ["add-base-to-alias", "x: T, y: T", "Fill(Empty, [N()], [O()].add(N())) == Box.Full([N()])"],
        ["base-join-beside-sibling", "x: T, y: T, c: Boolean", "Fill(Empty, if (true) { O() } else { 1 }, U(), true) == Box.Full(1)"],
    ];

    [Theory]
    [MemberData(nameof(ContextualRows))]
    public void ARowArgumentTypedAtItsSlot_StaysClean(string name, string parameters, string row)
    {
        Assert.NotEmpty(name);
        Assert.Empty(Analyze(Aliases + Values + Box(parameters, row)));
    }

    // A builder, a branch or a state after the pin is no evidence.

    public static IEnumerable<object[]> UnchangedRows() =>
    [
        // A builder after the pin lands part by part at the instantiated slot; its parts are no evidence.
        ["list-builders", "x: T, y: List<T>, z: List<T>, w: List<T>", "Fill(Empty, 1, [1], [O()], [U()]) == Box.Full(1)", ""],
        ["pair-builder", "x: T, y: Pair<T>", "Fill(Empty, 1, Pair { A: O(), B: U() }) == Box.Full(1)", ""],
        ["list-at-pinned-alias", "x: List<T>, y: List<T>", "Fill(Empty, [O()], [@@U()]) == Box.Full([O()])",
            "TRULIC2147 `U()` is `UserId`, and this slot is `OrderId`: an alias converts to its base, never to another alias"],
        // A branch after the pin lands each result at the instantiated slot; one before the pin is evidence.
        ["branch-after-pin", "x: T, y: T, z: T, c: Boolean", "Fill(Empty, 1, O(), if (true) { U() } else { U() }, true) == Box.Full(1)", ""],
        ["branch-before-pin", "x: T, y: T, z: T, c: Boolean", "Fill(Empty, if (true) { U() } else { U() }, 1, @@O(), true) == Box.Full(1)",
            "TRULIC2093 sibling aliases `UserId` and `OrderId` have no common type; widen each source with a base-annotated `let` before joining them"],
        // The state after the pin is read at the instance.
        ["state-after-pin", "x: T, y: T, z: T", "Swap(Box.Full(O()), 1, U()) == Box.Full(1)", ""],
        // A `None` before the pin pins nothing.
        ["none-before-pin", "x: T, y: T, z: T", "Fill(Empty, @@None, Some(O()), Some(@@U())) == Box.Full(None)",
            "TRULIC2157 the type of `None` cannot be inferred here|TRULIC2147 `U()` is `UserId`, and this slot is `OrderId`: an alias converts to its base, never to another alias"],
    ];

    [Theory]
    [MemberData(nameof(UnchangedRows))]
    public void ABuilderBranchOrStateAfterThePin_IsNoEvidence(string name, string parameters, string row, string expected)
    {
        Assert.NotEmpty(name);
        var marked = Aliases + Values + Box(parameters, row);
        var markers = expected.Length == 0 ? [] : expected.Split('|');
        var want = new List<Diagnostic>();
        var remaining = marked;
        foreach (var entry in markers)
        {
            var space = entry.IndexOf(' ', StringComparison.Ordinal);
            want.Add(AtMarker(remaining, entry[..space], entry[(space + 1)..]));
            remaining = remaining.Remove(remaining.IndexOf("@@", StringComparison.Ordinal), 2);
        }
        Assert.Equal(want, Analyze(marked));
    }

    [Fact]
    public void AStateAfterThePin_IsReadAtTheInstance()
    {
        var marked = Aliases + Values + Box2("Swap(Box2.Full { X: @@O(), Y: 1 }, U(), U(), 1) == Box2.Full { X: U(), Y: 1 }");
        Assert.Equal([AtMarker(marked, DiagnosticCodes.DeclaredTypeMismatch,
            "`O()` is `OrderId`, and this slot is `UserId`: an alias converts to its base, never to another alias")], Analyze(marked));
    }

    // One answer in every form, argument order and element shape.

    private static readonly string[] Forms = ["shape", "union-brace", "union-call", "row"];

    public static IEnumerable<object[]> ParityCells() =>
        from form in Forms
        from order in SiblingLandingEvidenceTests.EvidenceCases().Select(row => (string)row[1]).Distinct()
        from shape in SiblingLandingEvidenceTests.EvidenceCases().Select(row => (string)row[0]).Distinct()
        from pair in new[] { "siblings", "same" }
        select new object[] { form, order, shape, pair };

    [Fact]
    public void Population_CoversEveryDeclaredCase()
    {
        Assert.Equal(12, RowOrders().Count());
        Assert.Equal(48, QuadOrders().Count());
        Assert.Equal(4 * 6 * 8 * 2, ParityCells().Count());
    }

    /// <summary>
    /// Siblings give one TRULIC2093 at the later of the two in every form and order. With no
    /// sibling pair (<c>same</c>) a cell keeps its base output: clean, except that a brace
    /// variant walks its fields again at the instance its first field pins, so a stored list or
    /// map of another element is TRULIC2146 at its field, as a written slot of that instance is.
    /// </summary>
    [Theory]
    [MemberData(nameof(ParityCells))]
    public void AGenericArgumentSet_HasOneAnswerInEveryOrder(string form, string order, string shape, string pair)
    {
        var marked = ParityModule(form, order, shape, pair);
        if (pair == "siblings")
        {
            var first = order.IndexOf('o') < order.IndexOf('u') ? "OrderId" : "UserId";
            Assert.Equal([AtMarker(marked, DiagnosticCodes.DistinctAliasMixing, Sibling(first, first == "OrderId" ? "UserId" : "OrderId"))],
                Analyze(marked));
            return;
        }
        string Type(char item) => string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, item == 'b' ? "Integer" : "OrderId");
        var source = marked.Replace("@@", "", StringComparison.Ordinal);
        var expected = form == "union-brace" && (shape.StartsWith("List<", StringComparison.Ordinal) || shape.StartsWith("Map<", StringComparison.Ordinal))
            ? order.Select((item, index) => (Item: item, Field: "ABC"[index])).Skip(1).Where(value => Type(value.Item) != Type(order[0]))
                .Select(value => At(source, $"{value.Field}: {(value.Item == 'b' ? "Base()" : "Other()")}", 3, DiagnosticCodes.GenericTypeArgumentMismatch,
                    $"A value of type `{Type(value.Item)}` cannot fill the `{Type(order[0])}` slot required here by payload field '{value.Field}' "
                    + "of variant 'Triple.All': its type arguments differ, and a generic type converts to no other instantiation of itself. "
                    + $"Pass a value of type `{Type(order[0])}`."))
                .ToList()
            : [];
        Assert.Equal(expected, Analyze(source));
    }

    /// <summary>A cell's module: three values of the element shape over <c>Integer</c>
    /// (<c>b</c>), <c>OrderId</c> (<c>o</c>) and <c>UserId</c> (<c>u</c>, or <c>OrderId</c>
    /// again for the pair <c>same</c>) given to one type parameter in <paramref name="order"/>.
    /// The marker is at the argument that holds the later of <c>o</c> and <c>u</c>.</summary>
    internal static string ParityModule(string form, string order, string shape, string pair)
    {
        string Type(string element) => string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, element);
        string Element(char item) => item switch { 'b' => "Integer", 'o' => "OrderId", _ => pair == "siblings" ? "UserId" : "OrderId" };
        var literal = shape switch
        {
            "{0}" => "1",
            "Option<{0}>" => "Some(1)",
            "Map<{0}, String>" => "Map { 1: \"one\" }",
            "Map<String, {0}>" => "Map { \"one\": 1 }",
            "Option<Map<String, List<{0}>>>" => "Some(Map { \"one\": [1] })",
            _ when shape.Contains("Result", StringComparison.Ordinal) => "[]",
            _ => "[1]",
        };
        var later = Math.Max(order.IndexOf('o'), order.IndexOf('u'));
        var values = order.Select((item, index) => (index == later ? "@@" : "") + item switch
        {
            'b' => shape == "{0}" ? "1" : "Base()",
            'o' => "Other()",
            _ => pair == "siblings" ? "Valid()" : "Other()",
        }).ToArray();
        var functions = $"private pure Base(): {Type("Integer")} {{ return {literal}; }}\n"
            + $"private pure Other(): {Type("OrderId")} {{ return {literal}; }}\n"
            + $"private pure Valid(): {Type("UserId")} {{ return {literal}; }}\n";
        var header = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\n";
        return form switch
        {
            "shape" => header + "shape Triple<T> { A: T, B: T, C: T }\n" + functions
                + $"private pure Same(): Integer {{ let x = Triple {{ A: {values[0]}, B: {values[1]}, C: {values[2]} }}; return 1; }}\n",
            "union-brace" => header + "union Triple<T> { All(A: T, B: T, C: T) }\n" + functions
                + $"private pure Same(): Integer {{ let x = Triple.All {{ A: {values[0]}, B: {values[1]}, C: {values[2]} }}; return 1; }}\n",
            // A positional payload has one field (ADR-0013), so the three values are the positions
            // of one argument's type.
            "union-call" => header + "union Triple<T> { All(V: Result<T, Result<T, T>>) }\n"
                + $"private pure Same(v: Result<{Type(Element(order[0]))}, Result<{Type(Element(order[1]))}, {Type(Element(order[2]))}>>): Integer "
                + "{ let x = Triple.All(@@v); return 1; }\n",
            _ => header + functions + Box("x: T, y: T, z: T",
                $"Fill(Empty, {values[0]}, {values[1]}, {values[2]}) == Box.Full({values[0]})"),
        };
    }


    private static IEnumerable<string> Permutations(string items) =>
        items.Length <= 1 ? [items]
        : items.SelectMany((item, index) => Permutations(items.Remove(index, 1)).Select(rest => item + rest));

    private static IReadOnlyList<Diagnostic> Analyze(string marked) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(marked.Replace("@@", "", StringComparison.Ordinal))]).Diagnostics;

    private static IEnumerable<Diagnostic> OrderedByPlace(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics.OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column).ThenBy(d => d.Code, StringComparer.Ordinal);

    /// <summary>The diagnostic at <paramref name="offset"/> characters into the only
    /// occurrence of <paramref name="anchor"/>.</summary>
    private static Diagnostic At(string source, string anchor, int offset, string code, string message)
    {
        var at = source.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(at >= 0 && source.IndexOf(anchor, at + 1, StringComparison.Ordinal) < 0, anchor);
        return AtMarker(source.Insert(at + offset, "@@"), code, message);
    }

    private static Diagnostic AtMarker(string source, string code, string message)
    {
        var at = source.IndexOf("@@", StringComparison.Ordinal);
        return new Diagnostic(code, message, DiagnosticSeverity.Error,
            new SourceLocation(source[..at].Count(c => c == '\n') + 1, at - source.LastIndexOf('\n', at)));
    }
}
