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
    /// and the type a diagnostic names. <see cref="TheAggregateKinds_AreEveryBuiltInGenericAndTheEntry"/>
    /// crosses the aggregate half against the symbol table.
    /// </summary>
    private static readonly Dictionary<string, (string Spelling, string Type, bool Aggregate)> Kinds =
        new(StringComparer.Ordinal)
        {
            ["Entry"] = ("kv", "Entry<String, Integer>", true),
            ["List"] = ("xs", "List<Integer>", true),
            ["Map"] = ("m", "Map<String, Integer>", true),
            ["Option"] = ("o", "Option<Integer>", true),
            ["Result"] = ("r", "Result<Integer, Fault>", true),
            ["StringElement"] = ("c", "String", false),
            ["Integer"] = ("2", "Integer", false),
            ["Duration"] = ("d", "Duration", false),
        };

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
              return m.any(kv => s.any(c => ({{expression}}).text == ""));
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
        if (Kinds[kind].Aggregate)
            return $"{DiagnosticCodes.UndefinedScalarArithmetic} `-{type}` is not an operation this language "
                + $"defines. `-` takes a scalar operand, and `{type}` is not one.";
        return kind switch
        {
            "Integer" => null,
            "StringElement" => $"{DiagnosticCodes.UndefinedScalarArithmetic} `-String` is not an operation "
                + "this language defines. A `String` is not a quantity, so it has no sign to flip.",
            _ => $"{DiagnosticCodes.UndefinedTemporalArithmetic} `-Duration` is not an operation this "
                + "language defines. a window is not signed here. Subtract the shorter `Duration` from "
                + "the longer one.",
        };
    }

    /// <summary>One binary cell with an aggregate operand.</summary>
    private static string Binary(string left, string op, string right)
    {
        var (leftType, rightType) = (Kinds[left].Type, Kinds[right].Type);
        var operation = $"`{leftType} {op} {rightType}` is not an operation this language defines.";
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
            var rendered = left == "StringElement" ? rightType : leftType;
            return $"{DiagnosticCodes.ImplicitRendering} `String + {rendered}` renders the `{rendered}` with a "
                + "format the domain never chose. The emitted concatenation calls the host's `ToString()` "
                + "under the ambient culture, so one value produces different text on different machines. "
                + "Concatenate `String` with `String`, and state the format where the text is built.";
        }
        var aggregate = Kinds[left].Aggregate ? leftType : rightType;
        return $"{DiagnosticCodes.UndefinedScalarArithmetic} {operation} `{op}` takes scalar operands, "
            + $"and `{aggregate}` is not one.";
    }
}
