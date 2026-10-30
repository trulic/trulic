using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Arithmetic over the three CIVIL time names — <c>Date</c>, <c>Time</c> and
/// <c>LocalDateTime</c> — is refused under TRULIC2107, the code that already refuses
/// it over <c>Instant</c> and <c>Duration</c> (#793 item 2, #835).
/// <para>
/// The worst cell is <c>Time - Time</c>, and it is worst because the host
/// ACCEPTS it. The host's <c>TimeOnly - TimeOnly</c> yields a <c>TimeSpan</c>,
/// so the subtraction succeeds into a type §3.1 never names and no Trulic rule
/// governs. <c>LocalDateTime - LocalDateTime</c> is the same cell one name over. The
/// other three refusals replace a host diagnostic naming a C# type the source
/// never spelled; these two replace SILENCE, which is why they are pinned by
/// the refusal AND by the value the host form produces.
/// </para>
/// <para>
/// Ordering is the other answer, and it stays. §3.1 defines <c>&lt;</c> over two
/// values of one civil name, ADR-0029 puts <c>Date</c> and <c>Time</c> on the
/// timeline for exactly that, and <see cref="TheSilenceCorpus"/> holds every
/// adjacent legal program green through an emit-compile. A non-overridable
/// error that fires on one of them cannot even be suppressed.
/// </para>
/// </summary>
public class CivilTemporalArithmeticTests
{
    // -------------------------------------------------------------------------
    // The acceptance that was the defect
    // -------------------------------------------------------------------------

    /// <summary>
    /// The two cells no host diagnostic catches. Pinned by the host's
    /// ACCEPTANCE, not by the absence of a code: an assertion that merely
    /// looks for TRULIC2107 cannot tell these from a pair the host refuses
    /// anyway, and the whole point of these two is that nothing else refuses them.
    /// </summary>
    [Theory]
    [InlineData("Time", "\"12:00:00\"")]
    [InlineData("LocalDateTime", "\"2026-01-20T12:00\"")]
    public void SubtractingTwoOfOneCivilName_WasAcceptedIntoAnUnnamedType_AndIsNowRefused(
        string type, string sample)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.CivilSubtraction

            pure Op(a: {{type}}, b: {{type}}): Boolean
              verify "the shape of the signature, not its values" {
                ({{sample}}, {{sample}}) == true
              }
            {
              let r = a - b;
              return r == r;
            }
            """)]);

        Assert.Equal($"rejected [{DiagnosticCodes.UndefinedTemporalArithmetic}]", outcome.Render());
    }

    // -------------------------------------------------------------------------
    // The four #793 names, and the remedy each one gives
    // -------------------------------------------------------------------------

    /// <summary>
    /// Each refusal names a spelling that WORKS, and names NOTHING the program
    /// it refuses does not have. A remedy is only advice if the program it
    /// advises compiles, so <see cref="EveryRemedyNamesASpellingThatCompiles"/>
    /// runs the named form rather than asserting the sentence alone.
    /// <para>
    /// The second column is the #729 defect class, and it was live here: one
    /// catch-all arm answered every civil <c>+</c> and <c>-</c>, so
    /// <c>Time + Integer</c> — a program with no <c>Date</c> in it, over a
    /// receiver carrying no <c>daysUntil</c> — was told to "count days between
    /// two `Date` values with `daysUntil`, and write a `CalendarDuration`". A
    /// non-overridable error is an expensive place to be wrong about the
    /// program in front of you.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("a: Date, b: Date", "a - b", "a.daysUntil(b)", "CalendarDuration")]
    [InlineData("a: Date, b: Integer", "a + b", "CalendarDuration", "Instant")]
    [InlineData("a: Integer, b: Date", "a + b", "CalendarDuration", "Instant")]
    [InlineData("a: Date, b: Integer", "a - b", "CalendarDuration", "Instant")]
    [InlineData("a: Time, b: Time", "a - b", "Instant", "Date,daysUntil")]
    [InlineData("a: LocalDateTime, b: LocalDateTime", "a - b", "Instant", "daysUntil")]
    // The likeliest thing an ADR-0029 migrant writes, in both operand orders.
    [InlineData("a: LocalDateTime, d: Duration", "a + d", "Instant", "daysUntil,`Date`")]
    [InlineData("a: LocalDateTime, d: Duration", "a - d", "Instant", "daysUntil,`Date`")]
    [InlineData("a: Date, d: Duration", "a + d", "Instant", "daysUntil")]
    [InlineData("a: Time, d: Duration", "a - d", "Instant", "daysUntil,`Date`")]
    [InlineData("d: Duration, a: LocalDateTime", "d + a", "Instant", "daysUntil,`Date`")]
    // A civil label against a bare number, and against another position.
    [InlineData("a: Time, n: Integer", "a + n", "Time", "daysUntil,CalendarDuration,`Date`")]
    [InlineData("a: LocalDateTime, n: Integer", "a * n", "Duration", "daysUntil,`Date`")]
    [InlineData("a: Date, b: Time", "a + b", "Instant", "daysUntil,CalendarDuration")]
    [InlineData("a: LocalDateTime, b: Instant", "a - b", "Instant", "daysUntil,`Date`")]
    // A calendar span written as an operand. `+` has room for one answer and
    // "31 January plus one month" has two, so the span shifts through a member
    // and the refusal names both members (#798).
    [InlineData("a: Date, s: CalendarDuration", "a + s", "a.plus(span)", "daysUntil,Instant")]
    [InlineData("a: Date, s: CalendarDuration", "a - s", "a.plusClamping(span)", "daysUntil")]
    [InlineData("a: LocalDateTime, s: CalendarDuration", "a + s", "a.plus(span)", "daysUntil")]
    [InlineData("s: CalendarDuration, a: Date", "s + a", "a.plusClamping(span)", "daysUntil")]
    // A `Time` carries no calendar, so its refusal must not name a shift.
    [InlineData("t: Time, s: CalendarDuration", "t + s", "Time", "plus,daysUntil")]
    // Two spans, and a span against a window.
    [InlineData("s: CalendarDuration, r: CalendarDuration", "s + r",
        "CalendarDuration.Of(years, months, days)", "plus,daysUntil")]
    [InlineData("s: CalendarDuration, r: CalendarDuration", "s < r",
        "CalendarDuration", "plus,daysUntil")]
    [InlineData("s: CalendarDuration, n: Integer", "s * n",
        "CalendarDuration.Months(n)", "plus,daysUntil")]
    [InlineData("s: CalendarDuration, d: Duration", "s + d", "a.plus(span)", "daysUntil")]
    public void ACivilArithmeticRefusal_NamesTheSpellingThatWorks(
        string parameters, string body, string remedyNames, string remedyDoesNotName)
    {
        var source = $$"""
            module Test.CivilRemedy
            pure Op({{parameters}}): Boolean { let r = {{body}}; return r == r; }
            """;

        // The WHOLE set, so a second refusal firing alongside fails here.
        Assert.Equal([DiagnosticCodes.UndefinedTemporalArithmetic], Codes(source));

        var hit = Assert.Single(
            Diagnostics(source), d => d.Code == DiagnosticCodes.UndefinedTemporalArithmetic);

        Assert.Contains($"`{remedyNames}`", hit.Message, StringComparison.Ordinal);
        Assert.Equal(2, hit.Location.Line);

        foreach (var absent in remedyDoesNotName.Split(','))
        {
            Assert.False(hit.Message.Contains(absent, StringComparison.Ordinal),
                $"The remedy for `{body}` names '{absent}', which this program does not have "
                + $"and which is not the spelling that fixes it:\n  {hit.Message}");
        }
    }

    /// <summary>
    /// Negation. <c>-Date</c> reached the author as CS0023 over a
    /// <c>DateOnly</c>, a C# type and a C# code the source never spelled.
    /// </summary>
    [Theory]
    [InlineData("Date")]
    [InlineData("Time")]
    [InlineData("LocalDateTime")]
    public void NegatingACivilTimeValue_IsRefused(string type)
    {
        var source = $$"""
            module Test.CivilNegation
            pure Op(a: {{type}}): Boolean { let r = -a; return r == r; }
            """;

        Assert.Equal([DiagnosticCodes.UndefinedTemporalArithmetic], Codes(source));
        var hit = Assert.Single(
            Diagnostics(source), d => d.Code == DiagnosticCodes.UndefinedTemporalArithmetic);
        Assert.Contains($"`-{type}`", hit.Message, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // The silence corpus. A new non-overridable error gets NO evidence from the
    // existing corpus, which holds only code written before the rule.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Legal programs adjacent to each refusal above. Every one analyses clean
    /// AND emit-compiles, because a rule that over-fires here produces an error
    /// the author cannot suppress.
    /// <para>
    /// The rows are chosen to sit one step from a refused cell: the ordering
    /// beside the subtraction, the component arithmetic beside the value
    /// arithmetic, and the member call each remedy names.
    /// </para>
    /// </summary>
    public static TheoryData<string, string, string> SilenceRows()
    {
        var data = new TheoryData<string, string, string>();

        // Ordering over two values of one civil name. The cell next door to
        // `a - b`, and the one ADR-0029 puts Date and Time on the timeline for.
        foreach (var type in new[] { "Date", "Time", "LocalDateTime" })
        foreach (var op in new[] { "<", "<=", ">", ">=" })
            data.Add($"order-{type}{op}", $"a: {type}, b: {type}", $"a {op} b");

        // Equality is not this table's question at all: it lowers through one
        // generic equality for every type.
        foreach (var type in new[] { "Date", "Time", "LocalDateTime" })
        {
            data.Add($"equal-{type}", $"a: {type}, b: {type}", "a == b");
            data.Add($"unequal-{type}", $"a: {type}, b: {type}", "a != b");
        }

        // The spelling `Date - Date` is refused IN FAVOUR of: a day count.
        data.Add("daysUntil", "a: Date, b: Date", "a.daysUntil(b) >= 0");

        // And `Date + CalendarDuration` is refused IN FAVOUR of these. Each is
        // the spelling its own refusal names, so an over-fire on one would make
        // the advice unfollowable.
        data.Add("plusClamping-date", "a: Date, s: CalendarDuration",
            "a.plusClamping(s) >= a.plusClamping(s)");
        data.Add("plusClamping-datetime", "a: LocalDateTime, s: CalendarDuration",
            "a.plusClamping(s) >= a.plusClamping(s)");
        data.Add("calendarDurationUntil", "a: Date, b: Date",
            "a.calendarDurationUntil(b) == a.calendarDurationUntil(b)");
        data.Add("span-equality", "s: CalendarDuration, r: CalendarDuration", "s == r");
        data.Add("span-inequality", "s: CalendarDuration, r: CalendarDuration", "s != r");

        // A COMPONENT is an Integer, and Integer arithmetic is untouched. This
        // is the sharpest silence row: the operand is reached through a
        // temporal receiver, and a rule keyed on the receiver rather than on
        // the operand's own type would refuse it.
        data.Add("component-add", "a: Date, b: Date", "(a.Year + 1) > b.Year");
        data.Add("component-sub", "a: Time, b: Time", "(a.Hour - b.Hour) < 24");
        data.Add("component-mul", "a: Time", "(a.Minute * 60) >= 0");
        data.Add("component-daysInMonth", "a: Date", "(a.DaysInMonth - 1) > 0");

        // A member that RETURNS a civil name, then ordered. The result of
        // `StartOfMonth` is a `Date`, so this crosses the new operand type with
        // a feed that is not a parameter.
        data.Add("member-result-order", "a: Date, b: Date", "a.StartOfMonth <= b.EndOfMonth");
        data.Add("datetime-part-order", "a: LocalDateTime, b: LocalDateTime", "a.Date < b.Date");
        data.Add("datetime-time-order", "a: LocalDateTime, b: LocalDateTime", "a.Time >= b.Time");

        // The rows that were already defined, unchanged. Widening the operand
        // set must not move a row the language had.
        data.Add("instant-minus-instant", "a: Instant, b: Instant", "(a - b) == (a - b)");
        data.Add("instant-plus-duration", "a: Instant, d: Duration", "(a + d) == (a + d)");
        data.Add("duration-scale", "d: Duration, n: Integer", "(d * n) == (d * n)");
        data.Add("instant-order", "a: Instant, b: Instant", "a < b");
        data.Add("duration-order", "a: Duration, b: Duration", "a >= b");

        return data;
    }

    [Theory]
    [MemberData(nameof(SilenceRows))]
    public void TheSilenceCorpus(string id, string parameters, string body)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.CivilSilence

            pure Op({{parameters}}): Boolean
              verify "the shape of the signature, not its values" {
                ({{Samples(parameters)}}) == true
              }
            {
              return {{body}};
            }
            """)]);

        Assert.True(outcome.Render() == "clean",
            $"Silence row '{id}' — `{body}` over ({parameters}) — is '{outcome.Render()}' but "
            + "must stay legal. TRULIC2107 is not overridable, so an over-fire here is an error "
            + "the author cannot suppress.\n" + outcome.Detail);
    }

    /// <summary>
    /// Each remedy's named spelling, compiled and RUN. A remedy that named a
    /// form the language also refuses would send the author from one refusal to
    /// the next.
    /// </summary>
    [Theory]
    [InlineData("a: Date, b: Date", "a.daysUntil(b)", "Integer", "0")]
    [InlineData("a: Instant, b: Instant", "a - b", "Duration", "\"00:00:00\"")]
    [InlineData("a: Instant, d: Duration", "a + d", "Instant", "\"2026-05-19T12:00:00Z\"")]
    // The two members the calendar-span refusals name. `plus` rejects, so it
    // is run by `TheRejectingRemedy_Compiles` below rather than here.
    [InlineData("a: Date, s: CalendarDuration", "a.plusClamping(s)", "Date", "\"2026-02-20\"")]
    [InlineData("a: LocalDateTime, s: CalendarDuration", "a.plusClamping(s)", "LocalDateTime",
        "\"2026-02-20T12:00\"")]
    [InlineData("a: Date, b: Date", "a.calendarDurationUntil(b)", "CalendarDuration",
        "CalendarDuration.Days(0)")]
    public void EveryRemedyNamesASpellingThatCompiles(
        string parameters, string body, string resultType, string expected)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.CivilRemedyLands

            pure Op({{parameters}}): {{resultType}}
              verify "the remedy's own value" {
                ({{Samples(parameters)}}) == {{expected}}
              }
            {
              return {{body}};
            }
            """)]);

        Assert.True(outcome.Render() == "clean",
            $"The remedy spelling `{body}` does not compile: {outcome.Render()}\n{outcome.Detail}");
    }

    /// <summary>
    /// The other member every calendar-span refusal names. It REJECTS, so its
    /// spelling carries a <c>rejects</c> clause and a row producing the kind —
    /// which is what an author following the advice has to write, and therefore
    /// what has to compile.
    /// </summary>
    [Theory]
    [InlineData("Date", "\"2026-01-20\"", "\"2026-01-31\"", "\"2026-02-20\"")]
    [InlineData("LocalDateTime", "\"2026-01-20T12:00\"", "\"2026-01-31T12:00\"", "\"2026-02-20T12:00\"")]
    public void TheRejectingRemedy_Compiles(
        string label, string shifts, string missing, string shifted)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.CivilRejectingRemedy

            pure Op(a: {{label}}, s: CalendarDuration): {{label}}
              rejects CalendarShiftFault
              verify "the shift, and the day the shifted month does not have" {
                ({{shifts}}, CalendarDuration.Months(1)) == {{shifted}}
                ({{missing}}, CalendarDuration.Months(1))
                  rejects CalendarShiftFault.NoSuchDayInMonth
              }
            {
              return a.plus(s);
            }
            """)]);

        Assert.True(outcome.Render() == "clean",
            $"`{label}.plus(span)` does not compile: {outcome.Render()}\n{outcome.Detail}");
    }

    /// <summary>
    /// The refusal reaches a <c>verify … forall</c> row and an <c>example</c> value, not
    /// only a function body. <c>TemporalArithmeticAnalyzer</c> rides
    /// <c>ExpressionRootEnumerator</c> — every expression a module carries — and
    /// a rule that only reached executable code would leave the claim tiers
    /// computing with a value no rule governs.
    /// </summary>
    [Fact]
    public void TheRefusal_ReachesAProofRow()
    {
        Assert.Equal(
            [DiagnosticCodes.UndefinedTemporalArithmetic],
            Codes("""
                module Test.CivilProof
                pure Op(a: Time, b: Time): Boolean
                  verify "concrete" {
                    ("09:00:00", "10:00:00") == true
                  }
                  verify "the window is not defined" forall (t: Time) where (t - t) == (t - t) {
                    (t, t) == true
                  }
                { return a <= b; }
                """));
    }

    /// <summary>
    /// The differential twin for the tier this refusal MOVED. Three
    /// <c>ProofRowTypeTests</c> fixtures reached the SMT encoder's ordering and
    /// division guards by pairing a civil name with a number, and each relied on
    /// the analyzer declining every civil pair. TRULIC2107 now answers first, so
    /// those programs stop at analysis and never reach the proof
    /// tier at all.
    /// <para>
    /// Stated as an ANALYSIS refusal rather than as a verification outcome,
    /// because the point is that no verification outcome exists any more: the
    /// pipeline aborts on analysis errors before any verify phase runs.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("n: Integer, d: Date", "n < d")]
    [InlineData("n: Integer, t: Time", "n >= t")]
    [InlineData("n: Integer, dt: LocalDateTime", "dt < n")]
    public void ACivilOrderingAgainstANonTemporalName_IsRefusedBeforeTheProofTier(
        string parameters, string condition)
    {
        Assert.Equal(
            [DiagnosticCodes.UndefinedTemporalArithmetic],
            Codes($$"""
                module Test.CivilAcrossScales
                pure Echo({{parameters}}): Boolean { let r = {{condition}}; return r; }
                """));
    }

    // -------------------------------------------------------------------------

    /// <summary>The verify-row input tuple for a parameter list, so a fixture
    /// declares its row without each caller spelling one.</summary>
    private static string Samples(string parameters) =>
        string.Join(", ", parameters.Split(',').Select(p =>
            Sample(p.Trim().Split(':')[^1].Trim())));

    private static string Sample(string type) => type switch
    {
        "Boolean" => "true",
        "Integer" => "42",
        "Date" => "\"2026-01-20\"",
        "Time" => "\"12:00:00\"",
        "LocalDateTime" => "\"2026-01-20T12:00\"",
        "Instant" => "\"2026-01-20T12:00:00Z\"",
        "Duration" => "\"180.00:00:00\"",
        "CalendarDuration" => "CalendarDuration.Months(1)",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "No sample value"),
    };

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
