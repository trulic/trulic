using Trulic.Compiler.Analysis;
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
    [InlineData("List<Integer>", "List<Pick>", "Integer", "Pick", true)]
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
}
