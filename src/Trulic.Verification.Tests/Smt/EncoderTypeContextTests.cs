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
              verify "a year is positive" forall (d: Date) {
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
              verify "an hour is non negative" forall (t: Time) {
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
              verify "the declared year is itself" forall (v: Vintage) {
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
              verify "the declared year is positive" forall (v: Vintage) {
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
              verify "a window at or past the limit is stale" forall (inactivity: Duration, limit: Duration) where ((inactivity >= "PT0S") && (inactivity >= limit)) {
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
              verify "a non negative window is stale" forall (inactivity: Duration, limit: Duration) where (inactivity >= "PT0S") {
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
    /// The other three units, each against a HAND-WRITTEN count: a <c>Date</c>
    /// counts days from the epoch day, a <c>Time</c> ticks from midnight, and a
    /// <c>Duration</c> ticks. The constant is the independent side precisely
    /// because it is written here rather than read back from the encoder, but it
    /// is not a second reading of the text. What ties every unit's count to the
    /// runtime's own parse is
    /// <see cref="TimeLiteralParseAgreementTests"/>, which compiles and RUNS the
    /// emitted literal; this theory pins the same units against a number a
    /// reader can check by hand. Both duration spellings the runtime accepts are
    /// crossed, because <c>TrulicDuration</c> reads two format sets and only one
    /// of them is ISO.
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
    /// <c>LocalDateTime</c> spells a literal and still answers no count, and that is
    /// #831 rather than an omission. The name is on the uninterpreted family:
    /// a tick count here would put it back on <c>Instant</c>'s tick line, which
    /// is the unsoundness #831 removed.
    /// </summary>
    [Theory]
    [InlineData("LocalDateTime", "2026-01-01T00:00:00")]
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
              verify "a name is itself" forall (name: String) {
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

            pure DayOf(dt: LocalDateTime): Date
              verify "day" {
                ("2026-01-01T13:00:00") == "2026-01-01"
              }
            {
              return dt.Date;
            }

            pure NotBefore(dt: LocalDateTime, d: Date): Boolean
              verify "not before" {
                ("2026-01-01T13:00:00", "2026-01-01") == true
              }
              verify "a projected day is at or above the date" forall (dt: LocalDateTime, d: Date) {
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
    /// (TRULIC2105); a forall row is not an emitted position and no walk covers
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
    /// The same claim at the pipeline, one tier EARLIER. A forall row's tuple
    /// input typed by its parameter slot alone, gated by no analyzer walk,
    /// encodes a bare date as the midnight <c>AssumeUniversal</c> invents and
    /// reports <c>Verified</c> over an instant TRULIC2105 refuses at every
    /// other position in the language. The analyzer owns the site, so the
    /// module does not reach the proof tier at all and the whole run is
    /// aborted.
    /// <para>
    /// Asserted as the diagnostic AND an empty result set, because the claim is
    /// that no verification outcome exists any more. The encoder's own guard
    /// keeps its coverage without a pipeline route:
    /// <see cref="AnInstantTextTheLanguageRefuses_ReachesNoCount"/> asks
    /// <c>SmtTimeLiteral</c> directly, which is where the refusal lives.
    /// </para>
    /// </summary>
    [Fact]
    public void AProofRowInputTheLanguageRefuses_StopsAtAnalysis()
    {
        var run = RunUnchecked("""
            module Test.InventedInstant

            pure NotAfter(a: Instant, b: Instant): Boolean
              verify "the same moment" {
                ("2026-06-11T00:00:00Z", "2026-06-11T00:00:00Z") == true
              }
              verify "a bare date is at or before a later instant" forall (b: Instant) where (b >= "2026-06-11T00:00:00Z") {
                ("2026-06-11", b) == true
              }
            {
              return a <= b;
            }
            """);

        var hit = Assert.Single(
            run.Diagnostics,
            d => d.Code == DiagnosticCodes.InstantLiteralWithoutOffset);
        Assert.Contains("2026-06-11", hit.Message, StringComparison.Ordinal);
        Assert.Contains("`Instant`", hit.Message, StringComparison.Ordinal);
        Assert.Empty(run.Results);
    }

    /// <summary>
    /// The differential twin for the row above, and it is what stops "refuse
    /// every instant literal" from looking like a fix. The same shape with a
    /// text the language ACCEPTS still reaches the proof tier: one row
    /// discharges and one reports its own counter-example.
    /// </summary>
    [Fact]
    public void TheSameShapeWithAnAcceptedText_StillReachesTheProofTier()
    {
        var run = Run("""
            module Test.AcceptedInstant

            pure NotAfter(a: Instant, b: Instant): Boolean
              verify "the same moment" {
                ("2026-06-11T00:00:00Z", "2026-06-11T00:00:00Z") == true
              }
              verify "midnight is at or before a later instant" forall (b: Instant) where (b >= "2026-06-11T00:00:00Z") {
                ("2026-06-11T00:00:00Z", b) == true
              }
              verify "any instant is at or before any other" forall (b: Instant) {
                ("2026-06-11T00:00:00Z", b) == true
              }
            {
              return a <= b;
            }
            """);

        Assert.Equal(
            VerificationState.Verified, Single(run, "midnight_is_at_or_before").State);
        Assert.Equal(
            VerificationState.Failed, Single(run, "any_instant_is_at_or_before").State);
    }

    // ------------------------------------------------------------------
    // The literal became encodable, so it now reaches a slot where its type
    // is lost. `EncodeBinary` asked the operands' TERM TAGS which timeline the
    // result lives on, and a time literal carries no tag — so the overflow
    // obligation fell back to the operand width and an `Instant` shift that
    // throws reported `Verified`.
    // ------------------------------------------------------------------

    /// <summary>
    /// The executed row and the proof over the same domain, in one module. The
    /// row THROWS — a `DateTimeOffset` cannot hold epoch plus four million days
    /// — and the proof quantifies the same shift over every non-negative
    /// window, so `Verified` is a claim the row on the line above falsifies.
    /// <para>
    /// The third row is the differential twin. It bounds the window, so the sum
    /// is representable and the claim still discharges: the fix hands the slot's
    /// DECLARED type to the timeline rule, it does not refuse the shape.
    /// </para>
    /// </summary>
    [Fact]
    public void AnInstantRowInputShiftedOverAnUnboundedWindow_IsNotVerified()
    {
        var run = Run("""
            module Test.ShiftRow

            pure Shift(e: Instant, d: Duration): Instant
              verify "a huge window" {
                ("1970-01-01T00:00:00Z", "4000000.00:00:00") == "1970-01-01T00:00:00Z"
              }
              verify "the shift is at or after the base" forall (d: Duration) where (d >= "PT0S") {
                ("1970-01-01T00:00:00Z", d) >= "1970-01-01T00:00:00Z"
              }
              verify "a bounded shift is at or after the base" forall (d: Duration) where (d >= "PT0S" && d <= "PT1H") {
                ("1970-01-01T00:00:00Z", d) >= "1970-01-01T00:00:00Z"
              }
            {
              return e + d;
            }
            """);

        // The row is executed, and it throws.
        Assert.Equal(VerificationState.Unverified, Single(run, "a_huge_window").State);

        // So the proof over that same domain must not claim the shift is safe.
        var unbounded = Single(run, "the_shift_is_at_or_after");
        Assert.NotEqual(VerificationState.Verified, unbounded.State);
        Assert.Equal(VerificationState.Refused, unbounded.State);

        // The twin, bounded: still discharges.
        Assert.Equal(
            VerificationState.Verified,
            Single(run, "a_bounded_shift_is_at_or_after").State);
    }

    /// <summary>
    /// The second route to the same lost tag: a callee whose declared
    /// <c>Instant</c> return is a bare literal. The call is not required — the
    /// row above reaches it with no call at all — but the return slot loses the
    /// tag for the same reason, a numeral cannot carry one.
    /// </summary>
    [Fact]
    public void ACalleeReturningAnInstantLiteral_ShiftedOverAnUnboundedWindow_IsNotVerified()
    {
        var run = Run("""
            module Test.ShiftCallee

            pure Epoch(): Instant
              verify "the epoch" { () == "1970-01-01T00:00:00Z" }
            {
              return "1970-01-01T00:00:00Z";
            }

            pure Shift(d: Duration): Instant
              verify "a huge window" { ("4000000.00:00:00") == "1970-01-01T00:00:00Z" }
              verify "the shift is at or after the epoch" forall (d: Duration) where (d >= "PT0S") {
                (d) >= "1970-01-01T00:00:00Z"
              }
              verify "a bounded shift is at or after the epoch" forall (d: Duration) where (d >= "PT0S" && d <= "PT1H") {
                (d) >= "1970-01-01T00:00:00Z"
              }
            {
              return Epoch() + d;
            }
            """);

        Assert.Equal(VerificationState.Unverified, Single(run, "a_huge_window").State);

        var unbounded = Single(run, "the_shift_is_at_or_after");
        Assert.NotEqual(VerificationState.Verified, unbounded.State);
        Assert.Equal(VerificationState.Refused, unbounded.State);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "a_bounded_shift_is_at_or_after").State);
    }

    /// <summary>
    /// <c>ProjectionRefusal</c> asks the DECLARED member before the name-keyed
    /// table, so a module's own field wins over a member the encoder refuses by
    /// name. Every name in that table lands on one of two answers, and this
    /// measures which rather than assuming: the parser refuses it as a field
    /// name, so the crossing is inexpressible; or the field is legal and the
    /// declared member wins.
    /// <para>
    /// The axis is DERIVED from the encoder's own table. It was hand-listed,
    /// and <c>in</c> joined the table at #795 with nothing here crossing it —
    /// which is the failure mode an enumerated axis has (AGENTS.md).
    /// </para>
    /// </summary>
    public static TheoryData<string> NameKeyedRefusals()
    {
        var data = new TheoryData<string>();
        foreach (var member in SmtExprEncoder.NameKeyedRefusals.Keys) data.Add(member);
        return data;
    }

    [Theory]
    [MemberData(nameof(NameKeyedRefusals))]
    public void AMemberTheNameKeyedTableRefuses_IsNoLegalFieldName_OrLosesToTheDeclaredField(
        string member)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-typectx-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "module.trulic"), $$"""
            module Test.Decl

            shape Bag {
              {{member}}: Integer

              example Only {
                {{member}}: 1
              }
            }

            pure Read(b: Bag): Integer
              verify "the declared field reads" {
                (Bag.Only) == 1
              }
              verify "the declared field is itself" forall (b: Bag) {
                (b) == b.{{member}}
              }
            {
              return b.{{member}};
            }
            """);

        var run = VerifyRunner.Run(dir);
        var parseErrors = run.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code == DiagnosticCodes.UnexpectedToken)
            .ToList();

        if (parseErrors.Count > 0)
        {
            Assert.Contains(parseErrors, d => d.Message.Contains(member, StringComparison.Ordinal));
            return;
        }

        // A legal field name, so the crossing IS expressible and the ordering
        // is pinned rather than deferred: the declared field answers, and the
        // name-keyed refusal does not reach it.
        Assert.Equal(
            VerificationState.Verified, Single(run, "the_declared_field_is_itself").State);
    }

    /// <summary>
    /// The axis above is not vacuous, and it reaches the two members whose
    /// refusal this tier added. A derivation that returned nothing would make
    /// every row above pass with no rows at all.
    /// </summary>
    [Fact]
    public void TheNameKeyedAxis_ReachesTheCalendarMembers()
    {
        Assert.Contains("plus", SmtExprEncoder.NameKeyedRefusals.Keys);
        Assert.Contains("plusClamping", SmtExprEncoder.NameKeyedRefusals.Keys);
        Assert.Contains("calendarDurationUntil", SmtExprEncoder.NameKeyedRefusals.Keys);
        Assert.Contains("in", SmtExprEncoder.NameKeyedRefusals.Keys);
    }

    // ------------------------------------------------------------------
    // A local binding's declared type, retained with the binding.
    // ------------------------------------------------------------------

    /// <summary>
    /// The literal is read back through the BINDING, and the position it is read
    /// in declares nothing useful: <c>expectedBaseType</c> at that operand is
    /// the enclosing <c>&amp;&amp;</c>'s result type, so a route that falls back
    /// to the position names `Boolean` — a type no time literal spells, and a
    /// message that tells the author nothing about their `Duration`. The
    /// binding's own declared type is the answer, and it reaches the operand on
    /// the term rather than through the position.
    /// <para>
    /// The annotation is not optional here. <c>let z = "PT0S"</c> binds a
    /// `String`, and `Duration >= String` is TRULIC2107 — so this route exists
    /// only in its annotated form.
    /// </para>
    /// <para>
    /// The second row is the differential: <c>Verified</c> alone would read the
    /// same whether the obligation was PROVED or merely typed, so the same
    /// fixture drops the premise and must report <c>Failed</c>. The falsifying
    /// conjunct is <c>w &gt;= z</c>, which is the binding itself.
    /// </para>
    /// </summary>
    [Fact]
    public void AnAnnotatedLetReadUnderAConjunction_TakesItsUnitFromTheBinding()
    {
        var run = Run("""
            module Test.LetConjunction

            pure NotBelow(w: Duration): Boolean
              verify "an hour is at or above zero" { ("PT1H") == true }
              verify "the literal discharges" forall (w: Duration) where (w >= "PT0S") {
                (w) == true
              }
              verify "an unguarded window discharges nothing" forall (w: Duration) {
                (w) == true
              }
            {
              let z: Duration = "PT0S";
              return (w >= z) && (z >= "PT0S");
            }
            """);

        Assert.Equal(VerificationState.Verified, Single(run, "an_hour_is_at_or_above_zero").State);
        Assert.Equal(VerificationState.Verified, Single(run, "the_literal_discharges").State);
        // The differential twin: drop the premise and the hole is real again.
        Assert.Equal(
            VerificationState.Failed, Single(run, "an_unguarded_window").State);
    }

    /// <summary>
    /// The same binding one call out: the callee's result IS the `let`, so the
    /// value the caller reads carries whatever the binding gave it.
    /// <para>
    /// The second row is the differential, and it keeps <c>Zero()</c> in the
    /// premise rather than dropping it — a row that stopped mentioning the
    /// callee would go red for reasons this test is not about. It also catches
    /// the vacuous case: a premise no model can satisfy discharges BOTH rows,
    /// and only the one that must report <c>Failed</c> says so.
    /// </para>
    /// </summary>
    [Fact]
    public void ACalleeReturningAnAnnotatedLet_TakesItsUnitFromTheBinding()
    {
        var run = Run("""
            module Test.LetCallee

            pure Zero(): Duration
              verify "zero" { () == "PT0S" }
            {
              let z: Duration = "PT0S";
              return z;
            }

            pure NotBelow(w: Duration): Boolean
              verify "an hour is at or above zero" { ("PT1H") == true }
              verify "the literal discharges" forall (w: Duration) where (w >= Zero()) {
                (w) == true
              }
              verify "a window below the zero window discharges nothing" forall (w: Duration) where (w <= Zero()) {
                (w) == true
              }
            {
              return w >= "PT0S";
            }
            """);

        Assert.Equal(VerificationState.Verified, Single(run, "Zero_zero").State);
        Assert.Equal(VerificationState.Verified, Single(run, "the_literal_discharges").State);
        // The differential twin: the premise still reads `Zero()`, so a callee
        // whose binding never reached the term takes this row with it.
        Assert.Equal(
            VerificationState.Failed, Single(run, "a_window_below_the_zero_window").State);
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
              verify "a window at or above the zero window is non negative" forall (w: Duration) where (w >= Zero()) {
                (w) == true
              }
              verify "any window is non negative" forall (w: Duration) {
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
              verify "the zero window is the zero window" forall (w: Duration) {
                (w) == "PT0S"
              }
              verify "the zero window is an hour" forall (w: Duration) {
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
    /// timeline name still refuses.
    /// <para>
    /// Both arms stop at ANALYSIS, one tier earlier, and each for its own
    /// reason: the row-input walk covers <c>verify … forall</c> rows, so a TEXT naming
    /// no value of its slot is refused there, and #835's slot rule refuses a
    /// BINDING whose type the slot does not take. The encoder's guard
    /// is kept measured through the route that has no analyzer in it —
    /// <c>SmtEquivalenceProver</c> — which is what
    /// <see cref="AnInstantBindingInAWindowSlot_IsRefusedAtBothTiers"/> takes.
    /// </para>
    /// </summary>
    [Fact]
    public void AWrittenTypeThatIsNotTheSlots_StillRefuses()
    {
        var run = Run("""
            module Test.SlotWidening

            pure NotBelow(w: Duration, floor: Duration): Boolean
              verify "not below" { ("PT1H", "PT0S") == true }
              verify "a window literal fills a window slot" forall (f: Duration) where (f <= "PT1H") {
                ("PT1H", f) == true
              }
            {
              return w >= floor;
            }
            """);

        // The twin the AST-level exception exists for: a literal SPELLED at the
        // slot's own type still discharges, so the guard is not "refuse every
        // literal".
        Assert.Equal(
            VerificationState.Verified, Single(run, "a_window_literal_fills").State);
    }

    /// <summary>
    /// The binding arm, at both tiers. #835 refuses an <c>Instant</c> binding
    /// in a <c>Duration</c> slot at analysis; the encoder refuses the same row
    /// on the route that never runs an analyzer, and dropping either would
    /// leave one of the two open.
    /// </summary>
    [Fact]
    public void AnInstantBindingInAWindowSlot_IsRefusedAtBothTiers()
    {
        const string source = """
            module Test.SlotWideningBinding

            pure NotBelow(w: Duration, floor: Duration): Boolean
              verify "not below" { ("PT1H", "PT0S") == true }
              verify "an instant binding fills no window slot" forall (i: Instant, f: Duration) {
                (i, f) == true
              }
            {
              return w >= floor;
            }
            """;

        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(source);
        Assert.Contains(
            Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.ScalarSlotTypeMismatch);

        var fn = module.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>()
            .Single(f => f.ForallBlocks.Count > 0);
        Assert.Equal(
            ProofDischargeEngine.Outcome.Refused,
            ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module).Outcome);
    }

    /// <summary>
    /// The literal arm of the row above, one tier earlier. An <c>Instant</c>
    /// text in a <c>Duration</c> slot names no window, and the row-input walk
    /// reads a <c>verify … forall</c> row's tuple — so the module is refused at
    /// analysis and no obligation is built. The encoder's own guard for this
    /// shape keeps its coverage through the binding arm above.
    /// </summary>
    [Fact]
    public void AnInstantLiteralInAWindowSlot_StopsAtAnalysis()
    {
        var run = RunUnchecked("""
            module Test.SlotWideningLiteral

            pure NotBelow(w: Duration, floor: Duration): Boolean
              verify "not below" { ("PT1H", "PT0S") == true }
              verify "an instant literal fills no window slot" forall (f: Duration) {
                ("2026-06-11T00:00:00Z", f) == true
              }
            {
              return w >= floor;
            }
            """);

        Assert.Contains(
            run.Diagnostics, d => d.Code == DiagnosticCodes.DurationLiteralNotADuration);
        Assert.Empty(run.Results);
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
    /// truncated silently: an <c>if</c>-EXPRESSION branch and a comparison
    /// between two literals are not target-typed positions for a string literal
    /// at all, so no legal program puts one there (measured: both reach Roslyn
    /// as a <c>string</c>, TRULIC0001). The `merged if` route below is the
    /// if-STATEMENT, whose arms are returns and therefore ARE typed by the
    /// declared return.
    /// </para>
    /// <para>
    /// Every cell here is a COMPARISON, and that is a property of this theory
    /// rather than of the axis: <c>SharedBaseType</c> answers the non-null side,
    /// so a comparison survives an operand whose declared type never reached the
    /// term. <see cref="EveryRouteToADeclaredType_CarriesItIntoArithmetic"/>
    /// crosses the same routes with arithmetic, where a missing name is not
    /// survivable.
    /// </para>
    /// <para>
    /// So this grid asserts <c>Verified</c> and nothing else, which is a scope
    /// decision. It pins COVERAGE — the literal encodes at every unit through
    /// every route — and a route that stops encoding REFUSES, which fails the
    /// cell. It does not pin the OUTCOME: no cell here can tell "proved" from
    /// "typed", and 32 per-cell twins would answer a question this grid does not
    /// ask. That differential runs over the same route axis in the arithmetic
    /// grid cited above, where every cell is a bounded/unbounded pair and the
    /// unbounded row must NOT reach <c>Verified</c>.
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
              verify "the literal discharges" forall (b: {U}) where (b <= "{L}") {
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
              verify "the literal discharges" forall (a: {U}) where (a == "{H}") {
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
              verify "the literal discharges" forall (a: {U}) where (a >= "{H}") {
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
              verify "the literal discharges" forall (a: {U}) where (a >= "{H}") {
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
              verify "the literal discharges" forall (a: {U}) where (a >= "{H}") {
                (a) == true
              }
            {
              return a >= Anchor();
            }
            """,
        // A local binding's DECLARED type, retained with the binding so a later
        // read of the name carries it. Without the annotation the language
        // itself refuses the program — `let z = "PT0S"` binds a `String`, and
        // `Duration >= String` is TRULIC2107 — so the annotation is the only
        // thing that types this route.
        ["annotated let"] = """
            module Test.Route

            pure NotBelow(a: {U}): Boolean
              verify "not below" { ("{H}") == true }
              verify "the literal discharges" forall (a: {U}) where (a >= "{H}") {
                (a) == true
              }
            {
              let floor: {U} = "{L}";
              return a >= floor;
            }
            """,
        // An `if` arm's result, merged with the other arm's and typed by the
        // declared return.
        ["merged if"] = """
            module Test.Route

            pure Choose(a: {U}, c: Boolean): {U}
              verify "floor" { ("{H}", true) == "{L}" }
              verify "the other arm" { ("{H}", false) == "{H}" }
              verify "the literal discharges" forall (a: {U}) where (a >= "{H}") {
                (a, true) == "{L}"
              }
            {
              if (c) { return "{L}"; } else { return a; }
            }
            """,
        // The proved function's OWN body return, typed by its declared return.
        ["own return"] = """
            module Test.Route

            pure Anchor(a: {U}): {U}
              verify "anchor" { ("{H}") == "{L}" }
              verify "the literal discharges" forall (a: {U}) {
                (a) == "{L}"
              }
            {
              return "{L}";
            }
            """,
    };

    /// <summary>
    /// The ARITHMETIC half of the route axis. Every cell above is a COMPARISON,
    /// and <c>SharedBaseType</c> answers the non-null side — so a comparison
    /// survives an operand whose declared type never reached the term.
    /// Arithmetic does not: <c>ClassifyTemporalArithmetic</c> answers
    /// <c>(false, null)</c> the moment either side is null, and the overflow
    /// obligation then falls back from the host range to the operand width.
    /// <para>
    /// Every cell is its own differential. The bounded row must discharge and
    /// the unbounded row over the SAME shape must not, so a fix that refused
    /// the shape outright fails half of every cell.
    /// </para>
    /// <para>
    /// Two sub-cubes are dropped rather than silently absent. <c>Date</c> and
    /// <c>Time</c> carry no row in <c>ClassifyTemporalArithmetic</c>, so neither
    /// unit reaches temporal arithmetic at all. And a literal cannot BE an
    /// arithmetic operand — <c>"PT1H" + d</c> is TRULIC2106 at analysis — so
    /// every route here reaches the operand through a binding.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(ArithmeticRouteAndUnit))]
    public void EveryRouteToADeclaredType_CarriesItIntoArithmetic(string route, string unit)
    {
        var run = Run(
            ArithmeticRoutes[route]
                .Replace("{U}", unit, StringComparison.Ordinal)
                .Replace("{L}", ArithmeticAnchors[unit], StringComparison.Ordinal));

        Assert.Equal(VerificationState.Verified, Single(run, "a_bounded_shift").State);
        Assert.NotEqual(VerificationState.Verified, Single(run, "an_unbounded_shift").State);
    }

    public static TheoryData<string, string> ArithmeticRouteAndUnit()
    {
        var data = new TheoryData<string, string>();
        foreach (var route in ArithmeticRoutes.Keys)
            foreach (var unit in ArithmeticAnchors.Keys)
                data.Add(route, unit);
        return data;
    }

    /// <summary>
    /// The two units <c>ClassifyTemporalArithmetic</c> carries rows for, each at
    /// a value a `Duration` can be added to.
    /// <para>
    /// The `Instant` anchor is the EPOCH, and the choice is what makes the cell
    /// discriminate. An anchor late in the range overflows the 64-bit <c>Integer</c> range as well
    /// as the host range, so the width bound alone refuses the unbounded row and
    /// the cell passes without the timeline name ever being read. At count zero
    /// only the `Instant` range is exceeded.
    /// </para>
    /// <para>
    /// `Duration` IS 64-bit wide, so its cells carry no such gap to find;
    /// they are the control that the fix classifies rather than refusing every
    /// shape it touches.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> ArithmeticAnchors =
        new(StringComparer.Ordinal)
        {
            ["Instant"] = "1970-01-01T00:00:00Z",
            ["Duration"] = "PT1H",
        };

    private static readonly Dictionary<string, string> ArithmeticRoutes =
        new(StringComparer.Ordinal)
        {
            ["row input"] = """
                module Test.Arith

                pure Shift(e: {U}, d: Duration): {U}
                  verify "no shift" { ("{L}", "PT0S") == "{L}" }
                  verify "a bounded shift" forall (d: Duration) where (d >= "PT0S" && d <= "PT1H") {
                    ("{L}", d) >= "{L}"
                  }
                  verify "an unbounded shift" forall (d: Duration) where (d >= "PT0S") {
                    ("{L}", d) >= "{L}"
                  }
                {
                  return e + d;
                }
                """,
            ["callee argument"] = """
                module Test.Arith

                pure Add(e: {U}, d: Duration): {U}
                  verify "no shift" { ("{L}", "PT0S") == "{L}" }
                {
                  return e + d;
                }

                pure Shift(d: Duration): {U}
                  verify "no shift" { ("PT0S") == "{L}" }
                  verify "a bounded shift" forall (d: Duration) where (d >= "PT0S" && d <= "PT1H") {
                    (d) >= "{L}"
                  }
                  verify "an unbounded shift" forall (d: Duration) where (d >= "PT0S") {
                    (d) >= "{L}"
                  }
                {
                  return Add("{L}", d);
                }
                """,
            ["callee return"] = """
                module Test.Arith

                pure Anchor(): {U}
                  verify "anchor" { () == "{L}" }
                {
                  return "{L}";
                }

                pure Shift(d: Duration): {U}
                  verify "no shift" { ("PT0S") == "{L}" }
                  verify "a bounded shift" forall (d: Duration) where (d >= "PT0S" && d <= "PT1H") {
                    (d) >= "{L}"
                  }
                  verify "an unbounded shift" forall (d: Duration) where (d >= "PT0S") {
                    (d) >= "{L}"
                  }
                {
                  return Anchor() + d;
                }
                """,
            ["annotated let"] = """
                module Test.Arith

                pure Shift(d: Duration): {U}
                  verify "no shift" { ("PT0S") == "{L}" }
                  verify "a bounded shift" forall (d: Duration) where (d >= "PT0S" && d <= "PT1H") {
                    (d) >= "{L}"
                  }
                  verify "an unbounded shift" forall (d: Duration) where (d >= "PT0S") {
                    (d) >= "{L}"
                  }
                {
                  let anchor: {U} = "{L}";
                  return anchor + d;
                }
                """,
            // The route that motivated #836, crossed on the axis this PR's own
            // defect crossed: the callee's two arms merge, and the declared
            // return is the only thing that types the arm holding the literal.
            ["merged if"] = """
                module Test.Arith

                pure Anchor(c: Boolean, a: {U}): {U}
                  verify "anchor" { (true, "{L}") == "{L}" }
                  verify "the other arm" { (false, "{L}") == "{L}" }
                {
                  if (c) { return "{L}"; } else { return a; }
                }

                pure Shift(a: {U}, d: Duration): {U}
                  verify "no shift" { ("{L}", "PT0S") == "{L}" }
                  verify "a bounded shift" forall (a: {U}, d: Duration) where (d >= "PT0S" && d <= "PT1H") {
                    (a, d) >= "{L}"
                  }
                  verify "an unbounded shift" forall (a: {U}, d: Duration) where (d >= "PT0S") {
                    (a, d) >= "{L}"
                  }
                {
                  return Anchor(true, a) + d;
                }
                """,
        };

    // ------------------------------------------------------------------
    // The counter-example names the author's inputs, not the encoder's.
    // ------------------------------------------------------------------

    /// <summary>
    /// A time literal mints a constant to carry its count, and a model constant
    /// is exactly what <c>SmtEncoder.ExtractBindings</c> reports — so the
    /// literal terms competed with the author's parameters for the
    /// eight-binding cap, and Ordinal order handed them every slot. A
    /// <c>Failed</c> verdict promises the input that breaks the rule, and a
    /// witness list naming the encoder's own symbols does not keep it.
    /// <para>
    /// The claim is that the six parameters SURVIVE, not that one prefix is
    /// absent: an encoder that later minted <c>tmp_0</c> would pass a search for
    /// <c>lit!</c> and crowd the witnesses out just the same. Asserting the key
    /// set exactly bites either way.
    /// </para>
    /// </summary>
    [Fact]
    public void ACounterExampleOverManyLiterals_NamesEveryInputAndNothingElse()
    {
        var run = Run(CrowdedWitnessModule);
        var result = Single(run, "every_span_outlasts_its_window");

        Assert.Equal(VerificationState.Failed, result.State);

        var fields = result.Witness?.Fields;
        Assert.NotNull(fields);
        Assert.Equal(
            CrowdedWitnessInputs,
            fields!.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());

        foreach (var input in CrowdedWitnessInputs)
            Assert.Contains(input + " = ", result.Message);
    }

    /// <summary>Ordinal order, which is the order the witness renders in.</summary>
    private static readonly string[] CrowdedWitnessInputs =
        ["now", "rest", "span", "total", "wait", "window"];

    /// <summary>
    /// Six <c>Duration</c> inputs, each pinned to a distinct literal, over a
    /// claim that is false — so the model carries six real witnesses and six
    /// literal terms, and the cap can hold only one of the two sets.
    /// </summary>
    private const string CrowdedWitnessModule = """
        module Test.CrowdedWitness

        pure WithinWindow(now: Duration, span: Duration, total: Duration, wait: Duration, window: Duration, rest: Duration): Boolean
          verify "outside the window" {
            ("PT1S", "PT2S", "PT3S", "PT4S", "PT5S", "PT6S") == false
          }
          verify "every span outlasts its window" forall (now: Duration, span: Duration, total: Duration, wait: Duration, window: Duration, rest: Duration) where (now == "PT1S" && span == "PT2S" && total == "PT3S" && wait == "PT4S" && window == "PT5S" && rest == "PT6S") {
            (now, span, total, wait, window, rest) == true
          }
        {
          return span >= window;
        }
        """;

    /// <summary>
    /// The cap crossed with the literals. Nine inputs over nine literals must
    /// report ONE omitted binding — the ninth input — so the filter runs before
    /// <c>MaxModelBindings</c> is spent, not after. Filtered after the cap the
    /// shown slice would still be right and the count would say ten, which is
    /// the #424 truncation marker lying about what it dropped.
    /// </summary>
    [Fact]
    public void ACounterExampleOverTheCap_CountsOnlyTheInputsItOmitted()
    {
        var run = Run(OverCapWitnessModule);
        var result = Single(run, "every_input_is_ordered");

        Assert.Equal(VerificationState.Failed, result.State);

        var fields = result.Witness?.Fields;
        Assert.NotNull(fields);
        Assert.Equal(
            ["a", "b", "c", "d", "e", "f", "g", "h", "…"],
            fields!.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Equal("1 more binding omitted", fields["…"].PrimitiveValue);
    }

    /// <summary>Nine pinned <c>Duration</c> inputs — one past the cap.</summary>
    private const string OverCapWitnessModule = """
        module Test.OverCapWitness

        pure Ordered(a: Duration, b: Duration, c: Duration, d: Duration, e: Duration, f: Duration, g: Duration, h: Duration, i: Duration): Boolean
          verify "unordered" {
            ("PT1S", "PT2S", "PT3S", "PT4S", "PT5S", "PT6S", "PT7S", "PT8S", "PT9S") == false
          }
          verify "every input is ordered" forall (a: Duration, b: Duration, c: Duration, d: Duration, e: Duration, f: Duration, g: Duration, h: Duration, i: Duration) where (a == "PT1S" && b == "PT2S" && c == "PT3S" && d == "PT4S" && e == "PT5S" && f == "PT6S" && g == "PT7S" && h == "PT8S" && i == "PT9S") {
            (a, b, c, d, e, f, g, h, i) == true
          }
        {
          return a >= b;
        }
        """;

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
        var run = RunUnchecked(source);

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

    /// <summary>
    /// The same run WITHOUT the analysis-clean gate, for a fixture whose point
    /// is that analysis refuses it. Only a test asserting the diagnostic and an
    /// empty result set may use this — the gate on <see cref="Run"/> is what
    /// stops a fixture from passing by never reaching the encoder.
    /// </summary>
    private VerifyRun RunUnchecked(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-typectx-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "module.trulic"), source);
        return VerifyRunner.Run(dir);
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
