using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The encoder answers a member, a literal and a call without asking what type
/// the SITE declares (#827, #828, #836). One seam, three symptoms.
/// <para>
/// A projection read its declaring type off the receiver's Z3 SORT. #831 put
/// the four timeline names on <c>IntSort</c>, so a <c>Date</c> receiver's sort
/// became <c>Int</c> and its name stopped answering — every civil component
/// then fell through to an uninterpreted function with an unconstrained range,
/// and Z3 was free to answer <c>Field_Year(d) = 0</c> on a correct program.
/// </para>
/// <para>
/// The same missing question shows up at a literal, which carries no type of
/// its own, and at a call, whose declared RETURN was the one slot never
/// guarded.
/// </para>
/// </summary>
public class EncoderTypeContextTests : IDisposable
{
    // ------------------------------------------------------------------
    // #827 — a civil component is civil conversion, so it refuses.
    // ------------------------------------------------------------------

    /// <summary>
    /// The issue's own reproducer. The claim is TRUE — a <c>DateOnly</c> year
    /// runs 1..9999 — so the counter-example named a run the host cannot
    /// produce. <c>Failed</c> is the wrong state whatever the answer: the
    /// encoder did not find a defect, it has no model of the member.
    /// </summary>
    [Fact]
    public void AProofOverTheYearOfADate_IsRefusedRatherThanFalsified()
    {
        var run = Run("""
            module Test.YearOf

            pure YearOf(d: Date): Integer
              verify "year" {
                ("2026-01-01") == 2026
              }
              proof "a year is positive" forall (d: Date) {
                (d) >= 1
              }
            {
              return d.Year;
            }
            """);

        var result = Single(run, "a_year_is_positive");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains("`Year`", result.Message!, StringComparison.Ordinal);
        Assert.Contains("`Date`", result.Message!, StringComparison.Ordinal);
        Assert.Contains("civil conversion", result.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The SECOND receiver, so the fix is the mechanism and not the one member
    /// the issue happened to name. A <c>Time</c> counts ticks from midnight,
    /// and reading an hour off that count is the same conversion.
    /// </summary>
    [Fact]
    public void AProofOverTheHourOfATime_IsRefusedRatherThanFalsified()
    {
        var run = Run("""
            module Test.HourOf

            pure HourOf(t: Time): Integer
              verify "hour" {
                ("13:00") == 13
              }
              proof "an hour is non negative" forall (t: Time) {
                (t) >= 0
              }
            {
              return t.Hour;
            }
            """);

        var result = Single(run, "an_hour_is_non_negative");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains("`Hour`", result.Message!, StringComparison.Ordinal);
        Assert.Contains("`Time`", result.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The CROSSING the issue asks for, and the reason the refusal is keyed on
    /// the receiver rather than the member name. A module may declare its own
    /// <c>Year</c>, and that field is an ordinary integer: a refusal keyed on
    /// the name alone would refuse it, and a range axiom keyed the same way
    /// would hand it <c>1 &lt;= x &lt;= 9999</c>, which is unsound.
    /// </summary>
    [Fact]
    public void AUserFieldSharingAComponentName_KeepsItsOwnAnswer()
    {
        var run = Run(VintageModule + """

            pure YearOf(v: Vintage): Integer
              verify "year" {
                (Vintage.Nineteen) == 1990
              }
              proof "the declared year is itself" forall (v: Vintage) {
                (v) == v.Year
              }
            {
              return v.Year;
            }
            """);

        Assert.Equal(
            VerificationState.Verified, Single(run, "the_declared_year_is_itself").State);
    }

    /// <summary>
    /// The DIFFERENTIAL twin for the row above. <c>Verified</c> on a
    /// newly-typed obligation may mean "typed", not "proved", so the same
    /// fixture is narrowed to leave a real hole: nothing constrains a declared
    /// <c>Year: Integer</c> to be positive, and the encoder must still say so.
    /// <para>
    /// Without this row, a change that refused or vacuously discharged every
    /// user field would look like the fix above.
    /// </para>
    /// </summary>
    [Fact]
    public void AUserFieldSharingAComponentName_StillReportsItsCounterExample()
    {
        var run = Run(VintageModule + """

            pure YearOf(v: Vintage): Integer
              verify "year" {
                (Vintage.Nineteen) == 1990
              }
              proof "the declared year is positive" forall (v: Vintage) {
                (v) >= 1
              }
            {
              return v.Year;
            }
            """);

        Assert.Equal(
            VerificationState.Failed, Single(run, "the_declared_year_is_positive").State);
    }

    private const string VintageModule = """
        module Test.UserYear

        shape Vintage {
          Year: Integer

          example Nineteen {
            Year: 1990
          }
        }
        """;

    // ------------------------------------------------------------------
    // #828 — a time literal encodes to the whole number its unit gives.
    // ------------------------------------------------------------------

    /// <summary>
    /// The issue's own reproducer. A legal <c>where</c> clause over a duration
    /// literal failed the BUILD: no time literal encoded, so the clause
    /// reported <c>TRULIC3007</c>, which is an error.
    /// </summary>
    [Fact]
    public void AWhereClauseOverADurationLiteral_Discharges()
    {
        var run = Run("""
            module Test.Inactivity

            pure Stale(inactivity: Duration, limit: Duration): Boolean
              verify "stale" {
                ("PT2H", "PT1H") == true
              }
              proof "a window at or past the limit is stale" forall (inactivity: Duration, limit: Duration) where ((inactivity >= "PT0S") && (inactivity >= limit)) {
                (inactivity, limit) == true
              }
            {
              return inactivity >= limit;
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "a_window_at_or_past_the_limit_is_stale").State);
        Assert.DoesNotContain(
            run.Diagnostics, d => d.Code == DiagnosticCodes.ProofUndischarged);
    }

    /// <summary>
    /// The DIFFERENTIAL twin. The same fixture with the ordering premise
    /// dropped leaves a real hole — a window BELOW the limit is not stale — and
    /// the tier must report it. Without this row, an encoder that discharged
    /// every clause mentioning a literal would look like the fix above.
    /// </summary>
    [Fact]
    public void AWhereClauseMissingItsOrderingPremise_StillReportsTheCounterExample()
    {
        var run = Run("""
            module Test.InactivityHole

            pure Stale(inactivity: Duration, limit: Duration): Boolean
              verify "stale" {
                ("PT2H", "PT1H") == true
              }
              proof "a non negative window is stale" forall (inactivity: Duration, limit: Duration) where (inactivity >= "PT0S") {
                (inactivity, limit) == true
              }
            {
              return inactivity >= limit;
            }
            """);

        Assert.Equal(
            VerificationState.Failed,
            Single(run, "a_non_negative_window_is_stale").State);
    }

    /// <summary>
    /// THE SOUNDNESS LINE (#828). Every spelling of one value must encode to
    /// ONE number, and that number is the RUNTIME's reading of the text — not a
    /// second reading written here. A proof discharged against a different
    /// number than the rule computes is a tier that lies.
    /// <para>
    /// The expected side is built, never parsed, so the two sides cannot drift
    /// together: a constructor and a subtraction against a parse and a field.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("2026-01-01T00:00:00Z")]
    [InlineData("2026-01-01T00:00:00.0000000Z")]
    [InlineData("2026-01-01 00:00:00Z")]
    [InlineData("2026-01-01T00:00Z")]
    [InlineData("2026-01-01T02:00:00+02:00")]
    [InlineData("2025-12-31T21:00:00-03:00")]
    public void EverySpellingOfOneInstant_EncodesToOneNumber(string spelling)
    {
        var expected =
            (new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) - DateTimeOffset.UnixEpoch)
            .Ticks;

        Assert.Equal(expected, SmtTimeLiteral.WholeNumberFor("Instant", spelling));
    }

    /// <summary>
    /// The other three units, each against an independently BUILT value:
    /// a <c>Date</c> counts days from the epoch day, a <c>Time</c> ticks from
    /// midnight, and a <c>Duration</c> ticks. Both duration spellings the
    /// runtime accepts are crossed, because <c>TrulicDuration</c> reads two
    /// format sets and only one of them is ISO.
    /// </summary>
    [Theory]
    [InlineData("Date", "2026-01-01", 20454L)]
    [InlineData("Date", "1970-01-01", 0L)]
    [InlineData("Time", "00:00:00", 0L)]
    [InlineData("Time", "01:30:00", 54_000_000_000L)]
    [InlineData("Duration", "PT0S", 0L)]
    [InlineData("Duration", "PT1H30M", 54_000_000_000L)]
    [InlineData("Duration", "01:30:00", 54_000_000_000L)]
    public void EveryUnitEncodesToItsOwnCount(string baseType, string spelling, long expected)
    {
        Assert.Equal(expected, SmtTimeLiteral.WholeNumberFor(baseType, spelling));
    }

    /// <summary>
    /// The epoch rows are the ones a drifting origin moves, so they are built
    /// rather than written down: day zero is the epoch day, and tick zero is
    /// the epoch.
    /// </summary>
    [Fact]
    public void TheEpochSpellingsCountFromZero()
    {
        Assert.Equal(0L, SmtTimeLiteral.WholeNumberFor("Date", "1970-01-01"));
        Assert.Equal(0L, SmtTimeLiteral.WholeNumberFor("Instant", "1970-01-01T00:00:00Z"));
        Assert.Equal(
            new DateOnly(2026, 1, 1).DayNumber - new DateOnly(1970, 1, 1).DayNumber,
            SmtTimeLiteral.WholeNumberFor("Date", "2026-01-01"));
    }

    /// <summary>
    /// <c>DateTime</c> spells a literal and still answers no count, and that is
    /// #831 rather than an omission. The name is on the uninterpreted family:
    /// a tick count here would put it back on <c>Instant</c>'s tick line, which
    /// is the unsoundness #831 removed.
    /// </summary>
    [Theory]
    [InlineData("DateTime", "2026-01-01T00:00:00")]
    [InlineData("Uuid", "00000000-0000-0000-0000-000000000000")]
    [InlineData("String", "hello")]
    [InlineData("Integer", "5")]
    public void ANameOffTheIntSort_SpellsNoCount(string baseType, string spelling)
    {
        Assert.Null(SmtTimeLiteral.WholeNumberFor(baseType, spelling));
    }

    /// <summary>
    /// The second half of #828: an encoder GAP is a refusal, which is a
    /// warning, not an undischarged proof, which is an error that fails the
    /// build on a correct program. The state is asserted, and so is the
    /// diagnostic code — the two are the same claim from either side.
    /// </summary>
    [Fact]
    public void AnUnencodableLiteral_IsRefusedAndNotUndischarged()
    {
        var run = Run("""
            module Test.Naming

            pure Named(name: String): Boolean
              verify "named" {
                ("ada") == true
              }
              proof "a name is itself" forall (name: String) {
                (name) == (name == "ada")
              }
            {
              return name == "ada";
            }
            """);

        var result = Single(run, "a_name_is_itself");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.DoesNotContain(
            run.Diagnostics, d => d.Code == DiagnosticCodes.ProofUndischarged);
    }

    // ------------------------------------------------------------------
    // #836 — the callee RETURN is a slot, and it was never guarded.
    // ------------------------------------------------------------------

    /// <summary>
    /// A callee whose body carries no type the encoder can read, declared to
    /// return a timeline type. <c>EncodeCall</c> handed the caller the BODY's
    /// term and never consulted <c>callee.ReturnType</c>, so the caller
    /// computed with an untyped whole number where a <c>Date</c> was declared —
    /// and the proof reported a counter-example (<c>Field_Date = -1</c>) that no
    /// run can produce.
    /// <para>
    /// Both guards close this fixture, and the projection speaks first: the
    /// civil component refuses inside the callee before the return is reached.
    /// The return guard's own bite was measured once by hand, by disabling the
    /// civil arm and re-running this fixture — see the pull request body. CI
    /// re-checks the OUTCOME here, not which of the two guards names it.
    /// </para>
    /// </summary>
    [Fact]
    public void ACalleeReturningATimelineTypeFromACivilProjection_IsRefused()
    {
        var run = Run("""
            module Test.DayOf

            pure DayOf(dt: DateTime): Date
              verify "day" {
                ("2026-01-01T13:00:00") == "2026-01-01"
              }
            {
              return dt.Date;
            }

            pure NotBefore(dt: DateTime, d: Date): Boolean
              verify "not before" {
                ("2026-01-01T13:00:00", "2026-01-01") == true
              }
              proof "a projected day is at or above the date" forall (dt: DateTime, d: Date) {
                (dt, d) == true
              }
            {
              return DayOf(dt) >= d;
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "a_projected_day_is_at_or_above_the_date").State);
    }


    // ------------------------------------------------------------------
    // #828 — the encoder's accepted set is the LANGUAGE's accepted set.
    // ------------------------------------------------------------------

    /// <summary>
    /// The instant parse is the runtime's, and the runtime's is LENIENT. Its
    /// styles carry <c>AssumeUniversal</c>, so <c>DateTimeOffset.Parse</c>
    /// answers a number for text that states no zone — inventing the
    /// <c>00:00</c> and the <c>Z</c> the author never wrote. At every EMITTED
    /// position that is safe because analysis refused the literal first
    /// (TRULIC2105); a proof row is not an emitted position and no walk covers
    /// it, so the accepted-format table is asked here too.
    /// <para>
    /// One side comes from <see cref="HostInstantFormats"/>, the owner of the
    /// accepted set. The other comes from the encoder. A text the owner refuses
    /// must reach no count.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("2026-06-11")]
    [InlineData("2026-06-11T09:30")]
    [InlineData("2026-06-11 09:30:00")]
    [InlineData("2026-06-11T09:30:00.1234567")]
    public void AnInstantTextTheLanguageRefuses_ReachesNoCount(string text)
    {
        Assert.NotEqual(HostInstantFormats.Verdict.Zoned, HostInstantFormats.Classify(text));
        Assert.Null(SmtTimeLiteral.WholeNumberFor("Instant", text));
    }

    /// <summary>
    /// The same claim at the pipeline. A proof row's tuple input is typed by
    /// its parameter slot and gated by no analyzer walk, so before this the
    /// bare date encoded as the midnight <c>AssumeUniversal</c> invents and the
    /// proof reported <c>Verified</c> over an instant TRULIC2105 refuses at
    /// every other position in the language.
    /// <para>
    /// The two twins are the differential. A fix that refused every instant
    /// literal would satisfy the first row and break both of these: one still
    /// discharges, and one still reports its own counter-example.
    /// </para>
    /// </summary>
    [Fact]
    public void AProofRowInputTheLanguageRefuses_IsRefusedRatherThanDischarged()
    {
        var run = Run("""
            module Test.InventedInstant

            pure NotAfter(a: Instant, b: Instant): Boolean
              verify "the same moment" {
                ("2026-06-11T00:00:00Z", "2026-06-11T00:00:00Z") == true
              }
              proof "a bare date is at or before a later instant" forall (b: Instant) where (b >= "2026-06-11T00:00:00Z") {
                ("2026-06-11", b) == true
              }
              proof "midnight is at or before a later instant" forall (b: Instant) where (b >= "2026-06-11T00:00:00Z") {
                ("2026-06-11T00:00:00Z", b) == true
              }
              proof "any instant is at or before any other" forall (b: Instant) {
                ("2026-06-11T00:00:00Z", b) == true
              }
            {
              return a <= b;
            }
            """);

        var refused = Single(run, "a_bare_date_is_at_or_before");
        Assert.Equal(VerificationState.Refused, refused.State);
        Assert.Contains("2026-06-11", refused.Message!, StringComparison.Ordinal);
        Assert.Contains("`Instant`", refused.Message!, StringComparison.Ordinal);

        Assert.Equal(
            VerificationState.Verified, Single(run, "midnight_is_at_or_before").State);
        Assert.Equal(
            VerificationState.Failed, Single(run, "any_instant_is_at_or_before").State);
    }

    // ------------------------------------------------------------------
    // #836 — a RETURN is a slot on both sides of the call.
    // ------------------------------------------------------------------

    /// <summary>
    /// A callee's own return literal is typed by the callee's DECLARED return.
    /// <c>EncodeFunctionBody</c> took no expected type, so <c>"PT0S"</c> in
    /// <c>pure Zero(): Duration</c> reached the literal arm with nothing
    /// declaring its unit and refused — the same literal the row slot and the
    /// argument slot both encode.
    /// </summary>
    [Fact]
    public void ACalleesOwnReturnLiteral_TakesItsUnitFromTheDeclaredReturn()
    {
        var run = Run("""
            module Test.CalleeReturn

            pure Zero(): Duration
              verify "the zero window" { () == "PT0S" }
            {
              return "PT0S";
            }

            pure NonNegative(w: Duration): Boolean
              verify "non negative" { ("PT1H") == true }
              proof "a window at or above the zero window is non negative" forall (w: Duration) where (w >= Zero()) {
                (w) == true
              }
              proof "any window is non negative" forall (w: Duration) {
                (w) == true
              }
            {
              return w >= "PT0S";
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "a_window_at_or_above_the_zero_window").State);
        // The differential twin: drop the premise and the hole is real again.
        Assert.Equal(VerificationState.Failed, Single(run, "any_window_is_non_negative").State);
    }

    /// <summary>
    /// The same seam one level up. A row's left side is the proved function's
    /// OWN body, and its return literal is typed by that function's declared
    /// return — the second call site of the same missing argument.
    /// </summary>
    [Fact]
    public void AFunctionsOwnReturnLiteral_TakesItsUnitFromTheDeclaredReturn()
    {
        var run = Run("""
            module Test.OwnReturn

            pure Zero(w: Duration): Duration
              verify "the zero window" { ("PT1H") == "PT0S" }
              proof "the zero window is the zero window" forall (w: Duration) {
                (w) == "PT0S"
              }
              proof "the zero window is an hour" forall (w: Duration) {
                (w) == "PT1H"
              }
            {
              return "PT0S";
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "the_zero_window_is_the_zero_window").State);
        // The differential twin: the same term against a different count.
        Assert.Equal(
            VerificationState.Failed, Single(run, "the_zero_window_is_an_hour").State);
    }

    /// <summary>
    /// The slot-mismatch guard takes one AST-level exception — a literal
    /// SPELLED at the slot's declared type, which a Z3 numeral's tag cannot
    /// answer for because it is hash-consed with every other integer of that
    /// value. The exception must not widen: a value written at a DIFFERENT
    /// timeline name still refuses, whether it arrives as a binding or as a
    /// literal.
    /// </summary>
    [Fact]
    public void AWrittenTypeThatIsNotTheSlots_StillRefuses()
    {
        var run = Run("""
            module Test.SlotWidening

            pure NotBelow(w: Duration, floor: Duration): Boolean
              verify "not below" { ("PT1H", "PT0S") == true }
              proof "an instant binding fills no window slot" forall (i: Instant, f: Duration) {
                (i, f) == true
              }
              proof "an instant literal fills no window slot" forall (f: Duration) {
                ("2026-06-11T00:00:00Z", f) == true
              }
              proof "a window literal fills a window slot" forall (f: Duration) where (f <= "PT1H") {
                ("PT1H", f) == true
              }
            {
              return w >= floor;
            }
            """);

        Assert.Equal(
            VerificationState.Refused, Single(run, "an_instant_binding_fills").State);
        Assert.Equal(
            VerificationState.Refused, Single(run, "an_instant_literal_fills").State);
        // The twin the exception exists for.
        Assert.Equal(
            VerificationState.Verified, Single(run, "a_window_literal_fills").State);
    }

    // ------------------------------------------------------------------
    // #836 — the ROUTE axis, derived rather than hand-listed.
    // ------------------------------------------------------------------

    /// <summary>
    /// Every route a declared type reaches a time literal by, crossed with
    /// every unit the Int sort carries a count for. #836's own third work item
    /// asks for this: the fix turns on WHICH position declares the type, so
    /// that position is an axis, and a fourth hand-written case measures only
    /// the case it was written for.
    /// <para>
    /// CLEAN is the default — every cell is a legal program whose claim is
    /// true, so a route that silently refuses fails here rather than being
    /// absorbed. Two cells of the full cross are dropped and named rather than
    /// truncated silently: an <c>if</c>-expression branch and a comparison
    /// between two literals are not target-typed positions for a string literal
    /// at all, so no legal program puts one there (measured: both reach Roslyn
    /// as a <c>string</c>, TRULIC0001).
    /// </para>
    /// <para>
    /// PR #852 builds a grid over the same route axis at the analysis tier. It
    /// does not cross the proof tier, so it does not cover these cells.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(RouteAndUnit))]
    public void EveryRouteToADeclaredType_EncodesTheLiteralAtEveryUnit(string route, string unit)
    {
        var (low, high) = Bounds[unit];
        var run = Run(
            RouteFixture(route)
                .Replace("{U}", unit, StringComparison.Ordinal)
                .Replace("{L}", low, StringComparison.Ordinal)
                .Replace("{H}", high, StringComparison.Ordinal));

        Assert.Equal(VerificationState.Verified, Single(run, "the_literal_discharges").State);
    }

    public static TheoryData<string, string> RouteAndUnit()
    {
        var data = new TheoryData<string, string>();
        foreach (var route in Routes.Keys)
            foreach (var unit in Bounds.Keys)
                data.Add(route, unit);
        return data;
    }

    /// <summary>Two ordered values per unit, so every cell's claim is true.</summary>
    private static readonly Dictionary<string, (string Low, string High)> Bounds =
        new(StringComparer.Ordinal)
        {
            ["Instant"] = ("2026-06-11T00:00:00Z", "2026-06-11T01:00:00Z"),
            ["Date"] = ("2026-06-11", "2026-06-12"),
            ["Time"] = ("09:30:00", "10:30:00"),
            ["Duration"] = ("PT1H", "PT2H"),
        };

    private static string RouteFixture(string route) => Routes[route];

    private static readonly Dictionary<string, string> Routes = new(StringComparer.Ordinal)
    {
        // The row's tuple input, typed by the parameter slot.
        ["row input"] = """
            module Test.Route

            pure AtLeast(a: {U}, b: {U}): Boolean
              verify "at least" { ("{H}", "{L}") == true }
              proof "the literal discharges" forall (b: {U}) where (b <= "{L}") {
                ("{H}", b) == true
              }
            {
              return a >= b;
            }
            """,
        // The row's expected value, typed by the function's declared return.
        ["row expectation"] = """
            module Test.Route

            pure Echo(a: {U}): {U}
              verify "echo" { ("{H}") == "{H}" }
              proof "the literal discharges" forall (a: {U}) where (a == "{H}") {
                (a) == "{H}"
              }
            {
              return a;
            }
            """,
        // A comparison operand, typed by its sibling.
        ["comparison operand"] = """
            module Test.Route

            pure NotBelow(a: {U}): Boolean
              verify "not below" { ("{H}") == true }
              proof "the literal discharges" forall (a: {U}) where (a >= "{H}") {
                (a) == true
              }
            {
              return a >= "{L}";
            }
            """,
        // An inlined callee's argument, typed by the callee's parameter.
        ["callee argument"] = """
            module Test.Route

            pure AtLeast(a: {U}, b: {U}): Boolean
              verify "at least" { ("{H}", "{L}") == true }
            {
              return a >= b;
            }

            pure NotBelow(a: {U}): Boolean
              verify "not below" { ("{H}") == true }
              proof "the literal discharges" forall (a: {U}) where (a >= "{H}") {
                (a) == true
              }
            {
              return AtLeast(a, "{L}");
            }
            """,
        // An inlined callee's own return, typed by the callee's declared return.
        ["callee return"] = """
            module Test.Route

            pure Anchor(): {U}
              verify "anchor" { () == "{L}" }
            {
              return "{L}";
            }

            pure NotBelow(a: {U}): Boolean
              verify "not below" { ("{H}") == true }
              proof "the literal discharges" forall (a: {U}) where (a >= "{H}") {
                (a) == true
              }
            {
              return a >= Anchor();
            }
            """,
        // The proved function's OWN body return, typed by its declared return.
        ["own return"] = """
            module Test.Route

            pure Anchor(a: {U}): {U}
              verify "anchor" { ("{H}") == "{L}" }
              proof "the literal discharges" forall (a: {U}) {
                (a) == "{L}"
              }
            {
              return "{L}";
            }
            """,
    };

    // ------------------------------------------------------------------

    private readonly List<string> _dirs = new();

    /// <summary>
    /// Run the whole pipeline, and assert the fixture is ANALYSIS-CLEAN first.
    /// Production aborts on an analysis error before any verify phase runs, so
    /// a fixture that never reaches the encoder would pass every assertion
    /// below by producing no result at all.
    /// </summary>
    private VerifyRun Run(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-typectx-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "module.trulic"), source);
        var run = VerifyRunner.Run(dir);

        var errors = run.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.ProofUndischarged)
            .ToList();
        Assert.True(
            errors.Count == 0,
            "fixture is not analysis-clean:\n"
            + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));
        return run;
    }

    private static VerificationResult Single(VerifyRun run, string entryFragment)
    {
        var matches = run.Results
            .Where(r => r.EntryName.Contains(entryFragment, StringComparison.Ordinal))
            .ToList();
        Assert.True(matches.Count == 1,
            $"expected one result whose name carries '{entryFragment}':\n"
            + string.Join("\n", run.Results.Select(r => $"  {r.EntryName} = {r.State} ({r.Message})")));
        return matches[0];
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        GC.SuppressFinalize(this);
    }
}
