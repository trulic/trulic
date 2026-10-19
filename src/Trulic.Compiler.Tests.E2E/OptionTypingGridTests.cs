using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Three rules over an <c>Option</c> value, each crossed with the axes it
/// turns on. Each clean cell analyses clean, compiles, runs its rows, and has
/// a row that fails.
/// <list type="bullet">
///   <item>A <c>Some</c> or <c>None</c> pattern over a subject typed by an
///   alias of an <c>Option</c> matches the base <c>Option</c> (#1146).</item>
///   <item>An <c>Option</c> of one number at a slot of an <c>Option</c> of
///   another number converts the payload (#1147). A whole-number narrowing is
///   checked at run time and fails as an overflow does. A <c>Decimal</c>
///   payload at a whole-number payload slot is <c>TRULIC2115</c>.</item>
///   <item>Two <c>Option</c> values order when they hold one payload type that
///   orders: <c>None</c> before every <c>Some</c>, and two <c>Some</c> values
///   by their payloads (#1148). Any other <c>Option</c> ordering is
///   <c>TRULIC2126</c>.</item>
/// </list>
/// <para>
/// The numeric axis is <see cref="CommonEmitter.HostMappedScalarNames"/>
/// filtered by <see cref="ScalarSlotFit.IsNumeric"/>, and the payload axis of
/// the ordering is all of <see cref="CommonEmitter.HostMappedScalarNames"/>.
/// The expected outcome of each pair and each payload is written here, and
/// <see cref="TheWrittenTables_CoverTheDerivedAxes"/> crosses each written
/// table with the derived axis, so a name the language adds fails there by
/// name. The positions, the pattern forms and the operand spellings are
/// hand-kept: a position or a form the language adds is not crossed until an
/// axis here names it.
/// </para>
/// </summary>
public sealed class OptionTypingGridTests
{
    // ---------------------------------------------------------------------
    // #1147: an Option payload at an Option slot of another number.
    // ---------------------------------------------------------------------

    private static readonly string[] Numerics =
    [
        .. CommonEmitter.HostMappedScalarNames
            .Where(ScalarSlotFit.IsNumeric)
            .OrderBy(name => name, StringComparer.Ordinal),
    ];

    /// <summary>The whole-number narrowings: the payload converts, and a
    /// value out of the slot's range fails at run time.</summary>
    private static readonly HashSet<string> CheckedNarrowings =
        new(StringComparer.Ordinal) { "Int64|Int32", "Integer|Int32" };

    /// <summary>The narrowings from <c>Decimal</c>, which would drop a
    /// fraction: <c>TRULIC2115</c>.</summary>
    private static readonly HashSet<string> RefusedNarrowings =
        new(StringComparer.Ordinal) { "Decimal|Int32", "Decimal|Int64", "Decimal|Integer" };

    /// <summary>A value that fits the payload type and not the slot type, or
    /// the largest value of an <c>Int32</c> payload when the pair widens.</summary>
    private static string Big(string value) => value == "Int32" ? "2000000000" : "3000000000";

    /// <summary>
    /// The positions of the slot. <c>h</c> is an <c>H</c>, whose field
    /// <c>O</c> is an <c>Option</c> of the value type and whose field
    /// <c>X</c> is the value type. Each renders the function <c>F</c> from the
    /// slot type <c>S</c> and the value, and the row input for an example.
    /// </summary>
    private static readonly Dictionary<string, (Func<string, string, string> Body, Func<string, string, string> Input)> Positions =
        new(StringComparer.Ordinal)
        {
            ["if"] = ((s, value) => $$"""
                pure F(h: H): {{s}}
                @ROWS@
                {
                  return if (h.X == h.X) { {{value}} } else { None };
                }
                """, (example, _) => $"H.{example}"),
            ["match"] = ((s, value) => $$"""
                pure F(h: H): {{s}}
                @ROWS@
                {
                  return match h.X == h.X {
                    true => {{value}}
                    false => None
                  };
                }
                """, (example, _) => $"H.{example}"),
            ["list"] = ((s, value) => $$"""
                pure F(h: H): List<{{s}}>
                @ROWS@
                {
                  return [{{value}}];
                }
                """, (example, _) => $"H.{example}"),
            ["with"] = ((s, value) => $$"""
                shape G {
                  O: {{s}}
                }

                pure F(h: H): {{s}}
                @ROWS@
                {
                  let g = G { O: None };
                  let changed = g with { O: {{value}} };
                  return changed.O;
                }
                """, (example, _) => $"H.{example}"),
            // The example of a shape is built when the shape is first read, so an
            // overflow there fails that shape's initialiser. The `Big` example
            // has a shape of its own, so it cannot fail the other rows.
            ["example"] = ((s, value) => $$"""
                shape G {
                  O: {{s}}

                  example Small {
                    O: {{value.Replace("h.", "H.Small.", StringComparison.Ordinal)}}
                  }

                  example Empty {
                    O: {{value.Replace("h.", "H.Empty.", StringComparison.Ordinal)}}
                  }
                }

                shape GBig {
                  O: {{s}}

                  example Big {
                    O: {{value.Replace("h.", "H.Big.", StringComparison.Ordinal)}}
                  }
                }

                pure F(o: {{s}}): {{s}}
                @ROWS@
                {
                  return o;
                }
                """, (example, _) => example == "Big" ? "GBig.Big.O" : $"G.{example}.O"),
            ["let"] = ((s, value) => $$"""
                pure F(h: H): {{s}}
                @ROWS@
                {
                  let o: {{s}} = {{value}};
                  return o;
                }
                """, (example, _) => $"H.{example}"),
            ["return"] = ((s, value) => $$"""
                pure F(h: H): {{s}}
                @ROWS@
                {
                  return {{value}};
                }
                """, (example, _) => $"H.{example}"),
            ["call-argument"] = ((s, value) => $$"""
                pure Id(o: {{s}}): {{s}}
                {
                  return o;
                }

                pure F(h: H): {{s}}
                @ROWS@
                {
                  return Id({{value}});
                }
                """, (example, _) => $"H.{example}"),
            ["verify-row"] = ((s, _) => $$"""
                pure F(o: {{s}}): {{s}}
                @ROWS@
                {
                  return o;
                }
                """, (example, spelling) => spelling == "value" ? $"H.{example}.O" : $"Some(H.{example}.X)"),
            ["field"] = ((s, value) => $$"""
                shape G {
                  O: {{s}}
                }

                pure F(h: H): {{s}}
                @ROWS@
                {
                  let g = G { O: {{value}} };
                  return g.O;
                }
                """, (example, _) => $"H.{example}"),
        };

    /// <summary>The spellings of the value: the field read, and <c>Some</c>
    /// over the payload, as in the issue.</summary>
    private static readonly string[] ValueSpellings = ["value", "some"];

    public static TheoryData<string, string, string, string> PayloadCells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var value in Numerics)
            foreach (var slot in Numerics)
                foreach (var position in Positions.Keys)
                    foreach (var spelling in ValueSpellings)
                        data.Add(value, slot, position, spelling);
        return data;
    }

    [Theory]
    [MemberData(nameof(PayloadCells))]
    public void AnOptionPayload_FillsAnOptionSlotOfAnotherNumber(
        string value, string slot, string position, string spelling)
    {
        var pair = $"{value}|{slot}";
        var big = Big(value);
        var (body, input) = Positions[position];
        var s = $"Option<{slot}>";
        var read = spelling == "value" ? "h.O" : "Some(h.X)";
        Func<string, string> wrap = position == "list" ? e => $"[{e}]" : e => e;
        var rows = $$"""
              verify "small" { ({{input("Small", spelling)}}) == {{wrap("Some(7)")}} }
              verify "big" { ({{input("Big", spelling)}}) == {{wrap(CheckedNarrowings.Contains(pair) ? "None" : $"Some({big})")}} }
              verify "empty" { ({{input("Empty", spelling)}}) == {{wrap(spelling == "value" ? "None" : "Some(0)")}} }
              verify "wrong" { ({{input("Small", spelling)}}) == {{wrap("Some(8)")}} }
            """;
        var module = $$"""
            module Probe.OptionSlot

            shape H {
              O: Option<{{value}}>
              X: {{value}}

              example Small {
                O: Some(7)
                X: 7
              }

              example Big {
                O: Some({{big}})
                X: {{big}}
              }

              example Empty {
                O: None
                X: 0
              }
            }

            {{body(s, read).Replace("@ROWS@", rows.TrimEnd(), StringComparison.Ordinal)}}
            """;

        if (RefusedNarrowings.Contains(pair))
        {
            // A verify row is a slot of its own, so each of the four rows is
            // refused, and so is each of the three examples. The "big" row
            // compares `Some(3000000000)` with an `Option<Int32>` subject, a
            // payload the element cannot hold, which the comparison owner
            // refuses beside the slot's refusal (TRULIC2143, #1160); inside a
            // list literal the payload is no comparison operand.
            var slots = position switch { "verify-row" => 4, "example" => 3, _ => 1 };
            string[] outsideRange = slot == "Int32" && position != "list"
                ? [DiagnosticCodes.OptionPayloadOutsideElementRange]
                : [];
            Assert.Equal(
                [.. Enumerable.Repeat(DiagnosticCodes.ScalarSlotTypeMismatch, slots), .. outsideRange],
                AnalysisErrors([module]).Select(d => d.Code));
            return;
        }

        var bigResult = !CheckedNarrowings.Contains(pair)
            ? "big: Pass"
            : position == "example"
                ? "big: Unverified The type initializer for 'Probe.OptionSlot.GBig' threw an exception."
                : "big: Unverified Arithmetic operation resulted in an overflow.";
        Assert.Equal(["small: Pass", bigResult, "empty: Pass", "wrong: Fail"], RunRows([module]));
    }

    /// <summary>The message of the refusal names the two <c>Option</c> types
    /// and the payload remedy.</summary>
    [Fact]
    public void ADecimalPayloadAtAWholeNumberPayloadSlot_IsRefusedByName()
    {
        var module = """
            module Probe.OptionSlot

            pure F(d: Option<Decimal>): Option<Int32>
            {
              return d;
            }
            """;
        var diagnostic = Assert.Single(AnalysisErrors([module]));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, diagnostic.Code);
        Assert.Equal(
            "A value of type `Option<Decimal>` cannot fill the `Option<Int32>` slot required here: "
            + "a `Decimal` payload would lose its fraction in an `Int32` payload, and only a "
            + "whole-number payload narrows with a check. Declare the payload as an `Int32`, or "
            + "widen the slot.",
            diagnostic.Message);
    }

    // ---------------------------------------------------------------------
    // #1148: ordering two Option values.
    // ---------------------------------------------------------------------

    /// <summary>The payload types that order, with two values in order. A
    /// string literal spells a temporal value where the slot states the
    /// type.</summary>
    private static readonly Dictionary<string, (string Lo, string Hi)> OrderedPayloads =
        new(StringComparer.Ordinal)
        {
            ["Date"] = ("\"2026-01-01\"", "\"2026-01-02\""),
            ["DateTime"] = ("\"2026-01-01T09:30\"", "\"2026-01-01T10:30\""),
            ["Decimal"] = ("1.5", "2.5"),
            ["Duration"] = ("\"PT1H\"", "\"PT2H\""),
            ["Instant"] = ("\"2026-01-01T00:00:00Z\"", "\"2026-01-02T00:00:00Z\""),
            ["Int32"] = ("4", "5"),
            ["Int64"] = ("4", "5"),
            ["Integer"] = ("4", "5"),
            ["String"] = ("\"a\"", "\"b\""),
            ["Time"] = ("\"09:30\"", "\"10:30\""),
        };

    /// <summary>The payload types with no order (§6.9.2).</summary>
    private static readonly string[] UnorderedPayloads =
        ["Boolean", "Bytes", "CalendarDuration", "DayOfWeek", "Uuid", "Zone"];

    private static readonly string[] Operators = ["<", "<=", ">", ">="];

    /// <summary>The spellings of the two operands: a typed value on each
    /// side, or a typed value beside <c>Some</c> of a constant or beside
    /// <c>None</c>, on either side.</summary>
    private static readonly string[] OperandForms = ["typed-typed", "typed-some", "some-typed", "typed-none", "none-typed"];

    public static TheoryData<string, string> OrderingCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var payload in OrderedPayloads.Keys.Order(StringComparer.Ordinal))
            foreach (var form in OperandForms)
                data.Add(payload, form);
        return data;
    }

    /// <summary>The rank of a value in the order: <c>None</c>, then the low
    /// <c>Some</c>, then the high one.</summary>
    private static readonly (string Name, int Rank)[] Values = [("None", 0), ("lo", 1), ("hi", 2)];

    private static bool Holds(string op, int left, int right) => op switch
    {
        "<" => left < right,
        "<=" => left <= right,
        ">" => left > right,
        ">=" => left >= right,
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };

    [Theory]
    [MemberData(nameof(OrderingCells))]
    public void TwoOptions_OrderNoneFirstThenByPayload(string payload, string form)
    {
        var (lo, hi) = OrderedPayloads[payload];
        string Spell(string name) => name switch { "None" => "None", "lo" => $"Some({lo})", _ => $"Some({hi})" };

        var functions = new List<string>();
        var expected = new List<string>();
        for (var index = 0; index < Operators.Length; index++)
        {
            var op = Operators[index];
            var (parameters, comparison, rows) = form switch
            {
                "typed-typed" => (
                    $"o: Option<{payload}>, p: Option<{payload}>",
                    $"o {op} p",
                    Values.SelectMany(l => Values.Select(r => (Input: $"{Spell(l.Name)}, {Spell(r.Name)}", Holds: Holds(op, l.Rank, r.Rank)))).ToList()),
                "typed-some" => (
                    $"o: Option<{payload}>",
                    $"o {op} Some({lo})",
                    Values.Select(l => (Input: Spell(l.Name), Holds: Holds(op, l.Rank, 1))).ToList()),
                "some-typed" => (
                    $"o: Option<{payload}>",
                    $"Some({lo}) {op} o",
                    Values.Select(r => (Input: Spell(r.Name), Holds: Holds(op, 1, r.Rank))).ToList()),
                "typed-none" => (
                    $"o: Option<{payload}>",
                    $"o {op} None",
                    Values.Select(l => (Input: Spell(l.Name), Holds: Holds(op, l.Rank, 0))).ToList()),
                "none-typed" => (
                    $"o: Option<{payload}>",
                    $"None {op} o",
                    Values.Select(r => (Input: Spell(r.Name), Holds: Holds(op, 0, r.Rank))).ToList()),
                _ => throw new ArgumentOutOfRangeException(nameof(form)),
            };
            var verify = string.Join("\n", rows.Select((row, i) =>
                $"  verify \"r{index}x{i}\" {{ ({row.Input}) == {(row.Holds ? "true" : "false")} }}"));
            var wrong = rows[0];
            verify += $"\n  verify \"r{index}wrong\" {{ ({wrong.Input}) == {(wrong.Holds ? "false" : "true")} }}";
            functions.Add($$"""
                pure F{{index}}({{parameters}}): Boolean
                {{verify}}
                {
                  return {{comparison}};
                }
                """);
            expected.AddRange(rows.Select((_, i) => $"r{index}x{i}: Pass"));
            expected.Add($"r{index}wrong: Fail");
        }

        var module = $"module Probe.OptionOrder\n\n{string.Join("\n\n", functions)}\n";
        Assert.Equal(expected, RunRows([module]));
    }

    /// <summary>An <c>Option</c> of an <c>Option</c> orders by the same rule,
    /// one layer at a time.</summary>
    [Fact]
    public void ANestedOption_OrdersByTheSameRule()
    {
        string[] values = ["None", "Some(None)", "Some(Some(4))", "Some(Some(5))"];
        var rows = new List<string>();
        var expected = new List<string>();
        for (var l = 0; l < values.Length; l++)
            for (var r = 0; r < values.Length; r++)
            {
                rows.Add($"  verify \"r{l}{r}\" {{ ({values[l]}, {values[r]}) == {(l < r ? "true" : "false")} }}");
                expected.Add($"r{l}{r}: Pass");
            }
        rows.Add("  verify \"wrong\" { (None, Some(None)) == false }");
        expected.Add("wrong: Fail");
        var module = $$"""
            module Probe.OptionOrder

            pure F(o: Option<Option<Integer>>, p: Option<Option<Integer>>): Boolean
            {{string.Join("\n", rows)}}
            {
              return o < p;
            }
            """;
        Assert.Equal(expected, RunRows([module]));
    }

    public static TheoryData<string, string, string> RefusedOrderings()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var payload in UnorderedPayloads)
            foreach (var form in new[] { "typed-typed", "typed-none", "none-typed" })
                data.Add($"Option<{payload}>", $"Option<{payload}>", form);
        data.Add("Option<Option<Bytes>>", "Option<Option<Bytes>>", "typed-typed");
        data.Add("Option<P>", "Option<P>", "typed-typed");
        data.Add("Option<Status>", "Option<Status>", "typed-typed");
        data.Add("Option<List<Integer>>", "Option<List<Integer>>", "typed-typed");
        data.Add("Option<Integer>", "Option<Int32>", "typed-typed");
        data.Add("Option<Integer>", "Integer", "typed-typed");
        data.Add("Integer", "Option<Integer>", "typed-typed");
        return data;
    }

    /// <summary>An <c>Option</c> whose payload does not order, two
    /// <c>Option</c> values of different payload types, and an <c>Option</c>
    /// beside a scalar are each <c>TRULIC2126</c>, and nothing else.</summary>
    [Theory]
    [MemberData(nameof(RefusedOrderings))]
    public void AnOptionOrderingTheRuleDoesNotDefine_IsRefused(string left, string right, string form)
    {
        var (parameters, comparison) = form switch
        {
            "typed-typed" => ($"o: {left}, p: {right}", "o < p"),
            "typed-none" => ($"o: {left}", "o < None"),
            _ => ($"o: {left}", "None < o"),
        };
        var module = $$"""
            module Probe.OptionOrder

            shape P {
              X: Integer
            }

            union Status {
              Draft
              Live
            }

            pure F({{parameters}}): Boolean
            {
              return {{comparison}};
            }
            """;
        Assert.Equal([DiagnosticCodes.NonScalarRelationalOperand], AnalysisErrors([module]).Select(d => d.Code));
    }

    /// <summary>
    /// A <c>Some</c> or <c>None</c> with no type of its own takes the other
    /// operand's type only when its payload fits it, and only beside an
    /// <c>Option</c>. Each other spelling is <c>TRULIC2126</c>, on either side.
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusedConstantOrderings))]
    public void AConstantOperandThatDoesNotFit_IsRefused(string left, string right)
    {
        var module = $$"""
            module Probe.OptionOrder

            pure F(a: Option<Integer>, n: Integer): Boolean
            {
              return {{left}} < {{right}};
            }
            """;
        Assert.Equal([DiagnosticCodes.NonScalarRelationalOperand], AnalysisErrors([module]).Select(d => d.Code));
    }

    public static TheoryData<string, string> RefusedConstantOrderings()
    {
        var data = new TheoryData<string, string>();
        foreach (var (typed, constant) in new[]
                 {
                     ("a", "Some(\"x\")"), ("a", "Some(1.5)"), ("a", "Some(true)"), ("a", "Some(Some(1))"),
                     ("n", "Some(1)"), ("n", "None"),
                 })
        {
            data.Add(typed, constant);
            data.Add(constant, typed);
        }
        data.Add("None", "None");
        data.Add("Some(None)", "None");
        data.Add("None", "Some(None)");
        data.Add("Some(1)", "Some(1.5)");
        return data;
    }

    /// <summary>Constants that fit the other operand still order, on either
    /// side.</summary>
    [Theory]
    [InlineData("a < Some(-1)", "false")]
    [InlineData("Some(-1) < a", "true")]
    [InlineData("Some(Some(1)) < b", "false")]
    [InlineData("b < Some(None)", "false")]
    [InlineData("Some(1) < Some(2)", "true")]
    [InlineData("None < Some(2)", "true")]
    public void AConstantOperandThatFits_Orders(string comparison, string expected)
    {
        var module = $$"""
            module Probe.OptionOrder

            pure F(a: Option<Integer>, b: Option<Option<Integer>>): Boolean
              verify "row" { (Some(0), Some(None)) == {{expected}} }
              verify "wrong" { (Some(0), Some(None)) == {{(expected == "true" ? "false" : "true")}} }
            {
              return {{comparison}};
            }
            """;
        Assert.Equal(["row: Pass", "wrong: Fail"], RunRows([module]));
    }

    /// <summary>
    /// A verify row that orders its result reads the whole result type, so an
    /// <c>Option</c> row follows the rule a body comparison follows.
    /// </summary>
    [Fact]
    public void AnOrderingRow_OverAnOptionResult_Orders()
    {
        var module = """
            module Probe.OptionOrder

            pure Next(n: Integer): Option<Integer>
              verify "row" { (1) < Next(2) }
              verify "none" { (0) > None }
            {
              return Some(n);
            }
            """;
        Assert.Equal(["row: Pass", "none: Pass"], RunRows([module]));
    }

    /// <summary>The same row over an <c>Option</c> of a payload with no order
    /// is refused.</summary>
    [Fact]
    public void AnOrderingRow_OverAnOptionOfAPayloadWithNoOrder_IsRefused()
    {
        var module = """
            module Probe.OptionOrder

            pure Keep(o: Option<Bytes>): Option<Bytes>
              verify "row" { (None) <= None }
            {
              return o;
            }
            """;
        Assert.Equal([DiagnosticCodes.NonScalarRelationalOperand], AnalysisErrors([module]).Select(d => d.Code));
    }

    /// <summary>The refusal names the payload that does not order.</summary>
    [Theory]
    [InlineData("Option<Bytes>", "Option<Bytes>",
        "`<` orders two `Option` values only when they hold one payload type that orders. "
        + "`Option<Bytes>` and `Option<Bytes>` do not: `Bytes` has no order.")]
    [InlineData("Option<Integer>", "Option<Int32>",
        "`<` orders two `Option` values only when they hold one payload type that orders. "
        + "`Option<Integer>` and `Option<Int32>` do not: the payload types differ.")]
    public void TheOptionOrderingRefusal_NamesWhy(string left, string right, string message)
    {
        var module = $$"""
            module Probe.OptionOrder

            pure F(o: {{left}}, p: {{right}}): Boolean
            {
              return o < p;
            }
            """;
        var diagnostic = Assert.Single(AnalysisErrors([module]));
        Assert.Equal(DiagnosticCodes.NonScalarRelationalOperand, diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
    }

    // ---------------------------------------------------------------------
    // #1146: a Some or None pattern over an alias of an Option.
    // ---------------------------------------------------------------------

    /// <summary>
    /// The subject types: an alias of an <c>Option</c>, a chain of two, an
    /// <c>Option</c> whose payload is such an alias, and an alias of that.
    /// The flag says whether the subject nests an <c>Option</c> in its
    /// payload, so a pattern reaches the status through two layers.
    /// </summary>
    private static readonly Dictionary<string, (string Type, bool Nested)> Subjects =
        new(StringComparer.Ordinal)
        {
            ["alias"] = ("M1", false),
            ["chain"] = ("M2", false),
            ["alias-in-payload"] = ("Option<M1>", true),
            ["chain-in-payload"] = ("Option<M2>", true),
            ["alias-over-payload"] = ("N", true),
        };

    /// <summary>The payload patterns: a variant, a binding read through
    /// <c>Code</c>, and a discard.</summary>
    private static readonly Dictionary<string, (Func<Func<string, string>, string> Arms, int Draft, int Live)> PayloadForms =
        new(StringComparer.Ordinal)
        {
            ["variant"] = (wrap => $"{wrap("Status.Draft")} => 1\n    {wrap("Status.Live")} => 2", 1, 2),
            ["binding"] = (wrap => $"{wrap("s")} => Code(s)", 1, 2),
            ["discard"] = (wrap => $"{wrap("_")} => 3", 3, 3),
        };

    /// <summary>The closing arms: <c>None</c>, or a wildcard.</summary>
    private static readonly string[] Closings = ["none", "wildcard"];

    public static TheoryData<string, string, string> PatternCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var subject in Subjects.Keys)
            foreach (var form in PayloadForms.Keys)
                foreach (var closing in Closings)
                    data.Add(subject, form, closing);
        return data;
    }

    [Theory]
    [MemberData(nameof(PatternCells))]
    public void ASomePatternOverAnAliasOfAnOption_MatchesTheBaseOption(
        string subject, string form, string closing)
    {
        var (type, nested) = Subjects[subject];
        string Wrap(string payload) => nested ? $"Some(Some({payload}))" : $"Some({payload})";
        var (arms, draft, live) = PayloadForms[form];
        var closingArms = closing == "wildcard"
            ? "_ => 0"
            : nested ? "Some(None) => 0\n    None => 0" : "None => 0";
        var rows = new List<(string Name, string Input, int Expected)>
        {
            ("draft", Wrap("Status.Draft"), draft),
            ("live", Wrap("Status.Live"), live),
            ("none", "None", 0),
        };
        if (nested)
            rows.Add(("inner", "Some(None)", 0));
        var verify = string.Join("\n", rows.Select(r => $"  verify \"{r.Name}\" {{ ({r.Input}) == {r.Expected} }}"))
            + $"\n  verify \"wrong\" {{ ({Wrap("Status.Draft")}) == 9 }}";
        var module = $$"""
            module Probe.OptionAlias

            union Status {
              Draft
              Live
            }

            type M1: Option<Status>
            type M2: M1
            type N: Option<M1>

            pure Code(s: Status): Integer
            {
              return match s {
                Draft => 1
                Live => 2
              };
            }

            pure F(m: {{type}}): Integer
            {{verify}}
            {
              return match m {
                {{arms(Wrap).Replace("\n", "\n    ", StringComparison.Ordinal)}}
                {{closingArms.Replace("\n", "\n    ", StringComparison.Ordinal)}}
              };
            }
            """;
        Assert.Equal(
            [.. rows.Select(r => $"{r.Name}: Pass"), "wrong: Fail"],
            RunRows([module]));
    }

    /// <summary>
    /// An <c>Option</c> arm set that does not close the subject keeps the
    /// fallback: a missing variant, a variant destructure whose field is named
    /// <c>Value</c> (the shape of the alias wrap, which closure must not read
    /// through), and a nested set without <c>Some(None)</c>. The row that no
    /// arm matches reports the fallback's message, never the host's
    /// "Non-exhaustive switch expression".
    /// </summary>
    [Theory]
    [MemberData(nameof(IncompleteCells))]
    public void AnIncompleteOptionArmSet_KeepsTheFallback(string subject, string form)
    {
        var (type, nested) = IncompleteSubjects[subject];
        string Wrap(string payload) => nested ? $"Some(Some({payload}))" : $"Some({payload})";
        var (arms, matched, unmatched) = form switch
        {
            "missing-variant" => (
                $"{Wrap("U.A { Value: v }")} => v\n    None => 0",
                Wrap("U.A(4)"),
                Wrap("U.C")),
            "value-field" => (
                $"{Wrap("U.A { Value: v }")} => v\n    {Wrap("U.C")} => 0\n    None => 0",
                Wrap("U.A(4)"),
                Wrap("U.B(3)")),
            _ => (
                "Some(Some(_)) => 4\n    None => 0",
                Wrap("U.A(4)"),
                "Some(None)"),
        };
        if (nested && form != "missing-inner-none")
            arms += "\n    Some(None) => 0";
        var module = $$"""
            module Probe.OptionAlias

            union U {
              A(Value: Integer)
              B(Value: Integer)
              C
            }

            type MU: Option<U>

            pure F(m: {{type}}): Integer
              verify "matched" { ({{matched}}) == 4 }
              verify "unmatched" { ({{unmatched}}) == 0 }
            {
              return match m {
                {{arms.Replace("\n", "\n    ", StringComparison.Ordinal)}}
              };
            }
            """;
        Assert.Equal(["matched: Pass", "unmatched: Unverified Non-exhaustive match"], RunRows([module]));
    }

    private static readonly Dictionary<string, (string Type, bool Nested)> IncompleteSubjects =
        new(StringComparer.Ordinal)
        {
            ["option"] = ("Option<U>", false),
            ["alias"] = ("MU", false),
            ["nested"] = ("Option<Option<U>>", true),
            ["alias-in-payload"] = ("Option<MU>", true),
        };

    public static TheoryData<string, string> IncompleteCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var (subject, (_, nested)) in IncompleteSubjects)
        {
            data.Add(subject, "missing-variant");
            data.Add(subject, "value-field");
            if (nested)
                data.Add(subject, "missing-inner-none");
        }
        return data;
    }

    /// <summary>
    /// A wildcard after a closed nested set is unreachable. Analysis says so
    /// (TRULIC2049, a warning), and the emitter drops the arm, so the host
    /// never sees it.
    /// </summary>
    [Fact]
    public void AWildcardAfterAClosedNestedSet_IsUnreachable()
    {
        var module = """
            module Probe.OptionAlias

            pure F(m: Option<Option<Integer>>): Integer
              verify "some" { (Some(Some(4))) == 4 }
              verify "inner" { (Some(None)) == 1 }
              verify "none" { (None) == 0 }
            {
              return match m {
                Some(Some(x)) => x
                Some(None) => 1
                None => 0
                _ => 9
              };
            }
            """;
        var warning = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Code == DiagnosticCodes.UnreachableMatchArm);
        Assert.Equal(
            "Match arm 4 is unreachable because arms 1-3 already cover every Option value",
            warning.Message);
        Assert.Equal(["some: Pass", "inner: Pass", "none: Pass"], RunRows([module]));
    }

    /// <summary>A <c>Some</c> or <c>None</c> pattern on a field typed by an
    /// alias of an <c>Option</c>, inside a shape destructure, tests the
    /// <c>Option</c> the alias wraps.</summary>
    [Fact]
    public void AnOptionPatternOnAnAliasTypedField_MatchesTheBaseOption()
    {
        var module = """
            module Probe.OptionAlias

            type M: Option<Integer>

            shape H {
              O: M

              example Five {
                O: Some(5)
              }

              example Empty {
                O: None
              }
            }

            pure F(h: H): Integer
              verify "some" { (H.Five) == 5 }
              verify "none" { (H.Empty) == 0 }
              verify "wrong" { (H.Five) == 0 }
            {
              return match h {
                H { O: Some(v) } => v
                H { O: None } => 0
                _ => 9
              };
            }
            """;
        Assert.Equal(["some: Pass", "none: Pass", "wrong: Fail"], RunRows([module]));
    }

    /// <summary>
    /// A <c>Some</c> of a constant that does not spell its payload slot is
    /// <c>TRULIC2115</c>, one layer down or two; a nested <c>Some</c> is
    /// judged at the inner payload, as the emitter writes it.
    /// </summary>
    [Theory]
    [InlineData("Option<Int32>", "Some(1.5)", "Some(1.5)", "Option<Int32>", "a `Decimal` payload would lose its fraction in an `Int32` payload, and only a whole-number payload narrows with a check. Declare the payload as an `Int32`, or widen the slot")]
    [InlineData("Option<Option<Int32>>", "Some(Some(1.5))", "Some(1.5)", "Option<Int32>", "a `Decimal` payload would lose its fraction in an `Int32` payload, and only a whole-number payload narrows with a check. Declare the payload as an `Int32`, or widen the slot")]
    [InlineData("Option<Int32>", "Some(\"x\")", "Some(\"x\")", "Option<Int32>", "a `String` is not an `Int32`, and this language defines no conversion between them")]
    public void AConstantPayloadThatDoesNotSpellItsSlot_IsRefused(
        string slot, string value, string judged, string judgedSlot, string remedy)
    {
        var module = $$"""
            module Probe.OptionSlot

            pure F(n: Integer): {{slot}}
            {
              return {{value}};
            }
            """;
        var diagnostic = Assert.Single(AnalysisErrors([module]));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, diagnostic.Code);
        Assert.Equal($"`{judged}` cannot fill the `{judgedSlot}` slot required here: {remedy}.", diagnostic.Message);
    }

    /// <summary>A <c>Some</c> of a constant that spells its payload slot still
    /// target-types.</summary>
    [Theory]
    [InlineData("Option<Int32>", "Some(-4)", "Some(-4)")]
    [InlineData("Option<Decimal>", "Some(4)", "Some(4.0)")]
    [InlineData("Option<Option<Int32>>", "Some(Some(4))", "Some(Some(4))")]
    [InlineData("Option<Date>", "Some(\"2026-01-01\")", "Some(\"2026-01-01\")")]
    public void AConstantPayloadThatSpellsItsSlot_TargetTypes(string slot, string value, string expected)
    {
        var module = $$"""
            module Probe.OptionSlot

            pure F(n: Integer): {{slot}}
              verify "row" { (0) == {{expected}} }
              verify "wrong" { (0) == None }
            {
              return {{value}};
            }
            """;
        Assert.Equal(["row: Pass", "wrong: Fail"], RunRows([module]));
    }

    // ---------------------------------------------------------------------
    // The axes.
    // ---------------------------------------------------------------------

    [Fact]
    public void TheWrittenTables_CoverTheDerivedAxes()
    {
        Assert.Equal(["Decimal", "Int32", "Int64", "Integer"], Numerics);

        var narrowings = (from value in Numerics
                          from slot in Numerics
                          where !ScalarSlotFit.Accepts(value, slot)
                          select $"{value}|{slot}").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
            CheckedNarrowings.Concat(RefusedNarrowings).Order(StringComparer.Ordinal).ToList(),
            narrowings);

        Assert.Equal(
            CommonEmitter.HostMappedScalarNames.Order(StringComparer.Ordinal).ToList(),
            OrderedPayloads.Keys.Concat(UnorderedPayloads).Order(StringComparer.Ordinal).ToList());

        Assert.Equal(16 * 10 * 2, PayloadCells().Count);
        Assert.Equal(10 * 5, OrderingCells().Count);
        Assert.Equal(6 * 3 + 7, RefusedOrderings().Count);
        Assert.Equal(5 * 3 * 2, PatternCells().Count);
    }

    /// <summary>
    /// The written order table agrees with the rule the bare operator uses
    /// over a payload and itself: a name orders as a payload exactly when
    /// <c>a &lt; b</c> over two values of it is defined.
    /// </summary>
    [Fact]
    public void TheOrderedPayloads_AreTheNamesTheBareOperatorOrders()
    {
        var ordered = CommonEmitter.HostMappedScalarNames
            .Where(name => ExpressionTypes.IsTemporalBase(name)
                ? ExpressionTypes.ClassifyTemporalArithmetic("<", name, name).Result is not null
                : ExpressionTypes.ClassifyScalarArithmetic("<", name, name).Result is not null)
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal(OrderedPayloads.Keys.Order(StringComparer.Ordinal).ToList(), ordered);
    }

    private static List<Diagnostic> AnalysisErrors(IReadOnlyList<string> sources)
    {
        var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
        return analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
    }

    private static List<string> RunRows(IReadOnlyList<string> sources)
    {
        var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis rejected the cell:\n" + string.Join("\n", errors));

        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config: null)
            .ToList();
        var compilation = CSharpCompilation.Create(
            "OptionTypingGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "The cell did not compile");

        return EmittedManifest.EntriesIn(Assembly.Load(peStream.ToArray()))
            .Select(entry =>
            {
                var context = new RecordingRunContext();
                entry.Run(context);
                var row = entry.Name.Split('_')[^1];
                return context.Outcome switch
                {
                    VerifyOutcome.Pass => $"{row}: Pass",
                    VerifyOutcome.Fail => $"{row}: Fail",
                    _ => $"{row}: {context.Outcome} {context.Message}",
                };
            })
            .ToList();
    }
}
