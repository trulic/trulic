using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Arithmetic over a value that is no scalar: a built-in container or a map's
/// entry (#1103). The operand kinds are crossed with the operators and with
/// the operand order, and each refused cell pins its one whole message.
/// <para>
/// One fault keeps one cause. A temporal partner is
/// <c>TemporalArithmeticAnalyzer</c>'s (<c>TRULIC2107</c>), and
/// <c>String + T</c> is <c>ImplicitRenderingAnalyzer</c>'s
/// (<c>TRULIC2106</c>). Every other cell is <c>TRULIC2117</c>, which names the
/// first operand that is no scalar.
/// </para>
/// <para>
/// The population is every ordered pair with at least one aggregate operand,
/// and the negation of every kind. A pair of two scalars is
/// <c>ScalarArithmeticGridTests</c>' and <c>TemporalArithmeticGridTests</c>'.
/// The integer partner is the constant <c>2</c>: the divisor guard demands a
/// proof for a variable divisor, and that rule is crossed in
/// <c>ScalarArithmeticGridTests</c>. Ordering is <c>TRULIC2126</c>'s, and
/// <c>CallbackElementGridTests.AnEntry_IsNotOrderable</c> holds it.
/// </para>
/// </summary>
public class AggregateArithmeticGridTests
{
    /// <summary>
    /// The operand kinds: how a value of the kind is spelled in the fixture,
    /// the type a diagnostic names, and the words it uses for the kind beside
    /// an entry. An entry's type has no spelling (§3.12), so a message
    /// describes it, and the other operand of its pair, in words (#1126). <see cref="TheAggregateKinds_AreEveryBuiltInGenericAndTheEntry"/>
    /// crosses the aggregate half against the symbol table.
    /// </summary>
    private static readonly Dictionary<string, (string Spelling, string Type, bool Aggregate, string Prose)> Kinds =
        new(StringComparer.Ordinal)
        {
            ["Entry"] = ("kv", "", true, "an entry of a `Map<String, Integer>`"),
            ["List"] = ("xs", "List<Integer>", true, "a value of type `List<Integer>`"),
            ["Map"] = ("m", "Map<String, Integer>", true, "a value of type `Map<String, Integer>`"),
            ["Option"] = ("o", "Option<Integer>", true, "a value of type `Option<Integer>`"),
            ["Result"] = ("r", "Result<Integer, Fault>", true, "a value of type `Result<Integer, Fault>`"),
            ["StringElement"] = ("c", "String", false, "a `String`"),
            ["Integer"] = ("2", "Integer", false, "an `Integer`"),
            ["Duration"] = ("d", "Duration", false, "a `Duration`"),
        };

    /// <summary>The kind as a message names it alone: its type in quotes,
    /// or its words for an entry.</summary>
    private static string Named(string kind) =>
        kind == "Entry" ? Kinds[kind].Prose : $"`{Kinds[kind].Type}`";

    private static readonly string[] Operators = ["+", "-", "*", "/"];

    [Fact]
    public void TheAggregateKinds_AreEveryBuiltInGenericAndTheEntry() =>
        Assert.Equal(
            SymbolTable.BuiltInGenericArities.Keys.Append(MapEntry.TypeName).Order(StringComparer.Ordinal),
            Kinds.Where(kind => kind.Value.Aggregate).Select(kind => kind.Key).Order(StringComparer.Ordinal));

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var kind in Kinds.Keys.Order(StringComparer.Ordinal))
            data.Add("", "-", kind);
        foreach (var left in Kinds.Keys.Order(StringComparer.Ordinal))
            foreach (var op in Operators)
                foreach (var right in Kinds.Keys.Order(StringComparer.Ordinal))
                    if (Kinds[left].Aggregate || Kinds[right].Aggregate)
                        data.Add(left, op, right);
        return data;
    }

    /// <summary>8 negations, and 4 operators over the 64 − 9 ordered pairs
    /// that hold an aggregate.</summary>
    [Fact]
    public void TheGrid_HasEveryCell() => Assert.Equal(8 + 4 * 55, Cells().Count);

    [Theory]
    [MemberData(nameof(Cells))]
    public void TheCell_GetsOneWholeMessage(string left, string op, string right)
    {
        var expression = left.Length == 0
            ? $"-{Kinds[right].Spelling}"
            : $"{Kinds[left].Spelling} {op} {Kinds[right].Spelling}";
        var source = $$"""
            module Probe.AggregateArithmetic

            error Fault {
              Bad
            }

            pure F(m: Map<String, Integer>, s: String, xs: List<Integer>, o: Option<Integer>, r: Result<Integer, Fault>, d: Duration): Boolean {
              return m.any(kv => s.any(c => ({{expression}}).Text == ""));
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code + " " + d.Message)
            .ToList();
        var expected = left.Length == 0 ? Negation(right) : Binary(left, op, right);
        Assert.Equal(expected is null ? [] : [expected], errors);
    }

    /// <summary>The negation of one kind: an aggregate is no quantity, a
    /// <c>String</c> has no sign, and a window is not signed.</summary>
    private static string? Negation(string kind)
    {
        var type = Kinds[kind].Type;
        var negation = kind == "Entry" ? $"`-` over {Kinds[kind].Prose}" : $"`-{type}`";
        if (Kinds[kind].Aggregate)
            return $"{DiagnosticCodes.UndefinedScalarArithmetic} {negation} is not an operation this language "
                + $"defines. `-` takes a scalar operand, and {Named(kind)} is not one.";
        return kind switch
        {
            "Integer" => null,
            "StringElement" => $"{DiagnosticCodes.UndefinedScalarArithmetic} `-String` is not an operation "
                + "this language defines. A `String` is not a quantity, so it has no sign to flip.",
            _ => $"{DiagnosticCodes.UndefinedTemporalArithmetic} `-Duration` is not an operation this "
                + "language defines. A window is not signed here. Subtract the shorter `Duration` from "
                + "the longer one.",
        };
    }

    /// <summary>One binary cell with an aggregate operand.</summary>
    private static string Binary(string left, string op, string right)
    {
        var (leftType, rightType) = (Kinds[left].Type, Kinds[right].Type);
        var operation = (left == "Entry" || right == "Entry"
            ? $"`{op}` over {Kinds[left].Prose} and {Kinds[right].Prose}"
            : $"`{leftType} {op} {rightType}`") + " is not an operation this language defines.";
        if (left == "Duration" || right == "Duration")
        {
            var remedy = op switch
            {
                "*" => "A window scales by a whole count — write `Duration * Integer`, or `Integer * Duration`.",
                "/" => "Dividing a window needs a rounding rule this language does not define. Multiply a "
                    + "window by a whole count instead.",
                _ => "The defined operations are `Instant + Duration`, `Instant - Duration`, "
                    + "`Duration + Duration`, `Duration - Duration`, `Instant - Instant` and "
                    + "`Duration * Integer`.",
            };
            return $"{DiagnosticCodes.UndefinedTemporalArithmetic} {operation} {remedy}";
        }
        if (op == "+" && (left == "StringElement" || right == "StringElement"))
        {
            var renderedKind = left == "StringElement" ? right : left;
            var rendered = Kinds[renderedKind].Type;
            var renders = renderedKind == "Entry"
                ? $"`+` over a `String` and {Kinds[renderedKind].Prose} renders it"
                : $"`String + {rendered}` renders the `{rendered}`";
            return $"{DiagnosticCodes.ImplicitRendering} {renders} with a "
                + "format the domain never chose. The emitted concatenation calls the host's `ToString()` "
                + "under the ambient culture, so one value produces different text on different machines. "
                + "Concatenate `String` with `String`, and state the format where the text is built.";
        }
        var aggregate = Kinds[left].Aggregate ? left : right;
        return $"{DiagnosticCodes.UndefinedScalarArithmetic} {operation} `{op}` takes scalar operands, "
            + $"and {Named(aggregate)} is not one.";
    }
}
