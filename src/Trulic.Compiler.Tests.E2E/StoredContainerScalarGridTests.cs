using System.Globalization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A stored container converts its elements one by one (§3.6): a value the
/// host already holds as a list, a map or an option of one scalar fills a slot
/// of another only where each element lands. A <c>Map&lt;String,
/// Integer&gt;</c> parameter returned as a <c>Map&lt;String, Count&gt;</c>
/// passed analysis and was the host's CS0029 before. Each refused cell is one
/// diagnostic at its value; each legal cell compiles and its rows pass.
/// <para>
/// The grid crosses the container, the pair of scalars (the value's and the
/// slot's), the position of the slot, and an alias around the whole value
/// type or the whole slot type. A legal cell is a pair of one base (the same
/// scalar, or an alias at its own base), a number that widens
/// (<c>Integer</c> or <c>Count</c> at <c>Decimal</c>), an element
/// that enters the case of its own type of a union, or a row expectation of
/// two numbers, which the row compares after it converts each element. Every
/// other cell is refused: <c>TRULIC2115</c> at a slot and the equality rule's
/// <c>TRULIC2116</c> at a row expectation for two scalars, and
/// <c>TRULIC2147</c> at either for a <c>String</c> at the union. Every legal landing goes through
/// one conversion, whether the slot is declared, a fold's accumulator, the
/// type a use gives a <c>let</c>, or an alias on a row's expected side, and
/// whether the container is a <c>List</c>, an <c>Option</c>, a <c>Map</c> or
/// a <c>Result</c> (§3.3.1). The axes are hand-kept: a
/// container, a pair, a position or an alias the language adds is not crossed
/// until an axis here names it, and <see cref="TheGrid_CrossesEveryAxis"/>
/// pins each axis's size.
/// </para>
/// </summary>
public sealed class StoredContainerScalarGridTests
{
    public static IEnumerable<object[]> DifferentKindLandings() =>
        from pair in new (string Value, string Slot, string Input, string Expected)[]
        {
            ("List<Integer>", "Map<String, Integer>", "[1]", "Map { \"a\": 1 }"),
            ("Map<String, List<Integer>>", "Map<String, Integer>", "Map { \"a\": [1] }", "Map { \"a\": 1 }"),
            ("Option<Integer>", "Map<String, Integer>", "Some(1)", "Map { \"a\": 1 }"),
            ("Option<Integer>", "List<Integer>", "Some(1)", "[1]"),
            ("Map<String, Integer>", "List<Integer>", "Map { \"a\": 1 }", "[1]"),
            ("List<Integer>", "Option<Integer>", "[1]", "Some(1)"),
            ("Integer", "Option<List<Integer>>", "1", "Some([1])"),
            ("Integer", "Option<Map<String, Integer>>", "1", "Some(Map { \"a\": 1 })"),
            ("Option<Count>", "Option<String>", "Some(1)", "Some(\"1\")"),
        }
        from position in new[] { "return", "argument", "field", "case-payload", "typed-let", "row-input" }
        select new object[] { pair.Value, pair.Slot, pair.Input, pair.Expected, position };

    [Theory]
    [MemberData(nameof(DifferentKindLandings))]
    public void IncompatibleContainerLandingsAreRefusedAtTheSlot(
        string value, string slot, string input, string expected, string position)
    {
        var (at, _, module) = Unmark(Marked(value, slot, input, expected, position, "none"));
        var source = Positions[position].Source;
        var message = value switch
        {
            "Map<String, List<Integer>>" => SlotLead(value, slot, source)
                + "a map converts its values one by one, and `List<Integer>` values do not fill `Integer` values: "
                + "one is a container and the other is not. Declare the value as a `Map<String, Integer>` "
                + "(a `let` takes an annotation), or declare the slot as a `Map<String, List<Integer>>`.",
            "Option<Count>" => Message("option", "payload", value, slot, slot, "Count", "String", source),
            _ => KindRefusal(value, slot, source),
        };
        AssertSlotRefusal(module, at, message);
    }

    [Theory]
    [InlineData("List<Integer>", "Map<String, Integer>", "[n]", "Map { \"a\": 1 }")]
    [InlineData("Integer", "Option<Integer>", "n", "Some(1)")]
    public void ContainerBuildersKeepTheirSlotRefusals(string value, string slot, string expression, string expected)
    {
        var (at, _, module) = Unmark($$"""
            module Grid.ContainerKinds
            pure F(n: Integer): {{slot}}
              verify "cell" { (1) == {{expected}} }
            { return @{{expression}}; }
            """);
        var message = value == "Integer"
            ? SlotLead(value, slot, "") + "`Integer` is not an option, and nothing wraps a value in `Some`. Write `Some(…)` around it."
            : KindRefusal(value, slot);
        AssertSlotRefusal(module, at, message);
    }

    [Fact]
    public void TypedMapEntriesAndNestedUpdatesWidenStoredMaps()
    {
        const string module = """
            module Probe.Test
            shape Inner { V: Map<String, Decimal> }
            shape Outer { I: Inner }

            pure F(m: Map<String, Integer>): Map<String, Map<String, Decimal>>
              verify "one" { (Map { "a": 1 }) == Map { "a": Map { "a": 1 } } }
            { return Map<String, Map<String, Decimal>> { "a": m }; }

            pure G(m: Map<String, Integer>, b: Outer): Outer
              verify "one" { (Map { "a": 1 }, Outer { I: Inner { V: Map { "a": 1 } } }) == Outer { I: Inner { V: Map { "a": 1 } } } }
            { return b with { I.V: m }; }
            """;
        Assert.Equal(["one: Pass", "one: Pass"], ListSlotElementGridTests.RunRows([module], withActual: true));
    }

    [Theory]
    [InlineData("Map<String, Map<String, Decimal>>", "Map<String, Map<String, Decimal>> { \"a\": @m }")]
    [InlineData("Outer", "b with { I.V: @m }")]
    public void TypedMapEntriesAndNestedUpdatesRefuseIncompatibleMaps(string result, string expression)
    {
        var (at, _, module) = Unmark($$"""
            module Probe.Test
            shape Inner { V: Map<String, Decimal> }
            shape Outer { I: Inner }
            private pure F(m: Map<String, String>, b: Outer): {{result}} { return {{expression}}; }
            """);
        AssertSlotRefusal(module, at, Message("map-value", "value", "Map<String, String>", "Map<String, Decimal>",
            "Map<String, Decimal>", "String", "Decimal", ""));
    }

    [Theory]
    [InlineData("let b = Box<Option<Integer>>.Full(@m);", " by payload 1 of variant 'Box.Full'")]
    [InlineData("let b: Box<Option<Integer>> = Box.Full(@m);", " by payload 1 of variant 'Box.Full'")]
    [InlineData("let b: Box<Option<Integer>> = Box.Full { V: @m };", "")]
    [InlineData("let h = Holder<Option<Integer>> { V: @m };", " by field 'V' of 'Holder'")]
    public void InstantiatedOptionSlotsRefuseStoredLists(string statement, string source)
    {
        var (at, _, module) = Unmark($$"""
            module Probe.OptionSlotKinds
            type Plain: Integer
            union Box<T> { Full(V: T) }
            shape Holder<T> { V: T }
            pure F(m: List<Plain>): Integer
              verify "ok" { ([3]) == 0 }
            { {{statement}} return 0; }
            """);
        AssertSlotRefusal(module, at, KindRefusal("List<Plain>", "Option<Integer>", source));
    }

    [Theory]
    [InlineData("let o: Option<Prices> = @m;", "")]
    [InlineData("let o: Option<Prices> = @Map<String, B> { \"a\": b };", "")]
    [InlineData("let h = Holder<Option<Prices>> { V: @m };", " by field 'V' of 'Holder'")]
    [InlineData("let h = Holder<Option<Prices>> { V: @Map<String, B> { \"a\": b } };", " by field 'V' of 'Holder'")]
    public void CheckedOptionSlotsRefuseStoredAndWrittenMaps(string statement, string source)
    {
        var (at, _, module) = Unmark($$"""
            module Probe.OptionSlotKinds
            shape Holder<T> { V: T }
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type Prices: Map<String, BA>
              check value.Length > 1 rejects E.Bad
              verify "short" { (Map { "a": BA(B { N: 3 }) }) rejects E.Bad }
            pure F(m: Map<String, B>, b: B): Integer
              verify "ok" { (Map { "a": B { N: 3 } }, B { N: 3 }) == 0 }
            { {{statement}} return 0; }
            """);
        AssertSlotRefusal(module, at, KindRefusal("Map<String, B>", "Option<Prices>", source));
    }

    private static string SlotLead(string value, string slot, string source) =>
        $"A value of type `{value}` cannot fill the `{slot}` slot required here{source}: ";

    private static string KindRefusal(string value, string slot, string source = "") =>
        SlotLead(value, slot, source) + $"`{value}` and `{slot}` have incompatible kinds. Pass a value of type `{slot}`.";

    private static void AssertSlotRefusal(string module, (int Line, int Column) at, string message)
    {
        var error = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.Equal(at, (error.Location.Line, error.Location.Column));
        Assert.Equal(message, error.Message);
    }

    /// <summary>The containers: the type over a scalar <c>{0}</c>, a value of
    /// it over a scalar literal <c>{0}</c>, the part a slot refusal names (of
    /// the outer list or map, inside any <c>Option</c>), and the part a row
    /// refusal names (of the outer container).</summary>
    private static readonly Dictionary<string, (string Type, string Value, string Part, string RowPart)> Containers =
        new(StringComparer.Ordinal)
        {
            ["list"] = ("List<{0}>", "[{0}]", "element", "element"),
            ["map-value"] = ("Map<String, {0}>", "Map {{ \"a\": {0} }}", "value", "value"),
            ["map-key"] = ("Map<{0}, String>", "Map {{ {0}: \"a\" }}", "key", "key"),
            ["option"] = ("Option<{0}>", "Some({0})", "payload", "payload"),
            ["list-of-map"] = ("List<Map<String, {0}>>", "[Map {{ \"a\": {0} }}]", "element", "element"),
            ["option-of-map"] = ("Option<Map<String, {0}>>", "Some(Map {{ \"a\": {0} }})", "value", "payload"),
            // No pure function builds a `Result`, so its value is the empty
            // list: the cell proves the landing compiles and the rows run.
            // `LandingConversionE2ETests` lands populated arms.
            ["result-success"] = ("List<Result<{0}, String>>", "[]", "element", "element"),
            ["result-error"] = ("List<Result<String, {0}>>", "[]", "element", "element"),
        };

    /// <summary>The scalar pairs: the value's scalar and the slot's.
    /// <c>Count</c> is an alias over <c>Integer</c>, <c>Money</c> one over
    /// <c>Decimal</c>, and <c>Choice</c> the union <c>Choice(Count,
    /// Integer)</c>, whose cases a stored element of either type enters
    /// (§3.5.3). An <c>Integer</c> widens into <c>Money</c>; a <c>Count</c>
    /// does not, since an alias converts to its base, never to another
    /// alias.</summary>
    private static readonly (string Value, string Slot)[] Pairs =
    [
        ("Integer", "Decimal"),
        ("Integer", "String"),
        ("Count", "Decimal"),
        ("Decimal", "Integer"),
        ("Integer", "Integer"),
        ("Count", "Integer"),
        ("Integer", "Count"),
        ("Count", "Choice"),
        ("Integer", "Choice"),
        ("String", "Choice"),
        ("Count", "Money"),
        ("Integer", "Money"),
    ];

    /// <summary>Where an alias stands: nowhere, around the whole slot type
    /// (<c>type SlotAlias: …</c>), or around the whole value type
    /// (<c>type ValueAlias: …</c>).</summary>
    private static readonly string[] Aliases = ["none", "slot", "value"];

    /// <summary>The base of each scalar the pairs name.</summary>
    private static readonly Dictionary<string, string> Bases = new(StringComparer.Ordinal)
    {
        ["Integer"] = "Integer",
        ["Count"] = "Integer",
        ["Decimal"] = "Decimal",
        ["String"] = "String",
        ["Choice"] = "Choice",
        ["Money"] = "Decimal",
    };

    /// <summary>A literal of each scalar. A legal cell writes <c>1</c> on
    /// both sides, so its rows pass.</summary>
    private static readonly Dictionary<string, string> Literals = new(StringComparer.Ordinal)
    {
        ["Integer"] = "1",
        ["Count"] = "1",
        ["Decimal"] = "1.5",
        ["String"] = "\"1\"",
        ["Choice"] = "1",
        ["Money"] = "1.5",
    };

    /// <summary>The prose name of each base, written down here so that the
    /// expected message does not come from the compiler's own table.</summary>
    private static readonly Dictionary<string, string> Described = new(StringComparer.Ordinal)
    {
        ["Integer"] = "an `Integer`",
        ["Decimal"] = "a `Decimal`",
        ["String"] = "a `String`",
    };

    /// <summary>
    /// The positions. Each writes the function <c>F</c> from the value type
    /// <c>V</c>, the slot type <c>S</c>, a value literal <c>v</c> and a slot
    /// literal <c>s</c>, and gives the source the message names. <c>@</c>
    /// marks where a refusal points: the stored value, or the row whose
    /// expectation it is. <c>Box</c> has a field <c>V: S</c>, <c>Holder</c> a
    /// case <c>Hold(V: S)</c>, and <c>Gen&lt;T&gt;</c> a field <c>V: T</c>.
    /// </summary>
    internal static readonly Dictionary<string, (Func<string, string, string, string, string> Function, string Source)> Positions =
        new(StringComparer.Ordinal)
        {
            ["return"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}): {{s}}
                  verify "cell" { ({{value}}) == {{slot}} }
                {
                  return @src;
                }
                """, ""),
            ["argument"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}): Integer
                  verify "cell" { ({{value}}) == 1 }
                {
                  return Take(@src);
                }
                """, " by parameter 'v' of function 'Take'"),
            ["field"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}): Box
                  verify "cell" { ({{value}}) == Box { V: {{slot}} } }
                {
                  return Box { V: @src };
                }
                """, " by field 'V' of 'Box'"),
            ["generic-field"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}): Gen<{{s}}>
                  verify "cell" { ({{value}}) == Gen { V: {{slot}} } }
                {
                  return Gen { V: @src };
                }
                """, " by field 'V' of 'Gen'"),
            ["with"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}, b: Box): Box
                  verify "cell" { ({{value}}, Box { V: {{slot}} }) == Box { V: {{slot}} } }
                {
                  return b with { V: @src };
                }
                """, " by field 'V' of 'Box'"),
            ["generic-with"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}, g: Gen<{{s}}>): Gen<{{s}}>
                  verify "cell" { ({{value}}, Gen { V: {{slot}} }) == Gen { V: {{slot}} } }
                {
                  return g with { V: @src };
                }
                """, " by field 'V' of 'Gen'"),
            ["case-payload"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}): Holder
                  verify "cell" { ({{value}}) == Holder.Hold({{slot}}) }
                {
                  return Holder.Hold(@src);
                }
                """, " by payload 1 of variant 'Holder.Hold'"),
            ["typed-let"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}): {{s}}
                  verify "cell" { ({{value}}) == {{slot}} }
                {
                  let held: {{s}} = @src;
                  return held;
                }
                """, ""),
            ["map-entry"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}): Map<String, {{s}}>
                  verify "cell" { ({{value}}) == Map { "k": {{slot}} } }
                {
                  return Map { "k": @src };
                }
                """, ""),
            ["row-input"] = ((v, s, value, slot) => $$"""
                pure F(x: {{s}}): Integer
                  verify "cell" { (@Src()) == 1 }
                {
                  return 1;
                }
                """, " by parameter 'x' of function 'F'"),
            ["row-expectation"] = ((v, s, value, slot) => $$"""
                pure F(): {{s}}
                  verify "cell" { @() == Src() }
                {
                  return {{slot}};
                }
                """, ""),
            ["fold-step"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}, seed: {{s}}): {{s}}
                  verify "cell" { ({{value}}, {{slot}}) == {{slot}} }
                {
                  return [1].fold(seed, acc => i => @src);
                }
                """, ""),
            // A step that builds its value: a list literal at a list
            // accumulator and a `Some` at an option one.
            ["fold-list-step"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}, seed: List<{{s}}>): List<{{s}}>
                  verify "cell" { ({{value}}, [{{slot}}]) == [{{slot}}] }
                {
                  return [1].fold(seed, acc => i => [@src]);
                }
                """, ""),
            ["fold-some-step"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}, seed: Option<{{s}}>): Option<{{s}}>
                  verify "cell" { ({{value}}, Some({{slot}})) == Some({{slot}}) }
                {
                  return [1].fold(seed, acc => i => ^Some(@src));
                }
                """, ""),
            ["pinned-let"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}, other: {{s}}): List<{{s}}>
                  verify "cell" { ({{value}}, {{slot}}) == [{{slot}}, {{slot}}] }
                {
                  let held = [@src, other];
                  return held;
                }
                """, " by the use that types it"),
            ["list-element"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}): List<{{s}}>
                  verify "cell" { ({{value}}) == [{{slot}}] }
                {
                  return [@src];
                }
                """, ""),
            ["some-payload"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}): Option<{{s}}>
                  verify "cell" { ({{value}}) == Some({{slot}}) }
                {
                  return ^Some(@src);
                }
                """, ""),
            ["branch"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}, other: {{s}}, n: Integer): {{s}}
                  verify "cell" { ({{value}}, {{slot}}, 1) == {{slot}} }
                {
                  return if (n > 0) { @src } else { other };
                }
                """, ""),
            ["map-callback"] = ((v, s, value, slot) => $$"""
                pure F(src: {{v}}): List<{{s}}>
                  verify "cell" { ({{value}}) == [{{slot}}] }
                {
                  return ^[1].map(i => @src);
                }
                """, ""),
            // The slot's own builder on a row's expected side, at an alias
            // over the slot when the cell has one (#1469); the value plays no
            // part, so every cell is legal.
            ["alias-expectation"] = ((v, s, value, slot) => $$"""
                pure F(): {{s}}
                  verify "cell" { @() == {{slot}} }
                {
                  return {{slot}};
                }
                """, ""),
        };

    /// <summary>The cells the grid leaves out, with the reason: a list
    /// literal of two option spellings is <c>TRULIC2121</c> before any slot
    /// judges it, and lifting that is a typing change, not a landing.</summary>
    private static bool IsOmitted(string container, string position) =>
        position == "pinned-let" && container is "option" or "option-of-map";

    public static TheoryData<string, string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string, string>();
        foreach (var container in Containers.Keys)
            foreach (var (value, slot) in Pairs)
                foreach (var position in Positions.Keys.Where(position => !IsOmitted(container, position)))
                    foreach (var alias in Aliases)
                        data.Add(container, value, slot, position, alias);
        return data;
    }

    /// <summary>
    /// The grid's sample on a pull request (<see cref="GridSample"/>). The
    /// core is the container and the scalar pair, crossed in full; the
    /// position and the alias are contexts, each met with every container
    /// and pair.
    /// </summary>
    internal static readonly GridSample.Axes Axes = new([0, 1, 2], 3, 4);

    [Fact]
    public void TheGrid_CrossesEveryAxis()
    {
        Assert.Equal(54, DifferentKindLandings().Select(cell => string.Join("|", cell)).Distinct().Count());
        Assert.Equal(8, Containers.Count);
        Assert.Equal(12, Pairs.Length);
        Assert.Equal(20, Positions.Count);
        Assert.Equal(3, Aliases.Length);
        // The two option containers at `pinned-let`, for every pair and
        // alias, are omitted (IsOmitted).
        Assert.Equal((8 * 12 * 20 - 2 * 12) * 3, Cells().Count);
        // One base (3 pairs), a widening (3) and a case of the union (2), in
        // every container and position but the slot's own builder, less the
        // 2 omitted cells. A row expectation of two numbers: 2 more pairs, the
        // narrowing and `Count` beside `Money`, in every container. The slot's
        // own builder: every pair in every container. Each under every alias,
        // but for `Count` beside an alias over the slot, whose expected side
        // lands at the alias as a returned value does (RowLandsAtTheAlias).
        Assert.Equal((8 * (8 * 19 - 2) + 8 * 2 + 8 * 12) * 3 - 8,
            Cells().Count(cell => IsLegal((string)cell[0], (string)cell[1], (string)cell[2], (string)cell[3], (string)cell[4])));
    }

    /// <summary>A row whose result is an alias over the slot lands its
    /// expected side at the alias, as a returned value lands, where the two
    /// sides' join is the alias's base: a container of <c>Count</c> there is
    /// refused as <c>return</c> refuses it, though with no alias the row
    /// compares the two at <c>Decimal</c>.</summary>
    private static bool RowLandsAtTheAlias(string value, string slot, string position, string alias) =>
        (value, slot, position, alias) is ("Count", "Money", "row-expectation", "slot");

    private static bool IsLegal(string container, string value, string slot, string position, string alias) =>
        !RowLandsAtTheAlias(value, slot, position, alias) && IsLegal(container, value, slot, position);

    private static bool IsLegal(string container, string value, string slot, string position) =>
        position == "alias-expectation"
        || (slot == "Choice"
            ? value != "String"
            : Bases[value] == Bases[slot]
              || Bases[value] == "Integer" && slot == "Decimal"
              || value == "Integer" && slot == "Money"
              || position == "row-expectation" && Bases[value] != "String" && Bases[slot] != "String");

    /// <summary>The module of a cell, with <c>@</c> still in it.</summary>
    internal static string Marked(string valueType, string slotType, string valueLiteral, string slotLiteral, string position, string alias)
    {
        var aliases = alias switch
        {
            "slot" => $"type SlotAlias: {slotType}\n",
            "value" => $"type ValueAlias: {valueType}\n",
            _ => "",
        };
        var v = alias == "value" ? "ValueAlias" : valueType;
        var s = alias == "slot" ? "SlotAlias" : slotType;
        var union = slotType.Contains("Choice", StringComparison.Ordinal) ? "union Choice(Count, Integer)\n" : "";
        return $$"""
            module Grid.Stored
            type Count: Integer
            type Money: Decimal
            {{union}}{{aliases}}shape Box {
              V: {{s}}
            }
            shape Gen<T> {
              V: T
            }
            union Holder {
              Empty
              Hold(V: {{s}})
            }
            pure Take(v: {{s}}): Integer
              verify "take" { ({{slotLiteral}}) == 1 }
            {
              return 1;
            }
            pure Src(): {{v}}
              verify "src" { () == {{valueLiteral}} }
            {
              return {{valueLiteral}};
            }
            {{Positions[position].Function(v, s, valueLiteral, slotLiteral)}}
            """.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>The line and column of <c>@</c>, and of <c>^</c> where the
    /// position marks the builder around the value, and the module without
    /// either.</summary>
    internal static ((int Line, int Column) Value, (int Line, int Column)? Builder, string Module) Unmark(string marked)
    {
        (int Line, int Column)? builder = null;
        if (marked.IndexOf('^', StringComparison.Ordinal) is >= 0 and var caret)
        {
            builder = At(marked, caret);
            marked = marked.Remove(caret, 1);
        }
        var at = marked.IndexOf('@', StringComparison.Ordinal);
        return (At(marked, at), builder, marked.Remove(at, 1));
    }

    private static (int Line, int Column) At(string text, int index) =>
        (text[..index].Count(c => c == '\n') + 1, index - text.LastIndexOf('\n', index - 1));

    internal static void ACell_IsRefusedAtTheValueOrRuns(string container, string value, string slot, string position, string alias)
    {
        var (containerType, containerValue, part, rowPart) = Containers[container];
        var legal = IsLegal(container, value, slot, position, alias);
        // A legal cell writes `1` on both sides, so its rows pass, and a
        // `Count` at the union writes `Count(1)` on the slot's side, so the
        // row expects the `Count` case the value enters (a map literal whose
        // key is no literal states its type arguments); the slot's own
        // builder writes each side's own literal.
        var own = !legal || position == "alias-expectation";
        var valueType = string.Format(CultureInfo.InvariantCulture, containerType, value);
        var slotType = string.Format(CultureInfo.InvariantCulture, containerType, slot);
        var valueLiteral = string.Format(CultureInfo.InvariantCulture, containerValue, own ? Literals[value] : "1");
        var countCase = !own && slot == "Choice" && value == "Count";
        var slotLiteral = string.Format(CultureInfo.InvariantCulture,
            countCase && container == "map-key" ? "Map<Choice, String> {{ {0}: \"a\" }}" : containerValue,
            own ? Literals[slot] : countCase ? "Count(1)" : "1");
        var (at, builder, module) = Unmark(Marked(valueType, slotType, valueLiteral, slotLiteral, position, alias));

        if (legal)
        {
            Assert.Equal(["take: Pass", "src: Pass", "cell: Pass"], ListSlotElementGridTests.RunRows([module], withActual: true));
            return;
        }

        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        var valueSpelled = alias == "value" ? "ValueAlias" : valueType;
        var slotSpelled = alias == "slot" ? "SlotAlias" : slotType;
        if (slot == "Choice")
        {
            ACaseRefusal(refusal, container, position, at, builder, valueSpelled, slotSpelled);
            return;
        }
        // A stored map in a `map` callback or a `Some` is judged as the list
        // or option the builder makes, at the builder: the callback's list
        // names its element, the option names the map's part.
        // A `Count` at a `Money` is the whole-value rule's refusal of one
        // alias at another (TRULIC2147), whatever their bases accept.
        var code = slot == "Money" ? DiagnosticCodes.DeclaredTypeMismatch : DiagnosticCodes.ScalarSlotTypeMismatch;
        if (builder is { } built && container is "map-key" or "map-value")
        {
            Assert.Equal(code, refusal.Code);
            Assert.Equal(built, (refusal.Location.Line, refusal.Location.Column));
            var (outer, kind, outerPart) = position == "map-callback"
                ? ("List", "list", "element")
                : ("Option", "option-of-map", part);
            Assert.Equal(
                Message(kind, outerPart, $"{outer}<{valueSpelled}>", $"{outer}<{slotSpelled}>", $"{outer}<{slotSpelled}>",
                    value, slot, ""),
                refusal.Message);
            return;
        }
        if (RowLandsAtTheAlias(value, slot, position, alias))
        {
            // At the expected value `Src()`, past `() == `, with the
            // refusal a returned `Src()` gets.
            Assert.Equal(code, refusal.Code);
            Assert.Equal((at.Line, at.Column + "() == ".Length), (refusal.Location.Line, refusal.Location.Column));
            Assert.Equal(Message(container, part, valueSpelled, slotSpelled, slotType, value, slot, ""), refusal.Message);
            return;
        }
        Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
        if (position == "row-expectation")
        {
            Assert.Equal(DiagnosticCodes.MismatchedScalarEquality, refusal.Code);
            Assert.Equal(
                $"`{slotSpelled} == {valueSpelled}` is not an equality this language defines. Its {rowPart} equality "
                + $"`{Bases[slot]} == {Bases[value]}` is not defined. Bring both {rowPart} values to one type first, then compare.",
                refusal.Message);
            return;
        }
        Assert.Equal(code, refusal.Code);
        var position_ = position == "map-entry" ? "" : Positions[position].Source;
        Assert.Equal(
            Message(container, part, valueSpelled, slotSpelled, slotType, value, slot, position_),
            refusal.Message);
    }

    /// <summary>
    /// A <c>String</c> element at the union is one <c>TRULIC2147</c>: at the
    /// value, naming the element pair, or at the row, naming both sides. A
    /// stored map in a <c>map</c> callback or a <c>Some</c> is judged as the
    /// list or option the builder makes, at the builder.
    /// </summary>
    private static void ACaseRefusal(
        Diagnostics.Diagnostic refusal, string container, string position, (int Line, int Column) at,
        (int Line, int Column)? builder, string valueSpelled, string slotSpelled)
    {
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, refusal.Code);
        const string Reason = "`String` is the type of no case of `Choice`, nor an alias over one";
        if (position == "row-expectation")
        {
            Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
            Assert.Equal(
                $"`{slotSpelled} == {valueSpelled}` is not an equality this language defines: one holds `Choice` where "
                + $"the other holds `String`, and {Reason}. Compare two values of one type.",
                refusal.Message);
            return;
        }
        var (where, value, slot) = builder is { } built && container is "map-key" or "map-value"
            ? (built, position == "map-callback" ? $"List<{valueSpelled}>" : $"Option<{valueSpelled}>",
                position == "map-callback" ? $"List<{slotSpelled}>" : $"Option<{slotSpelled}>")
            : (at, valueSpelled, slotSpelled);
        var source = position == "map-entry" || builder is not null && container is "map-key" or "map-value"
            ? "" : Positions[position].Source;
        Assert.Equal(where, (refusal.Location.Line, refusal.Location.Column));
        Assert.Equal(
            $"A value of type `{value}` cannot fill the `{slot}` slot required here{source}: it holds `String` where "
            + $"`Choice` is required: {Reason}. Pass a value of type `{slot}`, or declare the slot as `{value}`.",
            refusal.Message);
    }

    /// <summary>The refusal: a stored list or map names the part of the outer
    /// container that does not convert; a scalar option payload names the
    /// scalar pair. The bare remedy names the container the slot is. One
    /// alias at another is named by the aliases, since their bases convert.</summary>
    private static string Message(
        string container, string part, string valueSpelled, string slotSpelled, string slotType,
        string value, string slot, string source)
    {
        var (valueBase, slotBase) = (Bases[value], Bases[slot]);
        var head = SlotLead(valueSpelled, slotSpelled, source);
        var aliases = slot == "Money";
        string Element(string named) =>
            aliases
                ? $"a `{value}` {named} does not convert to a `{slot}` one: an alias converts to its base, never to another alias."
                : $"{Described[valueBase]} {named} does not convert to {Described[slotBase]} one.";
        return container switch
        {
            "option" when aliases => head + $"an option converts its payload, and {Element("payload")} "
                + $"Declare the value as `{slotSpelled}` (a `let` takes an annotation), or declare the slot as `{valueSpelled}`.",
            "option" => head + (valueBase, slotBase) switch
            {
                ("Integer", "String") => "an `Integer` is not a `String`, and this language defines no conversion between them.",
                ("Decimal", "Integer") => "a `Decimal` holds values an `Integer` cannot. Narrowing is never implicit here. "
                    + "Write `.toIntegerExact()` to check exact representability, or widen the slot.",
                _ => throw new InvalidOperationException($"no option message for {valueBase} at {slotBase}"),
            },
            "option-of-map" => head + $"a map converts its {part}s one by one, and {Element(part)} "
                + $"Declare the value as `{slotSpelled}` (a `let` takes an annotation), "
                + $"or declare the slot as `{valueSpelled}`.",
            _ => head + $"a {(container.StartsWith("map", StringComparison.Ordinal) ? "map" : "list")} converts its "
                + $"{part}s one by one, and {Element(part)} "
                + $"Declare the value as a `{slotType}` (a `let` takes an annotation), or declare the slot as a `{valueSpelled}`.",
        };
    }

    /// <summary>The containers a scalar is crossed with: the slot type over
    /// <c>Integer</c>, a literal of it, and the container a refusal names.</summary>
    private static readonly Dictionary<string, (string Slot, string Literal, string Noun)> ScalarSlots =
        new(StringComparer.Ordinal)
        {
            ["list"] = ("List<Integer>", "[1]", "list"),
            ["map-value"] = ("Map<String, Integer>", "Map { \"a\": 1 }", "map"),
            ["map-key"] = ("Map<Integer, String>", "Map { 1: \"a\" }", "map"),
        };

    /// <summary>The positions only a stored container is crossed with.</summary>
    private static readonly string[] StoredOnlyPositions =
        ["row-expectation", "fold-step", "fold-list-step", "fold-some-step", "pinned-let", "list-element", "some-payload", "branch",
            "map-callback", "alias-expectation"];

    public static TheoryData<string, string, string> ScalarCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var container in ScalarSlots.Keys)
            foreach (var position in Positions.Keys.Where(p => !StoredOnlyPositions.Contains(p)))
                foreach (var alias in new[] { "none", "slot" })
                    data.Add(container, position, alias);
        return data;
    }

    /// <summary>
    /// A scalar fills no list and no map: an <c>Integer</c> at a
    /// <c>Map&lt;String, Integer&gt;</c> slot was the host's CS1503, where the
    /// list form was already refused. Each slot position, under an alias
    /// around the slot or none.
    /// </summary>
    [Theory]
    [MemberData(nameof(ScalarCells))]
    public void AScalarAtAContainerSlot_IsRefusedAtTheValue(string container, string position, string alias)
    {
        var (slotType, literal, noun) = ScalarSlots[container];
        var ((line, column), _, module) = Unmark(Marked("Integer", slotType, "1", literal, position, alias));
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, refusal.Code);
        Assert.Equal((line, column), (refusal.Location.Line, refusal.Location.Column));
        var source = position == "map-entry" ? "" : Positions[position].Source;
        Assert.Equal(
            $"An `Integer` cannot fill the `{(alias == "slot" ? "SlotAlias" : slotType)}` slot required here{source}: "
            + $"an `Integer` is not a {noun}, and this language defines no conversion between them. "
            + $"Write a {noun}, or declare the slot as an `Integer`.",
            refusal.Message);
    }

    /// <summary>
    /// A container the value builds takes the slot's element, so the stored
    /// rule leaves it alone: a map literal, a list or <c>Some</c> of one, a
    /// branch whose stored result has the slot's own type, and a map literal
    /// whose entry is a stored map of an alias at its own base, which the
    /// emitter converts.
    /// </summary>
    [Theory]
    [InlineData("Map<String, Decimal>", "return Map { \"a\": 1 };", "Map { \"a\": 1 }")]
    [InlineData("Map<Decimal, String>", "return Map { 1: \"a\" };", "Map { 1: \"a\" }")]
    [InlineData("List<Map<String, Decimal>>", "return [Map { \"a\": 1 }];", "[Map { \"a\": 1 }]")]
    [InlineData("Option<Map<String, Decimal>>", "return Some(Map { \"a\": 1 });", "Some(Map { \"a\": 1 })")]
    [InlineData("Map<String, Decimal>", "return if (n > 0) { Map { \"a\": 1 } } else { Map { \"a\": 1.5 } };", "Map { \"a\": 1 }")]
    [InlineData("Map<String, Decimal>", "let m: Map<String, Decimal> = Map { \"a\": 1 };\n  return if (n > 0) { m } else { Map { \"b\": 2 } };", "Map { \"a\": 1 }")]
    [InlineData("Map<String, Map<String, Integer>>", "let m: Map<String, Count> = Map { \"a\": 1 };\n  return Map { \"k\": m };", "Map { \"k\": Map { \"a\": 1 } }")]
    [InlineData("Map<String, Decimal>", "return Map { \"a\": n };", "Map { \"a\": 1 }")]
    public void ABuilderAtAStoredSlot_TakesTheSlotAndRuns(string slot, string body, string expected)
    {
        var module = $$"""
            module Grid.Built
            type Count: Integer
            pure F(n: Integer): {{slot}}
              verify "cell" { (1) == {{expected}} }
            {
              {{body}}
            }
            """;
        Assert.Equal(["cell: Pass"], ListSlotElementGridTests.RunRows([module], withActual: true));
    }

    /// <summary>An alias over a <c>Map</c> takes the map's rule, and the
    /// remedy names the map the alias is.</summary>
    [Fact]
    public void AStoredMapAtAnAliasOverAMap_IsRefusedAtTheValue()
    {
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse("""
                module Grid.Alias
                type Counts: Map<String, Integer>
                pure F(m: Map<String, Decimal>): Counts
                  verify "cell" { (Map { "a": 1.5 }) == Map { "a": 1 } }
                {
                  return m;
                }
                """)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, refusal.Code);
        Assert.Equal((6, 10), (refusal.Location.Line, refusal.Location.Column));
        Assert.Equal(
            "A value of type `Map<String, Decimal>` cannot fill the `Counts` slot required here: a map converts its "
            + "values one by one, and a `Decimal` value does not convert to an `Integer` one. Declare the value as a "
            + "`Map<String, Integer>` (a `let` takes an annotation), or declare the slot as a `Map<String, Decimal>`.",
            refusal.Message);
    }

    /// <summary>The modules of a finite chain of option aliases on each side,
    /// where <c>B</c> and <c>A</c> are spelled again in other modules:
    /// <c>Option&lt;B&gt;</c> to <c>Option&lt;A&gt;</c> to <c>Option&lt;B&gt;</c>
    /// to <c>Option&lt;Map&lt;String, …&gt;&gt;</c>.</summary>
    private static string[] ImportedOptionChain(string slotTop) =>
    [
        "module Test.ValueBottom\ntype B: Option<Map<String, Decimal>>\n",
        "module Test.ValueMid\nimport Test.ValueBottom { B }\ntype A: Option<B>\n",
        "module Test.ValueUpper\nimport Test.ValueMid { A }\ntype B: Option<A>\n",
        "module Test.ValueTop\nimport Test.ValueUpper { B }\ntype ValueType: Option<B>\n",
        "module Test.SlotBottom\ntype B: Option<Map<String, Integer>>\n",
        "module Test.SlotMid\nimport Test.SlotBottom { B }\ntype A: Option<B>\n",
        "module Test.SlotUpper\nimport Test.SlotMid { A }\ntype B: Option<A>\n",
        "module Test.SlotTop\nimport Test.SlotUpper { B }\ntype SlotType: Option<B>\n",
        $$"""
        module Test.App
        import Test.ValueTop { ValueType }
        import Test.SlotTop { SlotType }
        pure F(x: ValueType): {{slotTop}}
          verify "row" { (None) == None }
        {
          return x;
        }
        """,
    ];

    /// <summary>
    /// The walk through option layers ends on a layer it has met, by bound
    /// identity: a chain that spells <c>B</c> twice in two modules is four
    /// layers deep and reaches its maps, so the map of a narrower number is
    /// refused. A walk keyed by spelling stopped at the second <c>B</c> and
    /// said nothing.
    /// </summary>
    [Fact]
    public void AFiniteChainOfImportedOptionAliases_IsRefusedAtItsMaps()
    {
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([.. ImportedOptionChain("SlotType").Select(TrulicParser.Parse)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, refusal.Code);
        Assert.Equal((7, 10), (refusal.Location.Line, refusal.Location.Column));
        Assert.Equal(
            "A value of type `ValueType` cannot fill the `SlotType` slot required here: a map converts its values one "
            + "by one, and a `Decimal` value does not convert to an `Integer` one. Declare the value as `SlotType` (a "
            + "`let` takes an annotation), or declare the slot as `ValueType`.",
            refusal.Message);
    }

    /// <summary>The same chain at its own type draws nothing.</summary>
    [Fact]
    public void AFiniteChainOfImportedOptionAliases_FillsItsOwnType() =>
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([.. ImportedOptionChain("ValueType").Select(TrulicParser.Parse)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

    /// <summary>An alias over an option of itself, on one side or both, ends
    /// the walk: analysis returns.</summary>
    [Theory]
    [InlineData("A", "Option<A>")]
    [InlineData("Option<A>", "A")]
    [InlineData("A", "Option<Map<String, Decimal>>")]
    public async Task ARecursiveOptionAlias_EndsTheLayerWalk(string value, string slot)
    {
        var walk = Task.Run(() => SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Grid.Recursive
            type A: Option<A>
            pure F(x: {{value}}): {{slot}}
              verify "row" { (None) == None }
            {
              return x;
            }
            """)]).Diagnostics);
        Assert.Same(walk, await Task.WhenAny(walk, Task.Delay(TimeSpan.FromSeconds(60))));
        Assert.NotEmpty(await walk);
    }

    /// <summary>A <c>let</c> that states no type holds a builder at the
    /// builder's own type, so a later read of it is a stored container: the
    /// map is refused as the list is. The map form was the host's CS1503.</summary>
    [Theory]
    [InlineData("List<Integer>", "[n]", "[1]", "List<Decimal>", "a list converts its elements one by one, and a `Decimal` element does not convert to an `Integer` one.")]
    [InlineData("Map<String, Integer>", "Map { \"a\": n }", "Map { \"a\": 1 }", "Map<String, Decimal>", "a map converts its values one by one, and a `Decimal` value does not convert to an `Integer` one.")]
    [InlineData("Map<Integer, String>", "Map<Decimal, String> { n: \"a\" }", "Map { 1: \"a\" }", "Map<Decimal, String>", "a map converts its keys one by one, and a `Decimal` key does not convert to an `Integer` one.")]
    public void ABuilderHeldByAnUntypedLet_IsAStoredContainer(string slot, string builder, string row, string held, string why)
    {
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
                module Grid.Held
                pure F(n: Decimal): {{slot}}
                  verify "cell" { (1.5) == {{row}} }
                {
                  let held = {{builder}};
                  return held;
                }
                """)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, refusal.Code);
        Assert.Equal((6, 10), (refusal.Location.Line, refusal.Location.Column));
        Assert.Equal(
            $"A value of type `{held}` cannot fill the `{slot}` slot required here: {why} "
            + $"Declare the value as a `{slot}` (a `let` takes an annotation), or declare the slot as a `{held}`.",
            refusal.Message);
    }

    [GridPart]
    public sealed class ACell_IsRefusedAtTheValueOrRuns_Part0
    {
        public static IEnumerable<object[]> Cells() =>
            GridPartition.Of(GridSample.Of(StoredContainerScalarGridTests.Cells(), StoredContainerScalarGridTests.Axes), 0);

        [Theory]
        [MemberData(nameof(Cells))]
        public void ACell_IsRefusedAtTheValueOrRuns(string container, string value, string slot, string position, string alias) =>
            StoredContainerScalarGridTests.ACell_IsRefusedAtTheValueOrRuns(container, value, slot, position, alias);
    }

    [GridPart]
    public sealed class ACell_IsRefusedAtTheValueOrRuns_Part1
    {
        public static IEnumerable<object[]> Cells() =>
            GridPartition.Of(GridSample.Of(StoredContainerScalarGridTests.Cells(), StoredContainerScalarGridTests.Axes), 1);

        [Theory]
        [MemberData(nameof(Cells))]
        public void ACell_IsRefusedAtTheValueOrRuns(string container, string value, string slot, string position, string alias) =>
            StoredContainerScalarGridTests.ACell_IsRefusedAtTheValueOrRuns(container, value, slot, position, alias);
    }

    [GridPart]
    public sealed class ACell_IsRefusedAtTheValueOrRuns_Part2
    {
        public static IEnumerable<object[]> Cells() =>
            GridPartition.Of(GridSample.Of(StoredContainerScalarGridTests.Cells(), StoredContainerScalarGridTests.Axes), 2);

        [Theory]
        [MemberData(nameof(Cells))]
        public void ACell_IsRefusedAtTheValueOrRuns(string container, string value, string slot, string position, string alias) =>
            StoredContainerScalarGridTests.ACell_IsRefusedAtTheValueOrRuns(container, value, slot, position, alias);
    }

    [GridPart]
    public sealed class ACell_IsRefusedAtTheValueOrRuns_Part3
    {
        public static IEnumerable<object[]> Cells() =>
            GridPartition.Of(GridSample.Of(StoredContainerScalarGridTests.Cells(), StoredContainerScalarGridTests.Axes), 3);

        [Theory]
        [MemberData(nameof(Cells))]
        public void ACell_IsRefusedAtTheValueOrRuns(string container, string value, string slot, string position, string alias) =>
            StoredContainerScalarGridTests.ACell_IsRefusedAtTheValueOrRuns(container, value, slot, position, alias);
    }
}
