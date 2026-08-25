using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A string literal written at a <c>Date</c>, <c>Time</c> or <c>Uuid</c> slot
/// must name a value of that type (#854).
/// <para>
/// <see cref="ScalarLiteralTextRules"/> refused an <c>Instant</c>, a
/// <c>DateTime</c> and a <c>Duration</c> text that denoted no such value, and
/// left these three to the host's parse. So <c>"abc"</c> lowered to
/// <c>DateOnly.Parse("abc")</c>, <c>TimeOnly.Parse("abc")</c> and
/// <c>new Guid("abc")</c> — each an unconditional throw out of a function
/// declaring no rejection, from a program <c>compile check</c> passed.
/// </para>
/// <para>
/// The refusal is an UNDER-approximation and says so. The compiler targets
/// netstandard2.0, where <c>DateOnly</c> and <c>TimeOnly</c> do not exist, so
/// the rule cannot ask the parse the emitted code will run. It asks
/// <c>System.DateTime.TryParse</c> instead, whose accepted set is a strict
/// SUPERSET — measured, not assumed, by
/// <see cref="TheAcceptedSet_IsASupersetOfTheParseTheEmittedCodeRuns"/>. A text
/// it rejects cannot parse as either, so the rule never over-fires; a text it
/// accepts is declined even where the narrower parse would throw, and
/// <see cref="TheResidualGap"/> pins exactly which texts those are.
/// </para>
/// </summary>
public class CivilLiteralTextTests
{
    private static readonly string[] ValueNamingNames = ["Date", "Time", "Uuid"];

    /// <summary>A text that names a value of each type, for the silence rows.</summary>
    private static string Names(string type) => type switch
    {
        "Date" => "2026-01-20",
        "Time" => "12:00:00",
        "Uuid" => "11111111-1111-1111-1111-111111111111",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    // -------------------------------------------------------------------------
    // The routes a literal reaches a slot by. When the text rule refuses, ALL
    // of them refuse — the point of #854 is that one field walk answered two
    // ways.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Every position <c>OperandTypeGrid</c> crosses, at the three names, with
    /// the text that denotes nothing. Derived from the grid's own position axis
    /// so a new position is covered without an edit here.
    /// </summary>
    public static TheoryData<string, string> RefusingPositions()
    {
        var data = new TheoryData<string, string>();
        foreach (var position in OperandTypeGrid.Positions)
        {
            // A branch merge is typed by the host's common-type rule rather
            // than by a declared slot, so no literal target-types there; the
            // proof filter reaches no slot this classifier compiles.
            if (position is "branch-merge" or "where-clause") continue;
            foreach (var type in ValueNamingNames) data.Add(position, type);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(RefusingPositions))]
    public void ATextNamingNoValue_IsRefusedAtEveryRoute(string position, string type)
    {
        var outcome = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build(position, "String", type, "literal"));

        Assert.True(
            outcome.Render() == $"rejected [{DiagnosticCodes.ScalarLiteralNamesNoValue}]",
            $"`\"abc\"` at a `{type}` slot in the {position} position is '{outcome.Render()}'. "
            + "One field walk must not answer two ways: an `example` target-typed this text "
            + "into a runtime parse while a transition `with` refused it at the host, which is "
            + "the gap #854 closes from the text rule's side.\n" + outcome.Detail);
    }

    /// <summary>
    /// The literal SPELLING route — <c>Date("abc")</c> — and the target-typed
    /// comparison OPERAND route — <c>d &gt;= "abc"</c>. Both ask
    /// <see cref="ScalarLiteralTextRules"/> through
    /// <c>ScalarLiteralSpellingAnalyzer</c> rather than through the declared-type
    /// walk, so a row added to the owner reaches all three routes at once.
    /// </summary>
    [Theory]
    [InlineData("Date")]
    [InlineData("Time")]
    [InlineData("Uuid")]
    public void TheSpellingAndOperandRoutes_RefuseTheSameText(string type)
    {
        Assert.Equal(
            [DiagnosticCodes.ScalarLiteralNamesNoValue],
            Codes($$"""
                module Test.Spelling
                pure Op(): {{type}} { return {{type}}("abc"); }
                """));

        Assert.Equal(
            [DiagnosticCodes.ScalarLiteralNamesNoValue],
            Codes($$"""
                module Test.Operand
                pure Op(a: {{type}}): Boolean { return a == "abc"; }
                """));
    }

    /// <summary>
    /// The message names the offending text and the type it was written for, so
    /// the author can locate it, and the location is the literal's own.
    /// </summary>
    [Theory]
    [InlineData("Date")]
    [InlineData("Time")]
    [InlineData("Uuid")]
    public void TheRefusal_NamesTheTextAndTheType(string type)
    {
        var hit = Assert.Single(
            Diagnostics($$"""
                module Test.Message
                pure Op(): {{type}} { return {{type}}("abc"); }
                """),
            d => d.Code == DiagnosticCodes.ScalarLiteralNamesNoValue);

        Assert.Contains("\"abc\"", hit.Message, StringComparison.Ordinal);
        Assert.Contains($"`{type}`", hit.Message, StringComparison.Ordinal);
        Assert.Equal(2, hit.Location.Line);
    }

    // -------------------------------------------------------------------------
    // Silence. A new non-overridable refusal gets no evidence from the existing
    // corpus, which holds only code written before the rule.
    // -------------------------------------------------------------------------

    /// <summary>
    /// A text that DOES name a value, at every route the refusal reaches. Each
    /// analyses clean AND emit-compiles, because an over-fire here is an error
    /// the author cannot suppress.
    /// </summary>
    public static TheoryData<string, string> AcceptingPositions()
    {
        var data = new TheoryData<string, string>();
        foreach (var position in OperandTypeGrid.Positions)
        {
            // A transition `with` does not target-type a bare literal at all,
            // so even a text that NAMES a value fails there. That half of the
            // route disagreement is the emitter's and is pinned on its own at
            // AValidTextAtATransitionWith_IsStillNotTargetTyped.
            if (position is "branch-merge" or "where-clause" or "transition-update") continue;
            foreach (var type in ValueNamingNames) data.Add(position, type);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(AcceptingPositions))]
    public void ATextNamingAValue_StaysLegalAtEveryRoute(string position, string type)
    {
        var files = OperandTypeGrid.Build(position, "String", type, "literal")
            .Select(f => (f.Name, f.Source.Replace("\"abc\"", $"\"{Names(type)}\"", StringComparison.Ordinal)))
            .ToList();

        var outcome = InvariantClassifier.ClassifySources(files);

        Assert.True(outcome.Render() == "clean",
            $"`\"{Names(type)}\"` at a `{type}` slot in the {position} position is "
            + $"'{outcome.Render()}' but names a value of that type.\n" + outcome.Detail);
    }

    /// <summary>
    /// The other half of #854's route disagreement, which this change does NOT
    /// close and which is not the text rule's to close. An <c>example</c>
    /// emitter spells a bare literal through the string-literal scalar table;
    /// the transition emitter does not, so a text that NAMES a value is a
    /// CS0029 at a transition <c>with</c> and clean at an <c>example</c>.
    /// <para>
    /// Refusal parity is what the text rule buys, and it now holds:
    /// <see cref="ATextNamingNoValue_IsRefusedAtEveryRoute"/> covers
    /// <c>transition-update</c> along with every other route. ACCEPTANCE parity
    /// is an emitter question, so it is measured here rather than assumed
    /// closed.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Date")]
    [InlineData("Time")]
    [InlineData("Uuid")]
    public void AValidTextAtATransitionWith_IsStillNotTargetTyped(string type)
    {
        var outcome = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build("transition-update", "String", type, "literal")
                .Select(f => (f.Name,
                    f.Source.Replace("\"abc\"", $"\"{Names(type)}\"", StringComparison.Ordinal)))
                .ToList());

        Assert.True(outcome.Render() == "invariant-violation [CS0029]",
            $"`\"{Names(type)}\"` at a transition `with` is '{outcome.Render()}'. If it went "
            + "clean, the transition emitter learned to target-type a bare literal and this "
            + "row belongs in the accepting theory above.\n" + outcome.Detail);
    }

    /// <summary>
    /// The names this rule does NOT judge. A <c>String</c> slot takes any text
    /// by definition, and the three temporal names keep their own codes — a
    /// second refusal on one expression would name two causes for one fault.
    /// </summary>
    [Theory]
    [InlineData("String", "clean")]
    [InlineData("Instant", "rejected " + DiagnosticCodes.InstantLiteralWithoutOffset)]
    [InlineData("DateTime", "rejected " + DiagnosticCodes.ZonedDateTimeLiteral)]
    [InlineData("Duration", "rejected " + DiagnosticCodes.DurationLiteralNotADuration)]
    public void TheRuleJudgesOnlyItsOwnThreeNames(string type, string expected)
    {
        var outcome = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build("example-value", "String", type, "literal"));

        var render = expected == "clean"
            ? "clean"
            : $"rejected [{expected.Split(' ')[1]}]";
        Assert.Equal(render, outcome.Render());
    }

    /// <summary>
    /// A legal program at each of the three names, run end to end. The verify
    /// row is emitted, compiled AND RUN, so the claim is that the accepted text
    /// still denotes the value it names rather than merely compiling.
    /// </summary>
    [Theory]
    [InlineData("Date", "2026-01-20")]
    [InlineData("Time", "12:00:00")]
    [InlineData("Uuid", "11111111-1111-1111-1111-111111111111")]
    public void AnAcceptedTextStillRoundTrips(string type, string text)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.RoundTrip

            pure Rendered(): String
              verify "the literal renders the value it names" {
                () == "{{text}}"
              }
            {
              return {{type}}("{{text}}").text;
            }
            """)]);

        Assert.True(outcome.Render() == "clean", outcome.Detail);
    }

    // -------------------------------------------------------------------------
    // What the rule cannot see, measured rather than asserted away
    // -------------------------------------------------------------------------

    /// <summary>
    /// The claim the under-approximation rests on: every text the narrower
    /// parse accepts is one <c>System.DateTime.TryParse</c> accepts too. This
    /// runs the real <c>DateOnly</c> and <c>TimeOnly</c> parses — the test
    /// project targets net10.0, where the compiler cannot — so the rule's
    /// no-over-fire property is measured against the parse the emitted code
    /// actually runs, not argued from the documentation.
    /// </summary>
    [Fact]
    public void TheAcceptedSet_IsASupersetOfTheParseTheEmittedCodeRuns()
    {
        string[] texts =
        [
            "abc", "", "  ", "2026-01-20", "2026-06-11T09:30", "2026-06-11T09:30:00",
            "09:30", "12:00:00", "2026-13-45", "2026-06-11 09:30", "6/11/2026",
            "11 June 2026", "2026", "99:99:99", "2026-06-11T09:30:00Z", "P180D",
            "180.00:00:00", "-1", "0", "11111111-1111-1111-1111-111111111111",
        ];

        foreach (var text in texts)
        {
            var gate = ScalarLiteralTextRules.NamesADateOrTime(text);

            if (TryDateOnly(text))
            {
                Assert.True(gate,
                    $"`\"{text}\"` parses as a `DateOnly` but the compile-time gate rejects it, "
                    + "so the rule would refuse a legal literal.");
            }
            if (TryTimeOnly(text))
            {
                Assert.True(gate,
                    $"`\"{text}\"` parses as a `TimeOnly` but the compile-time gate rejects it, "
                    + "so the rule would refuse a legal literal.");
            }
        }
    }

    /// <summary>
    /// What the under-approximation lets through, named text by text. Each of
    /// these denotes no <c>Date</c> (or no <c>Time</c>) and still reaches the
    /// host parse, so each is a runtime throw the rule does not catch. Pinned so
    /// the residual is a measured list rather than a sentence — the day the
    /// compiler can ask the real parse, these rows flip and say so.
    /// </summary>
    [Theory]
    [InlineData("Date", "09:30")]
    [InlineData("Date", "2026-06-11 09:30")]
    [InlineData("Date", "2026-06-11T09:30:00Z")]
    [InlineData("Time", "2026-01-20")]
    [InlineData("Time", "2026-06-11 09:30")]
    [InlineData("Time", "2026-06-11T09:30:00Z")]
    public void TheResidualGap(string type, string text)
    {
        // The gate accepts it, which is why the rule declines.
        Assert.True(ScalarLiteralTextRules.NamesADateOrTime(text));
        Assert.False(type == "Date" ? TryDateOnly(text) : TryTimeOnly(text),
            $"`\"{text}\"` now parses as a `{type}`, so this row is no longer a gap — "
            + "remove it rather than leaving a residual that has closed.");

        var outcome = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build("example-value", "String", type, "literal")
                .Select(f => (f.Name, f.Source.Replace("\"abc\"", $"\"{text}\"", StringComparison.Ordinal)))
                .ToList());

        Assert.True(outcome.Render() == "clean",
            $"`\"{text}\"` at a `{type}` slot is '{outcome.Render()}'. If the rule reached it, "
            + "this residual has closed and the row belongs in the refusing theory above.");
    }

    private static bool TryDateOnly(string text) =>
        DateOnly.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out _);

    private static bool TryTimeOnly(string text) =>
        TimeOnly.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out _);

    private static IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> Diagnostics(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static string[] Codes(string source) =>
        Diagnostics(source)
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
}
