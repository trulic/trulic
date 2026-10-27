using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// No declaration can write a map's entry type (#1126, §3.12), so a diagnostic
/// that names one describes it in words: "an entry of a
/// <c>Map&lt;String, Integer&gt;</c>". Each cell is one message that names an
/// entry, an <c>Option</c> of one or a <c>List</c> of them, pinned whole.
/// </summary>
public sealed class EntryTypeDiagnosticTextTests
{
    private const string Map = "`Map<String, Integer>`";

    /// <summary>The body of <c>F</c> and the one error it gives.</summary>
    public static TheoryData<string, string> Cells() => new()
    {
        // TRULIC2117: arithmetic over an entry, a List of entries, and a negation.
        { "return m.count(kv => kv + 1 > 0);",
            $"TRULIC2117 `+` over an entry of a {Map} and an `Integer` is not an operation this language "
            + $"defines. `+` takes scalar operands, and an entry of a {Map} is not one." },
        { "return m.count(kv => 1 * kv > 0);",
            $"TRULIC2117 `*` over an `Integer` and an entry of a {Map} is not an operation this language "
            + $"defines. `*` takes scalar operands, and an entry of a {Map} is not one." },
        { "return m.count(kv => -kv == kv);",
            $"TRULIC2117 `-` over an entry of a {Map} is not an operation this language defines. "
            + $"`-` takes a scalar operand, and an entry of a {Map} is not one." },
        { "return m.filter(kv => true) + 1;",
            $"TRULIC2117 `+` over a `List` of entries of a {Map} and an `Integer` is not an operation this "
            + $"language defines. `+` takes scalar operands, and a `List` of entries of a {Map} is not one." },
        // TRULIC2107: an entry beside a window.
        { "return m.count(kv => kv + d == d);",
            $"TRULIC2107 `+` over an entry of a {Map} and a `Duration` is not an operation this language "
            + "defines. The defined operations are `Instant + Duration`, `Instant - Duration`, "
            + "`Duration + Duration`, `Duration - Duration`, `Instant - Instant` and `Duration * Integer`." },
        // TRULIC2106: an entry rendered into a String.
        { "return m.count(kv => \"a\" + kv == \"b\");",
            $"TRULIC2106 `+` over a `String` and an entry of a {Map} renders it with a format the "
            + "domain never chose. The emitted concatenation calls the host's `ToString()` under the ambient "
            + "culture, so one value produces different text on different machines. Concatenate `String` "
            + "with `String`, and state the format where the text is built." },
        // TRULIC2100: a variant arm over an entry and over an Option of one.
        { "return m.count(kv => match kv {\n    Foo => true\n    _ => false\n  });",
            "TRULIC2100 Pattern 'Foo' names nothing: no union declares 'Foo', and match subject 'kv' is an "
            + "entry of a 'Map<String, Integer>', which declares no variants. A PascalCase name in a pattern "
            + "is a case, so the arm can never match; check the spelling, or write a lowercase name such as "
            + "`foo` to bind the value." },
        // TRULIC2125: an entry as a sort key and as a max key.
        { "return m.sort(kv => kv).length;",
            $"TRULIC2125 The sort key is an entry of a {Map}, and an entry is not orderable." },
        { "return match m.filter(kv => true).max(kv => kv) {\n    Some(e) => 1\n    None => 0\n  };",
            $"TRULIC2125 The `max` key is an entry of a {Map}, and an entry is not orderable." },
        // TRULIC2126: an entry beside a relational operator.
        { "return m.count(kv => kv < kv);",
            $"TRULIC2126 `<` requires scalar operands. An entry of a {Map} and an entry of a {Map} are not "
            + "a scalar pair." },
        // TRULIC2132: an entry as the slot, as the argument, and an Option of one as the argument.
        { "return if (m.filter(kv => true).contains(1)) { 1 } else { 0 };",
            $"TRULIC2132 `contains` on a value of type `List` takes an entry of a {Map}, and `1` has type "
            + "`Integer`." },
        { "return m.count(kv => xs.contains(kv));",
            "TRULIC2132 `contains` on a value of type `List` takes an element of type `Integer`, and `kv` "
            + $"is an entry of a {Map}." },
        { "return m.set(m.max(kv => kv.Value), 1).length;",
            "TRULIC2132 `set` on a value of type `Map` takes a key of type `String` at position 1, and "
            + $"`m.max(kv => kv.Value)` is an `Option` of an entry of a {Map}." },
        // TRULIC2120: a callback that returns an entry.
        { "return m.filter(kv => kv).length;",
            "TRULIC2120 `filter` requires a predicate that returns `Boolean`, and `kv => kv` returns an "
            + $"entry of a {Map}." },
        { "return m.filter(kv => true).sum(kv => kv);",
            "TRULIC2120 `sum` requires a selector that returns a number, and `kv => kv` returns an entry "
            + $"of a {Map}." },
        // TRULIC2122: a member an entry does not carry.
        { "return m.count(kv => kv.keys.length > 0);",
            "TRULIC2122 'keys' is not a member of an entry of a 'Map<String, Integer>'. An entry carries "
            + "no intrinsic member; every value carries 'text'." },
        // TRULIC2115: an entry, an Option of one and a List of them at a scalar
        // slot: a return, a `let` with a type, an argument and a field (#1143).
        { "return m.filter(kv => true);",
            $"TRULIC2115 a `List` of entries of a {Map} cannot fill the `Integer` slot required here: a `List` of "
            + $"entries of a {Map} is not an `Integer`, and this language defines no conversion between them." },
        { "let x: Integer = m.max(kv => kv.Value);\n  return x;",
            $"TRULIC2115 an `Option` of an entry of a {Map} cannot fill the `Integer` slot required here: an "
            + $"`Option` of an entry of a {Map} is not an `Integer`, and this language defines no conversion "
            + "between them." },
        { "return m.count(kv => G(kv) == 1);",
            $"TRULIC2115 an entry of a {Map} cannot fill the `Integer` slot required here by parameter 'n' of "
            + $"function 'G': an entry of a {Map} is not an `Integer`, and this language defines no conversion "
            + "between them." },
        { "return Pt { X: m.max(kv => kv.Value) }.X;",
            $"TRULIC2115 an `Option` of an entry of a {Map} cannot fill the `Integer` slot required here by "
            + $"field 'X' of 'Pt': an `Option` of an entry of a {Map} is not an `Integer`, and this language "
            + "defines no conversion between them." },
        // TRULIC2116: an entry and an Option of one beside a scalar at `==` and `!=`.
        { "return m.count(kv => kv == 1);",
            $"TRULIC2116 `==` over an entry of a {Map} and an `Integer` is not an equality this language "
            + $"defines. An entry of a {Map} is not an `Integer`, and this language defines no conversion "
            + "between them." },
        { "return m.count(kv => kv != \"a\");",
            $"TRULIC2116 `!=` over an entry of a {Map} and a `String` is not an equality this language "
            + $"defines. An entry of a {Map} is not a `String`, and this language defines no conversion "
            + "between them." },
        { "return if (m.max(kv => kv.Value) == 1) { 1 } else { 0 };",
            $"TRULIC2116 `==` over an `Option` of an entry of a {Map} and an `Integer` is not an equality "
            + $"this language defines. An `Option` of an entry of a {Map} is not an `Integer`, and this "
            + "language defines no conversion between them." },
        // TRULIC2111 and TRULIC2113: a whole entry as the receiver and as the
        // argument of a time member.
        { "return m.count(kv => kv.daysUntil(day) == 1);",
            $"TRULIC2111 `.daysUntil` is defined on a `Date`, and `kv` is an entry of a {Map}. Two calendar "
            + "days count the days between them. Subtract two `Instant` values for the window between them." },
        { "return m.count(kv => day.daysUntil(kv) == 1);",
            $"TRULIC2113 `.daysUntil` takes a `Date`, and `kv` is an entry of a {Map}." },
        { "return m.count(kv => at.in(kv) == at.in(Zone.Utc));",
            $"TRULIC2113 `.in` takes a `Zone`, and `kv` is an entry of a {Map}." },
        // TRULIC2122: a member that is no field of a whole entry.
        { "return m.count(kv => kv.Year == 1);",
            "TRULIC2122 'Year' is not a member of an entry of a 'Map<String, Integer>'. An entry carries only "
            + "'Key' and 'Value', and every value carries 'text'." },
        // TRULIC2101: a literal arm over a whole entry.
        { "return m.count(kv => match kv {\n    1 => true\n    _ => false\n  });",
            "TRULIC2101 Pattern '1' is an Integer literal, and the match subject 'kv' is an entry of a "
            + "'Map<String, Integer>', which no literal spells, so the arm can never match. A pattern over an "
            + "entry is only `_`; compare with a value in an `if` instead." },
        // TRULIC2131: a qualified variant arm over an entry.
        { "return m.count(kv => match kv {\n    Color.Red => true\n    _ => false\n  });",
            "TRULIC2131 Pattern 'Color.Red' is not a variant of the match subject 'kv', which is an entry of "
            + "a 'Map<String, Integer>' and has no variants. A pattern over an entry is only `_`; compare with "
            + "a value in an `if` instead." },
    };

    [Theory]
    [MemberData(nameof(Cells))]
    public void AMessageThatNamesAnEntry_DescribesIt(string body, string expected)
    {
        var source = $$"""
            module Probe.EntryText

            union Color {
              Red
              Blue
            }

            shape Pt {
              X: Integer
            }

            pure G(n: Integer): Integer {
              return n;
            }

            pure F(m: Map<String, Integer>, xs: List<Integer>, d: Duration, day: Date, at: Instant): Integer {
              {{body}}
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code + " " + d.Message)
            .ToList();
        Assert.True(errors.SequenceEqual([expected]), "gives\n<<" + string.Join(">>\n<<", errors) + ">>");
    }

    /// <summary>No pinned message writes the entry's type, and every message
    /// family that can name an entry has a cell.</summary>
    [Fact]
    public void TheCells_WriteNoEntryType_AndCoverEachFamily()
    {
        var cells = Cells().Select(row => (string)row[1]).ToList();
        Assert.DoesNotContain(cells, message => message.Contains("Entry", StringComparison.Ordinal));
        Assert.Equal(
            ["TRULIC2100", "TRULIC2101", "TRULIC2106", "TRULIC2107", "TRULIC2111", "TRULIC2113", "TRULIC2115", "TRULIC2116",
                "TRULIC2117", "TRULIC2120", "TRULIC2122", "TRULIC2125", "TRULIC2126", "TRULIC2131", "TRULIC2132"],
            cells.Select(message => message[..message.IndexOf(' ', StringComparison.Ordinal)]).Distinct()
                .Order(StringComparer.Ordinal));
    }
    /// <summary>
    /// A container, a map's entry, and a builder that makes one, at a scalar
    /// slot (<c>TRULIC2115</c>) and beside a scalar at <c>==</c>
    /// (<c>TRULIC2116</c>), with each kind of scalar operand (#1143). A
    /// builder fills no scalar slot, and only a list literal at a <c>Bytes</c>
    /// slot takes the slot's type. A comparison or a logical operator gives a
    /// <c>Boolean</c>, in each operand order. The message names an alias as
    /// the program writes it.
    /// </summary>
    [Theory]
    [MemberData(nameof(AggregateCells))]
    public void AnAggregateBesideAScalar_IsRefusedWhole(string body, string expected)
    {
        var source = $$"""
            module Probe.AggregateText

            type Tags: List<String>

            type Money: Decimal

            pure G(n: Integer): Integer {
              return n;
            }

            pure Cost(): Money {
              return 1.5;
            }

            pure F(m: Map<String, Integer>, xs: List<Integer>, o: Option<Integer>, t: Tags, a: Boolean, b: Boolean, n: Integer): Integer {
              {{body}}
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code + " " + d.Message)
            .ToList();
        Assert.True(errors.SequenceEqual([expected]), "gives\n<<" + string.Join(">>\n<<", errors) + ">>");
    }

    /// <summary>The body of <c>F</c> and the one error it gives.</summary>
    public static TheoryData<string, string> AggregateCells() => new()
    {
        // A List and an Option beside an `Integer` at `==`, and the common
        // `xs.head == 1`.
        { "return if (xs == 1) { 1 } else { 0 };", 
            "TRULIC2116 `List<Integer> == Integer` is not an equality this language defines. A value of type "
            + "`List<Integer>` is not an `Integer`, and this language defines no conversion between them." },
        { "return if (o != 1) { 1 } else { 0 };", 
            "TRULIC2116 `Option<Integer> != Integer` is not an equality this language defines. A value of "
            + "type `Option<Integer>` is not an `Integer`, and this language defines no conversion between "
            + "them." },
        { "return if (xs.head == 1) { 1 } else { 0 };", 
            "TRULIC2116 `Option<Integer> == Integer` is not an equality this language defines. A value of "
            + "type `Option<Integer>` is not an `Integer`, and this language defines no conversion between "
            + "them." },
        // A List and an Option at an `Integer` slot.
        { "return xs;", 
            "TRULIC2115 a value of type `List<Integer>` cannot fill the `Integer` slot required here: a value "
            + "of type `List<Integer>` is not an `Integer`, and this language defines no conversion between "
            + "them." },
        { "return G(o);", 
            "TRULIC2115 a value of type `Option<Integer>` cannot fill the `Integer` slot required here by "
            + "parameter 'n' of function 'G': a value of type `Option<Integer>` is not an `Integer`, and this "
            + "language defines no conversion between them." },
        // A builder at a scalar slot: a return and an argument.
        { "return Some(n);", 
            "TRULIC2115 a value of type `Option<Integer>` cannot fill the `Integer` slot required here: a "
            + "value of type `Option<Integer>` is not an `Integer`, and this language defines no conversion "
            + "between them." },
        { "return List.Repeat(n, 1);", 
            "TRULIC2115 a value of type `List<Integer>` cannot fill the `Integer` slot required here: a value "
            + "of type `List<Integer>` is not an `Integer`, and this language defines no conversion between "
            + "them." },
        { "return [n];", 
            "TRULIC2115 a value of type `List<Integer>` cannot fill the `Integer` slot required here: a value "
            + "of type `List<Integer>` is not an `Integer`, and this language defines no conversion between "
            + "them." },
        { "return m.count(kv => G(Some(kv)) == 1);", 
            "TRULIC2115 an `Option` of an entry of a `Map<String, Integer>` cannot fill the `Integer` slot "
            + "required here by parameter 'n' of function 'G': an `Option` of an entry of a `Map<String, "
            + "Integer>` is not an `Integer`, and this language defines no conversion between them." },
        { "return m.count(kv => G([kv]) == 1);", 
            "TRULIC2115 a `List` of entries of a `Map<String, Integer>` cannot fill the `Integer` slot "
            + "required here by parameter 'n' of function 'G': a `List` of entries of a `Map<String, Integer>` "
            + "is not an `Integer`, and this language defines no conversion between them." },
        // A comparison and a logical operand, in both orders.
        { "return if (xs == (a && b)) { 1 } else { 0 };", 
            "TRULIC2116 `List<Integer> == Boolean` is not an equality this language defines. A value of type "
            + "`List<Integer>` is not a `Boolean`, and this language defines no conversion between them." },
        { "return if ((a || b) == xs) { 1 } else { 0 };", 
            "TRULIC2116 `Boolean == List<Integer>` is not an equality this language defines. A `Boolean` is "
            + "not a value of type `List<Integer>`, and this language defines no conversion between them." },
        { "return m.count(kv => kv == (n < 3));", 
            "TRULIC2116 `==` over an entry of a `Map<String, Integer>` and a `Boolean` is not an equality "
            + "this language defines. An entry of a `Map<String, Integer>` is not a `Boolean`, and this "
            + "language defines no conversion between them." },
        { "return m.count(kv => (n < 3) != kv);", 
            "TRULIC2116 `!=` over a `Boolean` and an entry of a `Map<String, Integer>` is not an equality "
            + "this language defines. A `Boolean` is not an entry of a `Map<String, Integer>`, and this "
            + "language defines no conversion between them." },
        // An alias over a container, and an alias operand beside an entry.
        { "return t;", 
            "TRULIC2115 a value of type `Tags` cannot fill the `Integer` slot required here: a value of type "
            + "`Tags` is not an `Integer`, and this language defines no conversion between them." },
        { "return if (t == \"a\") { 1 } else { 0 };", 
            "TRULIC2116 `Tags == String` is not an equality this language defines. A value of type `Tags` is "
            + "not a `String`, and this language defines no conversion between them." },
        { "return m.count(kv => kv == Cost());", 
            "TRULIC2116 `==` over an entry of a `Map<String, Integer>` and a value of type `Money` is not an "
            + "equality this language defines. An entry of a `Map<String, Integer>` is not a value of type "
            + "`Money`, and this language defines no conversion between them." },
    };

    /// <summary>
    /// A module's own generic <c>Entry&lt;A, B&gt;</c> is written as the
    /// program writes it, and the built-in entry of a walk in the same module
    /// is still described in words (#1143). The describer keys on the bound
    /// built-in type, not on the name <c>Entry</c>.
    /// </summary>
    [Theory]
    [InlineData("return xs + 1 == xs;",
        "TRULIC2117 `List<Entry<Integer, String>> + Integer` is not an operation this language defines. `+` "
        + "takes scalar operands, and `List<Entry<Integer, String>>` is not one.")]
    [InlineData("return m.filter(kv => true) + 1 == xs;",
        "TRULIC2117 `+` over a `List` of entries of a `Map<String, Integer>` and an `Integer` is not an "
        + "operation this language defines. `+` takes scalar operands, and a `List` of entries of a "
        + "`Map<String, Integer>` is not one.")]
    public void AModulesOwnEntry_IsNotDescribedAsAMapEntry(string body, string expected)
    {
        var source = $$"""
            module Probe.OwnEntry

            shape Entry<A, B> {
              First: A
              Second: B
            }

            pure F(xs: List<Entry<Integer, String>>, m: Map<String, Integer>): Boolean {
              {{body}}
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code + " " + d.Message)
            .ToList();
        Assert.True(errors.SequenceEqual([expected]), "gives\n<<" + string.Join(">>\n<<", errors) + ">>");
    }
}
