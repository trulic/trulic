using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A stored container lands at the same container of a union element by
/// element when each element enters a case of the union, as the case of its
/// own type or of its alias's base, and at the same container of a wider
/// number when each element widens (§3.5.3, §3.6). Each form was the host's
/// error before (#1477, #1491), or a refusal of a shape case's container
/// (<c>TRULIC2147</c>). A container whose element enters no case, or meets a
/// built-in where the slot's element is declared, is one <c>TRULIC2147</c> at
/// the value. <c>StoredContainerScalarGridTests</c> crosses the union and
/// widening pairs with every container, position and alias.
/// </summary>
public sealed class CaseContainerLandingE2ETests
{
    [Theory]
    [InlineData("Pick", "@c")]
    [InlineData("Option<Pick>", "Some(@c)")]
    [InlineData("MaybePick", "Some(@c)")]
    [InlineData("Nested", "Some(@c)")]
    public void ANewOptionPayloadFollowsTheBareUnionSlot(string slot, string value)
    {
        var (at, _, module) = StoredContainerScalarGridTests.Unmark($$"""
            module Test.ReadWidenPlain
            type Count: Integer
            union Pick(Decimal, String)
            error E { Bad }
            type MaybePick: Option<Pick>
              check value != None rejects E.Bad
              verify "none" { (None) rejects E.Bad }
            type Nested: MaybePick
              check value.Value != None rejects E.Bad
              verify "some" { (MaybePick(Some(3))) == MaybePick(Some(3)) }
            pure InSome(c: Count): Integer
              verify "ok" { (3) == 1 }
            { let h: {{slot}} = {{value}}; return 1; }
            """);
        var error = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.Equal(at, (error.Location.Line, error.Location.Column));
        Assert.Equal("A value of type `Count` cannot fill the `Pick` slot required here: one is a declared type "
            + "and the other is built in, and neither converts to the other. Pass a value of type `Pick`, "
            + "or declare the slot as `Count`.", error.Message);
    }

    [Fact]
    public void AStoredOptionCanWidenItsAliasPayloadIntoTheUnionCase()
    {
        const string module = """
            module Test.ReadWidenPlain
            type Count: Integer
            union Pick(Decimal, String)
            pure F(o: Option<Count>): Option<Pick>
              verify "stored" { (Some(3)) == Some(3) }
            { return o; }
            """;
        Assert.Equal(["stored: Pass"], ListSlotElementGridTests.RunRows([module], withActual: true));
    }

    /// <summary>The containers of #1477 over a <c>UserId</c> or an
    /// <c>Integer</c>: the value's type, the slot's, a value of the value's
    /// type, and the slot's spelling of the same value, whose case the
    /// element must land in for the row to pass.</summary>
    private static readonly Dictionary<string, (string Value, string Slot, string Literal, string Expected)> Shapes =
        new(StringComparer.Ordinal)
        {
            ["list"] = ("List<UserId>", "List<Choice>", "[2]", "[UserId(2)]"),
            ["map"] = ("Map<String, UserId>", "Map<String, Choice>", "Map { \"a\": 2 }", "Map { \"a\": UserId(2) }"),
            ["list-of-option"] = ("List<Option<UserId>>", "List<Option<Choice>>", "[Some(2)]", "[Some(UserId(2))]"),
            ["option-of-option"] = ("Option<Option<UserId>>", "Option<Option<Choice>>", "Some(Some(2))", "Some(Some(UserId(2)))"),
            ["integer-case"] = ("List<Integer>", "List<Choice>", "[2]", "[2]"),
        };

    /// <summary>The slots of criterion 2, each over <c>S</c> and a source
    /// <c>Src()</c> of the value's type.</summary>
    private static readonly Dictionary<string, Func<string, string, string>> Positions = new(StringComparer.Ordinal)
    {
        ["return"] = (s, expected) => $$"""
            pure F(): {{s}}
              verify "cell" { () == {{expected}} }
            { return Src(); }
            """,
        ["argument"] = (s, expected) => $$"""
            pure F(): Integer
              verify "cell" { () == 1 }
            { return Take(Src()); }
            """,
        ["field"] = (s, expected) => $$"""
            pure F(): Box
              verify "cell" { () == Box { V: {{expected}} } }
            { return Box { V: Src() }; }
            """,
        ["row-expectation"] = (s, expected) => $$"""
            pure F(): {{s}}
              verify "cell" { () == Src() }
            { return {{expected}}; }
            """,
    };

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var shape in Shapes.Keys)
            foreach (var position in Positions.Keys)
                data.Add(shape, position);
        return data;
    }

    /// <summary>
    /// A stored <c>List&lt;UserId&gt;</c>, <c>Map&lt;String, UserId&gt;</c>,
    /// <c>List&lt;Option&lt;UserId&gt;&gt;</c>, <c>Option&lt;Option&lt;UserId&gt;&gt;</c>
    /// and <c>List&lt;Integer&gt;</c> each land at the same container of
    /// <c>Choice</c>, at a return, an argument, a field and a row expectation.
    /// The row expects the case of the element's own type, so an element in
    /// the other case fails it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void AStoredContainerOfACase_LandsAtTheUnionsContainer(string shape, string position)
    {
        var (value, slot, literal, expected) = Shapes[shape];
        var module = $$"""
            module Case.Lands
            type UserId: Integer
            union Choice(UserId, Integer)
            shape Box { V: {{slot}} }
            pure Take(v: {{slot}}): Integer
              verify "take" { ({{expected}}) == 1 }
            { return 1; }
            private pure Src(): {{value}} { return {{literal}}; }
            {{Positions[position](slot, expected)}}
            """;
        Assert.Equal(["take: Pass", "cell: Pass"], ListSlotElementGridTests.RunRows([module], withActual: true));
    }

    /// <summary>Each module, and the rows it runs.</summary>
    private static readonly Dictionary<string, (string Module, string[] Rows)> Modules = new(StringComparer.Ordinal)
    {
        // #1477: a `map` callback giving `Option<UserId>` at
        // `List<Option<Choice>>`, and a `match` over an element takes the
        // `UserId` arm.
        ["i1477"] = ("""
            module CB
            type UserId: Integer
            union Choice(UserId, Integer)
            private pure Other(): Option<UserId> { return Some(2); }
            pure Same(): List<Option<Choice>> verify "cell" { () == [1].map(i => Other()) } { return [1].map(i => Other()); }
            private pure Kind(o: Option<Choice>): Integer {
              return match o {
                Some(UserId u) => 1
                Some(Integer n) => 2
                None => 0
              };
            }
            pure Arm(): Integer verify "arm" { () == 1 } { return Same().fold(0, acc => o => acc + Kind(o)); }
            """, ["cell", "arm"]),
        // Each element takes the case of its own type, through the stored
        // list as through a `let` that states the union.
        ["own-case-arms"] = ("""
            module Case.Arms
            type UserId: Integer
            union Choice(UserId, Integer)
            private pure Kind(c: Choice): Integer {
              return match c {
                UserId u => 10
                Integer n => 1
              };
            }
            private pure Ids(): List<UserId> { return [2, 3]; }
            private pure Ints(): List<Integer> { return [2]; }
            pure Arms(): Integer verify "arms" { () == 21 }
            {
              let a: List<Choice> = Ids();
              let b: List<Choice> = Ints();
              return a.fold(0, acc => c => acc + Kind(c)) + b.fold(0, acc => c => acc + Kind(c));
            }
            """, ["arms"]),
        // An element reaches a case down its alias chain.
        ["alias-to-base-case"] = ("""
            module Case.Base
            type Id: Integer
            type UserId: Id
            union Choice(Id, String)
            private pure Ids(): List<UserId> { return [2]; }
            pure F(): List<Choice> verify "cell" { () == [Id(2)] } { return Ids(); }
            """, ["cell"]),

        // A shape case: a stored `Option<Item>` and `List<Item>` land at
        // `Option<Choice>` and `List<Choice>`, and an alias over the shape
        // reaches its case; a `match` reads the shape back.
        ["shape-case"] = ("""
            module Case.Shape
            shape Item { N: Integer }
            type ItemAlias: Item
            union Choice(Item, Integer)
            private pure Kind(c: Choice): Integer {
              return match c {
                Item i => i.N
                Integer n => 0
              };
            }
            private pure Items(): List<Item> { return [Item { N: 3 }]; }
            private pure One(): Option<Item> { return Some(Item { N: 4 }); }
            private pure Aliased(): Option<ItemAlias> { return Some(ItemAlias(Item { N: 5 })); }
            pure AsList(): List<Choice> verify "list" { () == [Item { N: 3 }] } { return Items(); }
            pure AsOption(): Option<Choice> verify "option" { () == Some(Item { N: 4 }) } { return One(); }
            pure AsAlias(): Option<Choice> verify "alias" { () == Some(Item { N: 5 }) } { return Aliased(); }
            pure Row(): List<Choice> verify "row" { () == Items() } { return [Item { N: 3 }]; }
            pure Arms(): Integer verify "arms" { () == 12 }
            {
              let fromOption = match AsOption() {
                Some(c) => Kind(c)
                None => 0
              };
              let fromAlias = match AsAlias() {
                Some(c) => Kind(c)
                None => 0
              };
              return AsList().fold(0, acc => c => acc + Kind(c)) + fromOption + fromAlias;
            }
            """, ["list", "option", "alias", "row", "arms"]),

        // #1491: the issue's program, the branch alone, and the branch inside
        // `List.Repeat`.
        ["i1491"] = ("""
            module Claim
            type Id: Integer
            type UserId: Id
            union Choice(UserId, Id)
            private pure Flag(): Boolean { return true; }
            private pure Second(): Id { return 2; }
            private pure Expected(): List<List<Choice>> { return [[]]; }
            pure Same(): List<List<Choice>> verify "cell" { () == Expected() }
            {
              let es = [];
              let x = List.Repeat(if (Flag()) { es } else { [Second()] }, 1);
              let n: List<UserId> = es;
              return x;
            }
            """, ["cell"]),
        ["i1491-branch"] = ("""
            module P
            type Id: Integer
            type UserId: Id
            union Choice(UserId, Id)
            private pure Valid(): List<UserId> { return []; }
            private pure Second(): Id { return 2; }
            pure Same(f: Boolean): List<Choice> verify "cell" { (true) == [] } verify "d" { (false) == [Choice.Id(2)] }
            { return if (f) { Valid() } else { [Second()] }; }
            """, ["cell", "d"]),
        ["i1491-repeat"] = ("""
            module P
            type Id: Integer
            type UserId: Id
            union Choice(UserId, Id)
            private pure Valid(): List<UserId> { return [3]; }
            private pure Second(): Id { return 2; }
            pure Same(f: Boolean): List<List<Choice>>
              verify "cell" { (true) == [[UserId(3)]] }
              verify "d" { (false) == [[Choice.Id(2)]] }
            { return List.Repeat(if (f) { Valid() } else { [Second()] }, 1); }
            """, ["cell", "d"]),

        // A stored container of one number lands at the same container of a
        // wider one, at a return, an argument, a field, a row expectation, a
        // map's values and keys, a nested list, and in joins.
        ["widen"] = ("""
            module Case.Widen
            type Count: Integer
            shape Box { V: List<Decimal> }
            private pure Ints(): List<Integer> { return [1, 2]; }
            private pure Values(): Map<String, Integer> { return Map { "a": 1 }; }
            private pure Keys(): Map<Integer, String> { return Map { 1: "a" }; }
            private pure Counts(): List<List<Count>> { return [[1], [2]]; }
            private pure Take(xs: List<Decimal>): Integer { return xs.Length; }
            pure Ret(): List<Decimal> verify "return" { () == [1, 2] } { return Ints(); }
            pure Arg(): Integer verify "argument" { () == 2 } { return Take(Ints()); }
            pure Field(): Box verify "field" { () == Box { V: [1, 2] } } { return Box { V: Ints() }; }
            pure Row(): List<Decimal> verify "row" { () == Ints() } { return [1, 2]; }
            pure MapValues(): Map<String, Decimal> verify "values" { () == Map { "a": 1 } } { return Values(); }
            pure MapKeys(): Map<Decimal, String> verify "keys" { () == Map { 1: "a" } } { return Keys(); }
            pure Nested(): List<List<Decimal>> verify "nested" { () == [[1], [2]] } { return Counts(); }
            pure Branch(p: Boolean, ds: List<Decimal>): List<Decimal>
              verify "join" {
                (true, [1.5]) == [1, 2]
                (false, [1.5]) == [1.5]
              }
            { return if (p) { Ints() } else { ds }; }
            pure Pinned(ds: List<Decimal>): List<List<Decimal>> verify "pinned" { ([1.5]) == [[1, 2], [1.5]] }
            {
              let held = [Ints(), ds];
              return held;
            }
            """, ["return", "argument", "field", "row", "values", "keys", "nested", "Case1", "Case2", "pinned"]),

        // A union that lists a whole container as a case takes a stored list
        // as that case, and so does an element of a stored container.
        ["whole-container-case"] = ("""
            module Test.Hand
            trait Totalled {
              Number: Integer
            }
            shape Card : Totalled {
              Number: Integer
            }
            union Hand(List<Card>, List<Totalled>)
            private pure Kind(h: Hand): Integer {
              return match h {
                List<Totalled> ts => 2
                List<Card> cs => 1
              };
            }
            private pure Cards(): List<Card> { return [Card { Number: 3 }]; }
            private pure Hands(): List<List<Card>> { return [[Card { Number: 3 }]]; }
            pure Whole(): Integer verify "whole" { () == 1 } { return Kind(Cards()); }
            pure Each(): Integer verify "each" { () == 1 }
            {
              let hands: List<Hand> = Hands();
              return hands.fold(0, acc => h => acc + Kind(h));
            }
            """, ["whole", "each"]),
        // A body equality compares a stored list of a case with a list of
        // the union as the row form does: each element enters its case
        // first, so a `UserId` equals the `UserId` case and not the
        // `Integer` one, in either order, with `!=`, and one layer down.
        ["body-equality"] = ("""
            module Case.Equal
            type UserId: Integer
            union Choice(UserId, Integer)
            pure Same(a: List<UserId>, b: List<Choice>): Boolean
              verify "same" { ([1], [UserId(1)]) == true }
              verify "othercase" { ([1], [1]) == false }
            {
              return a == b;
            }
            pure Reversed(a: List<UserId>, b: List<Choice>): Boolean
              verify "reversed" { ([1], [UserId(1)]) == true }
            {
              return b == a;
            }
            pure Differs(a: List<UserId>, b: List<Choice>): Boolean
              verify "differs" { ([1], [1]) == true }
            {
              return a != b;
            }
            pure Nested(a: List<Option<UserId>>, b: List<Option<Choice>>): Boolean
              verify "nested" { ([Some(1)], [Some(UserId(1))]) == true }
            {
              return a == b;
            }
            """, ["same", "othercase", "reversed", "differs", "nested"]),
        // An alias over a union with type cases and the union it names
        // agree inside a container, as any alias and its base do (§3.6): a
        // stored `List<Pick>` and `Option<Pick>` land at `List<Choice>` and
        // `Option<Choice>`, and the two lists join at `List<Choice>`.
        ["alias-over-union"] = ("""
            module Case.AliasUnion
            type UserId: Integer
            union Choice(UserId, Integer)
            type Pick: Choice
            private pure Picks(c: Choice): List<Pick> { return [c]; }
            private pure Maybe(c: Choice): Option<Pick> { return Some(c); }
            pure AsList(c: Choice): List<Choice> verify "list" { (2) == [2] } { return Picks(c); }
            pure AsOption(c: Choice): Option<Choice> verify "option" { (UserId(2)) == Some(UserId(2)) } { return Maybe(c); }
            pure Joined(f: Boolean, c: Choice): Integer
              verify "picks" { (true, 2) == 1 }
              verify "choices" { (false, 2) == 1 }
            {
              let ps: List<Pick> = [c];
              let cs: List<Choice> = [c];
              let v = if (f) { ps } else { cs };
              return v.Length;
            }
            """, ["list", "option", "picks", "choices"]),
        // An option of a scalar converts its payload as a whole value does
        // (§3.15.1): an `Option<Integer>` widens into the `Decimal` case of
        // `Amount`, at a return, a row, an argument and a field, and so does
        // an `Option<Count>` through its base; the `match` takes the
        // `Decimal` arm. An `Option<Integer>` enters the `Qty` case of
        // `Pick` by its one step into the alias, which has no check.
        ["option-payload"] = ("""
            module Case.Payload
            type Count: Integer
            type Qty: Integer
            union Amount(Decimal, String)
            union Pick(Qty, String)
            shape Box { V: Option<Amount> }
            private pure Kind(a: Amount): Integer {
              return match a {
                Decimal d => 1
                String s => 2
              };
            }
            private pure Take(a: Option<Amount>): Integer {
              return match a {
                Some(x) => Kind(x)
                None => 0
              };
            }
            pure G(o: Option<Integer>): Option<Amount>
              verify "return" {
                (Some(3)) == Some(3)
                (None) == None
              }
            { return o; }
            pure Arm(o: Option<Integer>): Integer verify "arm" { (Some(3)) == 1 }
            {
              return match G(o) {
                Some(a) => Kind(a)
                None => 0
              };
            }
            pure Arg(o: Option<Count>): Integer verify "argument" { (Some(3)) == 1 } { return Take(o); }
            pure Field(o: Option<Integer>): Box verify "field" { (Some(3)) == Box { V: Some(3) } } { return Box { V: o }; }
            pure ToAlias(o: Option<Integer>): Integer verify "toalias" { (Some(3)) == 1 }
            {
              let x: Option<Pick> = o;
              return match x {
                Some(Qty q) => 1
                Some(String s) => 2
                None => 0
              };
            }
            """, ["Case1", "Case2", "arm", "argument", "field", "toalias"]),
        // A whole value that enters a case through an alias with a check is
        // a landing of that alias (#751): under a clause that carries the
        // check's rejection it rejects, and under a guard that restates the
        // check it runs.
        ["checked-case"] = ("""
            module Case.Checked
            error E { Bad }
            type Qty: Integer
              check value > 0 rejects E.Bad
              verify "boundary" {
                (0) rejects E.Bad
                (1) == 1
              }
            union Pick(Qty, String)
            private pure Kind(p: Pick): Integer {
              return match p {
                Qty q => q.Value
                String s => 0
              };
            }
            pure Carried(n: Integer): Integer
              rejects E
              verify "kept" { (3) == 3 }
              verify "rejected" { (0) rejects E.Bad }
            {
              let x: Pick = n;
              return Kind(x);
            }
            pure Guarded(n: Integer): Integer
              verify "guarded" { (3) == 3 }
              verify "skipped" { (0) == 0 }
            {
              if (n > 0) {
                let x: Pick = n;
                return Kind(x);
              }
              return 0;
            }
            """, ["kept", "rejected", "guarded", "skipped", "Case1", "Case2"]),
        // Two maps whose keys and values widen in opposite directions join
        // at the wider number at each layer (criterion 6), and a branch of
        // `[Some(1.5)]` beside a stored `List<Option<Integer>>` joins at
        // `List<Option<Rational>>` and keeps `1.5`.
        ["crossed-join"] = ("""
            module Case.Crossed
            pure Maps(f: Boolean, a: Map<Integer, Decimal>, b: Map<Decimal, Integer>): Integer
              verify "left" { (true, Map { 1: 1.5 }, Map { 2.5: 2, 3.5: 3 }) == 1 }
              verify "right" { (false, Map { 1: 1.5 }, Map { 2.5: 2, 3.5: 3 }) == 2 }
            {
              let v = if (f) { a } else { b };
              return v.Length;
            }
            pure Kept(p: Boolean, xs: List<Option<Integer>>): List<Option<Rational>>
              verify "kept" { (true, [Some(1)]) == [Some(1.5)] }
              verify "stored" { (false, [Some(2)]) == [Some(2)] }
            {
              let v = if (p) { [Some(1.5)] } else { xs };
              return v;
            }
            """, ["left", "right", "kept", "stored"]),
    };

    public static TheoryData<string> Forms() => [.. Modules.Keys];

    [Theory]
    [MemberData(nameof(Forms))]
    public void AStoredContainer_LandsAndItsRowsPass(string form)
    {
        var (module, rows) = Modules[form];
        Assert.Equal(rows.Select(row => $"{row}: Pass"), ListSlotElementGridTests.RunRows([module], withActual: true));
    }

    /// <summary>
    /// A stored container whose element enters no case of the slot's union,
    /// or is built in where the slot's element is declared (or the reverse),
    /// or narrows, is one <c>TRULIC2147</c> at the value that names the
    /// element pair. Each was the host's error before.
    /// </summary>
    [Theory]
    [InlineData("List<Integer>", "List<Item>", "Integer", "Item", false)]
    [InlineData("List<Item>", "List<Integer>", "Item", "Integer", false)]
    [InlineData("Option<Integer>", "Option<Item>", "Integer", "Item", false)]
    [InlineData("List<UserId>", "List<Item>", "UserId", "Item", false)]
    [InlineData("List<Integer>", "List<Color>", "Integer", "Color", false)]
    [InlineData("Option<Choice>", "Option<UserId>", "Choice", "UserId", false)]
    [InlineData("List<String>", "List<Choice>", "String", "Choice", true)]
    [InlineData("Option<String>", "Option<Choice>", "String", "Choice", true)]
    [InlineData("List<Decimal>", "List<Choice>", "Decimal", "Choice", true)]
    [InlineData("List<Option<String>>", "List<Option<Choice>>", "String", "Choice", true)]
    [InlineData("Map<String, String>", "Map<String, Choice>", "String", "Choice", true)]
    public void AStoredContainerOfNoCase_IsRefusedAtTheValue(
        string value, string slot, string valueElement, string slotElement, bool union)
    {
        var (at, _, module) = StoredContainerScalarGridTests.Unmark($$"""
            module Case.Refused
            type UserId: Integer
            shape Item { N: Integer }
            enum Color { Red }
            union Choice(UserId, Integer)
            union Pick(UserId, String)
            private pure F(x: {{value}}): {{slot}} { return @x; }
            """);
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, refusal.Code);
        Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
        var reason = union
            ? $"`{valueElement}` is the type of no case of `{slotElement}`, nor an alias over one"
            : "one is a declared type and the other is built in, and neither converts to the other";
        Assert.Equal(
            $"A value of type `{value}` cannot fill the `{slot}` slot required here: it holds `{valueElement}` where "
            + $"`{slotElement}` is required: {reason}. Pass a value of type `{slot}`, or declare the slot as `{value}`.",
            refusal.Message);
    }

    /// <summary>A row whose expected value is a stored container of no case
    /// is the equality rule's one <c>TRULIC2147</c>, naming both sides.</summary>
    [Fact]
    public void ARowExpectationOfNoCase_IsRefusedAtTheRow()
    {
        var (at, _, module) = StoredContainerScalarGridTests.Unmark("""
            module Case.Row
            shape Item { N: Integer }
            private pure Ints(): List<Integer> { return [1]; }
            pure F(): List<Item>
              verify "row" { @() == Ints() }
            { return []; }
            """);
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, refusal.Code);
        Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
        Assert.Equal(
            "`List<Item> == List<Integer>` is not an equality this language defines: one holds `Item` where the other "
            + "holds `Integer`, and one is a declared type and the other is built in, and neither converts to the other. "
            + "Compare two values of one type.",
            refusal.Message);
    }

    /// <summary>
    /// A stored element that fills a case of the slot's union only in a way
    /// no element enters it names why: it converts to two cases and is the
    /// type of neither, as <c>TRULIC2168</c> says of a whole value; it
    /// reaches its case by a step other than its own type or its alias
    /// chain; or the slot is an alias over the union, which takes the union
    /// and not a case of it.
    /// </summary>
    [Theory]
    [InlineData("List<Small>", "List<Choice>", "Small", "Choice",
        "`Small` converts to 2 cases of `Choice`, `Count` and `Integer`, and is the type of none of them, so nothing picks one")]
    [InlineData("List<Integer>", "List<Amount>", "Integer", "Amount",
        "`Integer` reaches the `Decimal` case of `Amount` only by a widening, and an element enters a case only as its own type or down its alias chain")]
    [InlineData("List<Integer>", "List<Pick>", "Integer", "Pick",
        "`Integer` reaches the `UserId` case of `Pick` only by a step into an alias, and an element enters a case only as its own type or down its alias chain")]
    [InlineData("List<Count>", "List<Picked>", "Count", "Picked",
        "`Picked` is an alias over the union `Choice`, and takes a `Choice`, not one of its cases")]
    public void AnElementThatEntersNoCase_IsRefusedWithItsReason(
        string value, string slot, string valueElement, string slotElement, string reason)
    {
        var (at, _, module) = StoredContainerScalarGridTests.Unmark($$"""
            module Case.Reason
            type Count: Integer
            type Small: Count
            type UserId: Integer
            union Choice(Count, Integer)
            union Amount(Decimal, String)
            union Pick(UserId, String)
            type Picked: Choice
            private pure F(x: {{value}}): {{slot}} { return @x; }
            """);
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, refusal.Code);
        Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
        Assert.Equal(
            $"A value of type `{value}` cannot fill the `{slot}` slot required here: it holds `{valueElement}` where "
            + $"`{slotElement}` is required: {reason}. Pass a value of type `{slot}`, or declare the slot as `{value}`.",
            refusal.Message);
    }

    /// <summary>
    /// Outside a container, a union beside a value of one of its cases is
    /// no equality this language defines, as before: the value enters the
    /// union only at a slot, and an equality converts neither operand. Only
    /// two stored containers compare a case with its union. A case written
    /// first is refused too where it fills its case only through a trait
    /// or is ambiguous, since the host cannot compare those either.
    /// </summary>
    [Theory]
    [InlineData("c: Choice, i: Item", "@c == i", "`Choice == Item` is not an equality this language defines: `Choice` and `Item` are different declarations, and a declared type converts to no other.")]
    [InlineData("c: Choice, k: Color", "@c == k", "`Choice == Color` is not an equality this language defines: `Choice` and `Color` are different declarations, and a declared type converts to no other.")]
    [InlineData("o: Outer, c: Choice", "@o == c", "`Outer == Choice` is not an equality this language defines: `Outer` and `Choice` are different declarations, and a declared type converts to no other.")]
    [InlineData("w: Who, p: Person", "@w == p", "`Who == Person` is not an equality this language defines: `Who` and `Person` are different declarations, and a declared type converts to no other.")]
    [InlineData("u: U, s: S", "@u == s", "`U == S` is not an equality this language defines: `U` and `S` are different declarations, and a declared type converts to no other.")]
    [InlineData("w: Who, p: Person", "@p == w", "`Person == Who` is not an equality this language defines: `Person` fills the `Named` case of `Who` only through its trait, and an equality converts neither operand.")]
    [InlineData("u: U, s: S", "@s == u", "`S == U` is not an equality this language defines: `S` converts to 2 cases of `U`, `SA` and `SB`, and is the type of none of them, so nothing picks one.")]
    public void AUnionBesideACaseOutsideAContainer_IsRefused(string parameters, string body, string message)
    {
        var (at, _, module) = StoredContainerScalarGridTests.Unmark($$"""
            module Case.ScalarEq
            trait Named { Name: String }
            shape Person : Named { Name: String }
            shape Item { N: Integer }
            shape S { N: Integer }
            type SA: S
            type SB: S
            enum Color { Red }
            union Choice(Item, Color)
            union Outer(Choice, String)
            union Who(Named, Integer)
            union U(SA, SB)
            private pure F({{parameters}}): Boolean { return {{body}}; }
            """);
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, refusal.Code);
        Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
        Assert.Equal(message + " Compare two values of one type.", refusal.Message);
    }

    /// <summary>
    /// Two options whose payloads compare as no scalar pair does are no
    /// equality either: an equality converts neither operand, so an
    /// <c>Option&lt;Integer&gt;</c> beside an option of a union whose case
    /// it reaches by a widening or a step into an alias, checked or not, is
    /// refused as <c>Integer == Pick</c> is.
    /// </summary>
    [Theory]
    [InlineData("Option<Integer>", "Option<Pick>", "Integer", "Pick",
        "`Integer` reaches the `Qty` case of `Pick` only by a step into an alias, and an element enters a case only as its own type or down its alias chain")]
    [InlineData("Option<Integer>", "Option<Amount>", "Integer", "Amount",
        "`Integer` reaches the `Decimal` case of `Amount` only by a widening, and an element enters a case only as its own type or down its alias chain")]
    public void AnOptionPayloadEqualityTheScalarRuleRefuses_IsRefused(
        string left, string right, string leftElement, string rightElement, string reason)
    {
        var (at, _, module) = StoredContainerScalarGridTests.Unmark($$"""
            module Case.PayloadEq
            error E { Bad }
            type Qty: Integer
              check value > 0 rejects E.Bad
            union Pick(Qty, String)
            union Amount(Decimal, String)
            private pure F(a: {{left}}, b: {{right}}): Boolean { return @a == b; }
            private pure G(a: Integer, b: Pick): Boolean { return a == b; }
            """);
        var refusals = SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Equal(2, refusals.Count);
        Assert.All(refusals, refusal => Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, refusal.Code));
        var refusal = refusals.Single(r => (r.Location.Line, r.Location.Column) == at);
        Assert.Equal(
            $"`{left} == {right}` is not an equality this language defines: one holds `{leftElement}` where the other "
            + $"holds `{rightElement}`, and {reason}. Compare two values of one type.",
            refusal.Message);
    }

    /// <summary>A whole value that enters a case through an alias with a
    /// check raises the check's rejection on the function's clause, so the
    /// clause's member is used, not dead (<c>TRULIC3003</c>), as for a
    /// landing at the alias itself.</summary>
    [Fact]
    public void ACaseLandingThroughACheckedAlias_UsesTheClause()
    {
        var (module, _) = Modules["checked-case"];
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics;
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("union Choice(Item, Integer)", "It()")]
    [InlineData("union Choice(Named, Integer)", "Pe()")]
    public void ARowOfACaseAtAUnionFunction_UsesTheReturnSlot(string union, string value)
    {
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Case.RowEq
            trait Named { Name: String }
            shape Person : Named { Name: String }
            shape Item { N: Integer }
            {{union}}
            private pure It(): Item { return Item { N: 1 }; }
            private pure Pe(): Person { return Person { Name: "a" }; }
            pure R(): Choice verify "r" { () == {{value}} } { return Pick(); }
            private pure Pick(): Choice { return {{value}}; }
            """], withActual: false);
        Assert.Equal(["r: Pass"], rows);
    }

    /// <summary>Two maps with no join at a layer part there: the keys
    /// widen, so the refusal names the values that do not.</summary>
    [Fact]
    public void MapsWhoseValuesHaveNoJoin_AreRefusedAtTheValues()
    {
        var (at, _, module) = StoredContainerScalarGridTests.Unmark("""
            module Case.MapPart
            private pure F(f: Boolean, a: Map<Integer, String>, b: Map<Decimal, Integer>): Integer {
              let v = if (f) { a } else { @b };
              return v.Length;
            }
            """);
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, refusal.Code);
        Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
        Assert.Contains("`String` and `Integer` are different types, and neither converts to the other", refusal.Message);
    }

    /// <summary>
    /// A <c>map</c> whose callback builds a stored list that differs from
    /// the slot's element by aliases alone is converted as a whole value
    /// after the call, as before this change, while one whose elements
    /// widen lands each element in its callback, with no second
    /// conversion (<c>ConversionLattice.StoredLandsThroughAliases</c>).
    /// </summary>
    [Theory]
    [InlineData("List<List<UserId>>",
        "global::Trulic.Runtime.TrulicList.From<global::Trulic.Runtime.TrulicList<UserId>>((global::Trulic.Runtime.TrulicList.From<global::Trulic.Runtime.TrulicList<long>>(",
        null)]
    [InlineData("List<List<Decimal>>",
        "global::Trulic.Runtime.TrulicList.From<global::Trulic.Runtime.TrulicList<decimal>>(global::Trulic.Runtime.TrulicSequence.Elements<long>(global::Trulic.Runtime.TrulicList.Of<long>(1)).Select<long, global::Trulic.Runtime.TrulicList<decimal>>((long i) => global::Trulic.Runtime.TrulicList.Of<decimal>(n)))",
        "global::Trulic.Runtime.TrulicList.From<global::Trulic.Runtime.TrulicList<decimal>>((global::")]
    public void AMapCallbackList_IsConvertedOnce(string result, string emitted, string? absent)
    {
        var module = TrulicParser.Parse($$"""
            module F
            type UserId: Integer
            pure Same(n: Integer): {{result}} { return [1].map(i => [n]); }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var functions = Assert.Single(
            CodeGenPipeline.EmitProject([module], ["F.trulic"], config: null), e => e.HintName == "FFunctions.g.cs");
        Assert.Contains(emitted, functions.SourceText);
        if (absent is not null)
            Assert.DoesNotContain(absent, functions.SourceText);
    }
}
