using System.Globalization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A stored container converts none of its elements (§3.6): a value the host
/// already holds as a list, a map or an option of one scalar fills a slot of
/// another scalar only where the emitter converts it. A <c>Map&lt;String,
/// Integer&gt;</c> parameter returned as a <c>Map&lt;String, Decimal&gt;</c>
/// passed analysis and was the host's CS0029 before. Each refused cell is one
/// diagnostic at its value; each legal cell compiles and its rows pass.
/// <para>
/// The grid crosses the container, the pair of scalars (the value's and the
/// slot's) and the position of the slot. A legal cell is a pair of one base
/// (the same scalar, or an alias at its own base, which the emitter converts
/// element by element), a scalar <c>Option</c> payload that widens, which the
/// emitter converts as a whole value (#1147), or a row expectation of two
/// numbers, which the row compares after it converts each element. Every other
/// cell is refused: <c>TRULIC2115</c> at a slot, and the equality rule's
/// <c>TRULIC2116</c> at a row expectation. The axes are hand-kept: a container,
/// a pair or a position the language adds is not crossed until an axis here
/// names it, and <see cref="TheGrid_CrossesEveryAxis"/> pins each axis's size.
/// </para>
/// </summary>
public sealed class StoredContainerScalarGridTests
{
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
        };

    /// <summary>The scalar pairs: the value's scalar and the slot's.
    /// <c>Count</c> is an alias over <c>Integer</c>.</summary>
    private static readonly (string Value, string Slot)[] Pairs =
    [
        ("Integer", "Decimal"),
        ("Integer", "String"),
        ("Count", "Decimal"),
        ("Decimal", "Integer"),
        ("Integer", "Integer"),
        ("Count", "Integer"),
    ];

    /// <summary>The base of each scalar the pairs name.</summary>
    private static readonly Dictionary<string, string> Bases = new(StringComparer.Ordinal)
    {
        ["Integer"] = "Integer",
        ["Count"] = "Integer",
        ["Decimal"] = "Decimal",
        ["String"] = "String",
    };

    /// <summary>A literal of each scalar. A legal cell writes <c>1</c> on
    /// both sides, so its rows pass.</summary>
    private static readonly Dictionary<string, string> Literals = new(StringComparer.Ordinal)
    {
        ["Integer"] = "1",
        ["Count"] = "1",
        ["Decimal"] = "1.5",
        ["String"] = "\"1\"",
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
    /// expectation it is.
    /// </summary>
    private static readonly Dictionary<string, (Func<string, string, string, string, string> Function, string Source)> Positions =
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
        };

    public static TheoryData<string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var container in Containers.Keys)
            foreach (var (value, slot) in Pairs)
                foreach (var position in Positions.Keys)
                    data.Add(container, value, slot, position);
        return data;
    }

    [Fact]
    public void TheGrid_CrossesEveryAxis()
    {
        Assert.Equal(6, Containers.Count);
        Assert.Equal(6, Pairs.Length);
        Assert.Equal(7, Positions.Count);
        Assert.Equal(6 * 6 * 7, Cells().Count);
        // One base: 2 pairs in every container and position. A widened
        // option payload: 2 pairs at the other 6 positions. A row
        // expectation of two numbers: 3 more pairs in every container.
        Assert.Equal(6 * 2 * 7 + 2 * 6 + 6 * 3,
            Cells().Count(cell => IsLegal((string)cell[0], (string)cell[1], (string)cell[2], (string)cell[3])));
    }

    private static bool IsLegal(string container, string value, string slot, string position) =>
        Bases[value] == Bases[slot]
        || container == "option" && Bases[value] == "Integer" && slot == "Decimal"
        || position == "row-expectation" && Bases[value] != "String" && Bases[slot] != "String";

    [Theory]
    [MemberData(nameof(Cells))]
    public void ACell_IsRefusedAtTheValueOrRuns(string container, string value, string slot, string position)
    {
        var (containerType, containerValue, part, rowPart) = Containers[container];
        var legal = IsLegal(container, value, slot, position);
        var valueType = string.Format(CultureInfo.InvariantCulture, containerType, value);
        var slotType = string.Format(CultureInfo.InvariantCulture, containerType, slot);
        var valueLiteral = string.Format(CultureInfo.InvariantCulture, containerValue, legal ? "1" : Literals[value]);
        var slotLiteral = string.Format(CultureInfo.InvariantCulture, containerValue, legal ? "1" : Literals[slot]);
        var (function, source) = Positions[position];
        var marked = $$"""
            module Grid.Stored
            type Count: Integer
            shape Box {
              V: {{slotType}}
            }
            union Holder {
              Empty
              Hold(V: {{slotType}})
            }
            pure Take(v: {{slotType}}): Integer
              verify "take" { ({{slotLiteral}}) == 1 }
            {
              return 1;
            }
            pure Src(): {{valueType}}
              verify "src" { () == {{valueLiteral}} }
            {
              return {{valueLiteral}};
            }
            {{function(valueType, slotType, valueLiteral, slotLiteral)}}
            """.Replace("\r\n", "\n", StringComparison.Ordinal);
        var at = marked.IndexOf('@', StringComparison.Ordinal);
        var line = marked[..at].Count(c => c == '\n') + 1;
        var column = at - marked.LastIndexOf('\n', at - 1);
        var module = marked.Remove(at, 1);

        if (legal)
        {
            Assert.Equal(["take: Pass", "src: Pass", "cell: Pass"], ListSlotElementGridTests.RunRows([module], withActual: true));
            return;
        }

        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal((line, column), (refusal.Location.Line, refusal.Location.Column));
        if (position == "row-expectation")
        {
            Assert.Equal(DiagnosticCodes.MismatchedScalarEquality, refusal.Code);
            Assert.Equal(
                $"`{slotType} == {valueType}` is not an equality this language defines. Its {rowPart} equality "
                + $"`{Bases[slot]} == {Bases[value]}` is not defined. Bring both {rowPart} values to one type first, then compare.",
                refusal.Message);
            return;
        }
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, refusal.Code);
        Assert.Equal(Message(container, part, valueType, slotType, Bases[value], Bases[slot], source), refusal.Message);
    }

    /// <summary>The refusal: a stored list or map names the part of the outer
    /// container that does not convert; a scalar option payload names the
    /// scalar pair.</summary>
    private static string Message(
        string container, string part, string valueType, string slotType, string valueBase, string slotBase, string source)
    {
        var head = $"A value of type `{valueType}` cannot fill the `{slotType}` slot required here{source}: ";
        return container switch
        {
            "option" => head + (valueBase, slotBase) switch
            {
                ("Integer", "String") => "an `Integer` is not a `String`, and this language defines no conversion between them.",
                ("Decimal", "Integer") => "a `Decimal` holds values an `Integer` cannot. Narrowing is never implicit here. "
                    + "Write `.toIntegerExact()` to check exact representability, or widen the slot.",
                _ => throw new InvalidOperationException($"no option message for {valueBase} at {slotBase}"),
            },
            "option-of-map" => head + $"a map converts none of its {part}s, and {Described[valueBase]} {part} is not "
                + $"{Described[slotBase]} one. Declare the value as `{slotType}` (a `let` takes an annotation), "
                + $"or declare the slot as `{valueType}`.",
            _ => head + $"a {(container.StartsWith("map", StringComparison.Ordinal) ? "map" : "list")} converts none of "
                + $"its {part}s, and {Described[valueBase]} {part} is not {Described[slotBase]} one. "
                + $"Declare the value as a `{slotType}` (a `let` takes an annotation), or declare the slot as a `{valueType}`.",
        };
    }

    /// <summary>
    /// A container the value builds takes the slot's element, so the stored
    /// rule leaves it alone: a map literal, a list or <c>Some</c> of one, and
    /// a branch whose stored result has the slot's own type.
    /// </summary>
    [Theory]
    [InlineData("Map<String, Decimal>", "return Map { \"a\": 1 };", "Map { \"a\": 1 }")]
    [InlineData("Map<Decimal, String>", "return Map { 1: \"a\" };", "Map { 1: \"a\" }")]
    [InlineData("List<Map<String, Decimal>>", "return [Map { \"a\": 1 }];", "[Map { \"a\": 1 }]")]
    [InlineData("Option<Map<String, Decimal>>", "return Some(Map { \"a\": 1 });", "Some(Map { \"a\": 1 })")]
    [InlineData("Map<String, Decimal>", "return if (n > 0) { Map { \"a\": 1 } } else { Map { \"a\": 1.5 } };", "Map { \"a\": 1 }")]
    [InlineData("Map<String, Decimal>", "let m: Map<String, Decimal> = Map { \"a\": 1 };\n  return if (n > 0) { m } else { Map { \"b\": 2 } };", "Map { \"a\": 1 }")]
    public void ABuilderAtAStoredSlot_TakesTheSlotAndRuns(string slot, string body, string expected)
    {
        var module = $$"""
            module Grid.Built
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
                type Prices: Map<String, Decimal>
                pure F(m: Map<String, Integer>): Prices
                  verify "cell" { (Map { "a": 1 }) == Map { "a": 1 } }
                {
                  return m;
                }
                """)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, refusal.Code);
        Assert.Equal((6, 10), (refusal.Location.Line, refusal.Location.Column));
        Assert.Equal(
            "A value of type `Map<String, Integer>` cannot fill the `Prices` slot required here: a map converts none "
            + "of its values, and an `Integer` value is not a `Decimal` one. Declare the value as a `Map<String, Decimal>` "
            + "(a `let` takes an annotation), or declare the slot as a `Map<String, Integer>`.",
            refusal.Message);
    }

    /// <summary>A <c>let</c> that states no type holds a builder at the
    /// builder's own type, so a later read of it is a stored container: the
    /// map is refused as the list is. The map form was the host's CS1503.</summary>
    [Theory]
    [InlineData("List<Decimal>", "[1]", "List<Integer>", "a list converts none of its elements, and an `Integer` element is not a `Decimal` one.")]
    [InlineData("Map<String, Decimal>", "Map { \"a\": 1 }", "Map<String, Integer>", "a map converts none of its values, and an `Integer` value is not a `Decimal` one.")]
    [InlineData("Map<Decimal, String>", "Map { 1: \"a\" }", "Map<Integer, String>", "a map converts none of its keys, and an `Integer` key is not a `Decimal` one.")]
    public void ABuilderHeldByAnUntypedLet_IsAStoredContainer(string slot, string builder, string held, string why)
    {
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
                module Grid.Held
                pure F(n: Integer): {{slot}}
                  verify "cell" { (1) == {{builder}} }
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
}
