using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The timeline domains the encoder assumes, and the discharge they buy (#796,
/// ADR-0029).
/// <para>
/// The EXPECTED side is recomputed from the host type on every run. The actual
/// side comes from the encoder's table. A hand-written pair of numbers would
/// pin whatever was typed the day it was typed.
/// </para>
/// </summary>
public class TemporalDomainTests : IDisposable
{
    private static readonly long EpochTicks =
        new System.DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    private static readonly int EpochDay = new DateOnly(1970, 1, 1).DayNumber;

    public static TheoryData<string, long, long> Domains() => new()
    {
        // Ticks from the epoch, so the epoch itself is zero.
        { "Instant", System.DateTime.MinValue.Ticks - EpochTicks, System.DateTime.MaxValue.Ticks - EpochTicks },
        // Days from the epoch day.
        { "Date", DateOnly.MinValue.DayNumber - EpochDay, DateOnly.MaxValue.DayNumber - EpochDay },
        // Ticks from midnight.
        { "Time", TimeOnly.MinValue.Ticks, TimeOnly.MaxValue.Ticks },
    };

    [Theory]
    [MemberData(nameof(Domains))]
    public void EveryTimelineName_CarriesTheHostRange(string typeName, long min, long max)
    {
        var domain = Trulic.Verification.Smt.SmtTypeMapping.TemporalDomain(typeName);
        Assert.NotNull(domain);
        Assert.Equal((min, max), (domain!.Value.Min, domain.Value.Max));
    }

    /// <summary>
    /// <c>Duration</c> and the two uninterpreted names carry no domain row. A
    /// <c>TimeSpan</c> spans the whole 64-bit tick range, so its domain IS
    /// the width bound the encoder already asserts.
    /// </summary>
    [Theory]
    [InlineData("Duration")]
    [InlineData("CalendarDuration")]
    [InlineData("Zone")]
    [InlineData("Integer")]
    [InlineData("String")]
    public void EveryOtherName_CarriesNoDomain(string typeName) =>
        Assert.Null(Trulic.Verification.Smt.SmtTypeMapping.TemporalDomain(typeName));

    /// <summary>
    /// The domain is what makes the discharge possible, and this is the
    /// differential that shows it. Z3 refuses the same claim over two
    /// <c>Integer</c> parameters on reachable overflow, and the sampler then
    /// reaches it. An <c>Integer</c> spans the whole 64-bit range, and
    /// their difference does not.
    /// </summary>
    [Fact]
    public void TheDomain_IsWhatTurnsTheOverflowRefusalIntoADischarge()
    {
        var bounded = Run("""
            module Test.Bounded

            pure Between(a: Instant, b: Instant): Duration
              verify "one hour" {
                ("2026-08-01T00:00:00Z", "2026-08-01T01:00:00Z") == "PT1H"
              }
              verify "an ordered pair never gives a negative window" forall (a, b) where a <= b {
                (a, b) >= b - b
              }
            {
              return b - a;
            }
            """);

        var unbounded = Run("""
            module Test.Unbounded

            pure Between(a: Integer, b: Integer): Integer
              verify "one" {
                (1, 2) == 1
              }
              verify "an ordered pair never gives a negative difference" forall (a, b) where a <= b {
                (a, b) >= b - b
              }
            {
              return b - a;
            }
            """);

        var instants = Single(bounded, "an_ordered_pair_never_gives_a_negative_window");
        Assert.Equal(VerificationState.Verified, instants.State);
        Assert.Null(instants.SampledCases);

        // Z3 refuses the integer claim on reachable overflow, so the sampler
        // answers it (#922) and reaches the overflow itself.
        var integers = Single(unbounded, "an_ordered_pair_never_gives_a_negative_difference");
        Assert.Equal(VerificationState.Failed, integers.State);
        Assert.NotNull(integers.SampledCases);
        Assert.Contains("arithmetic overflow", integers.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The <c>Date</c> row carries its own weight. A day count is a plain
    /// subtraction and needs no bound. Arithmetic OVER one is tracked. Without
    /// the row Z3 reads the two day numbers as unbounded integers. It then
    /// refuses the product on a reachable overflow.
    /// </summary>
    [Fact]
    public void TheDateDomain_LetsArithmeticOverADayCountDischarge()
    {
        var run = Run("""
            module Test.DoubleDays

            pure DoubleDays(a: Date, b: Date): Integer
              verify "twice the day count" {
                ("2026-01-01", "2026-01-04") == 6
              }
              verify "an ordered pair never counts backwards" forall (a, b) where a <= b {
                (a, b) >= 0
              }
            {
              return a.daysUntil(b) * 2;
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "an_ordered_pair_never_counts_backwards").State);
    }

    /// <summary>
    /// The obligation side of the same table, crossed by HOW the timeline term
    /// reaches the <c>+</c> against WHETHER the proof bounds it.
    /// <para>
    /// The input side assumes the host range, so this half must SPEND it: an
    /// <c>Instant</c> that a window moves past <c>System.DateTime.MaxValue</c> throws
    /// <c>ArgumentOutOfRangeException</c>, and <c>checked</c> does not see it —
    /// <c>DateTimeOffset.op_Addition</c> is not a checked operator.
    /// </para>
    /// <para>
    /// The FEED axis exists because the timeline tag travels on the encoded
    /// term, and every node that builds a new term has to carry it. Reading the
    /// obligation at the 64-bit <c>Integer</c> range made the direct row <c>Verified</c>,
    /// and dropping the tag at the ITE node made the other two <c>Verified</c>
    /// — same defect, one hop away. A callee whose body is an
    /// <c>if</c> inlines to the same ITE, so the call row is not a duplicate of
    /// the <c>if</c> row: it also crosses the inlining boundary.
    /// </para>
    /// <para>
    /// The BOUND axis is what keeps the refusal honest. Every unbounded row
    /// refuses and every capped row discharges, so a change that simply refused
    /// all timeline addition would fail here rather than look like a fix.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("at")]
    [InlineData("(if (a <= b) { at } else { other })")]
    [InlineData("Pick(at, other, a, b)")]
    public void AnUnboundedShift_IsRefused_HoweverTheInstantReachesTheOperator(string feed)
    {
        var result = Single(Run(ShiftModule(feed, capped: false)), ShiftClaim);

        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains("overflow is reachable", result.Message!, StringComparison.Ordinal);
        // The hint names the timeline, not `Integer`. An author told to bound an
        // `Integer` reads a range 34x too wide and bounds the wrong thing.
        Assert.Contains("Instant range", result.Message!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("at")]
    [InlineData("(if (a <= b) { at } else { other })")]
    [InlineData("Pick(at, other, a, b)")]
    public void ACappedShift_StillDischarges_HoweverTheInstantReachesTheOperator(string feed)
    {
        Assert.Equal(
            VerificationState.Verified,
            Single(Run(ShiftModule(feed, capped: true)), ShiftClaim).State);
    }

    private const string ShiftClaim = "a_non_negative_window_never_moves_the_instant_back";

    // `cap` bounds BOTH candidates, because the `if` and the call rows may
    // select either one. The window then fits under the distance to the cap, so
    // the sum stays inside the host range whichever branch runs.
    private const string CapWhere =
        "((a <= b) && ((at <= cap) && ((other <= cap) "
        + "&& (((b - a) <= (cap - at)) && ((b - a) <= (cap - other))))))";

    private static string ShiftModule(string feed, bool capped) => $$"""
        module Test.Shift

        pure Pick(at: Instant, other: Instant, a: Instant, b: Instant): Instant
          verify "an ordered pair picks the first instant" {
            ("2026-01-01T00:00:00Z", "2020-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
          }
        {
          if (a <= b) {
            return at;
          } else {
            return other;
          }
        }

        pure Shift(at: Instant, other: Instant, a: Instant, b: Instant, cap: Instant): Instant
          verify "a zero window leaves the instant alone" {
            ("2026-01-01T00:00:00Z", "2020-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2030-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
          }
          verify "a non negative window never moves the instant back" forall (at, other, a, b, cap)
              where {{(capped ? CapWhere : "a <= b")}} {
            (at, other, a, b, cap) >= at
          }
        {
          return {{feed}} + (b - a);
        }
        """;

    /// <summary>
    /// The obligation is keyed on the RESULT type. `Instant - Instant` yields a
    /// `Duration`, whose true range IS the whole 64-bit tick span, so narrowing
    /// by the operands would refuse a window no run can overflow. The claim is
    /// about the DIFFERENCE, so only the result arm can carry it.
    /// </summary>
    [Fact]
    public void ADifferenceOfTwoInstants_KeepsTheWholeInt64Range()
    {
        var run = Run("""
            module Test.Window

            pure Window(a: Instant, b: Instant): Duration
              verify "one hour, doubled" {
                ("2026-08-01T00:00:00Z", "2026-08-01T01:00:00Z") == "PT2H"
              }
              verify "a window doubled stays a window" forall (a, b) where a <= b {
                (a, b) >= b - b
              }
            {
              return (b - a) + (b - a);
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "a_window_doubled_stays_a_window").State);
    }

    /// <summary>
    /// The other direction of the same asymmetry. This claim holds for every
    /// pair of `Date` values the host can build. With the domain assumed only
    /// for defect-freedom the goal quantified over unbounded ℤ, and the build
    /// failed on a day number ten thousand years before `DateOnly.MinValue`.
    /// </summary>
    [Fact]
    public void AClaimOverTheWholeDateSpan_DoesNotFailOnAnUnreachableDay()
    {
        var run = Run("""
            module Test.Span

            pure Span(a: Date, b: Date): Integer
              verify "one day apart" {
                ("2026-01-01", "2026-01-02") == 1
              }
              verify "the day gap never exceeds the calendar span" forall (a, b) {
                (a, b) <= 3652058
              }
            {
              return a.daysUntil(b);
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "the_day_gap_never_exceeds_the_calendar_span").State);
    }

    /// <summary>
    /// The goal-side assumption bounds the DOMAIN, and it does not excuse a
    /// false claim inside it. One day narrower than the span is false, and the
    /// counter-example must be a pair of real day numbers.
    /// </summary>
    [Fact]
    public void AClaimOneDayShortOfTheSpan_StillFails()
    {
        var run = Run("""
            module Test.SpanShort

            pure Span(a: Date, b: Date): Integer
              verify "one day apart" {
                ("2026-01-01", "2026-01-02") == 1
              }
              verify "the day gap never reaches the calendar span" forall (a, b) {
                (a, b) <= 3652057
              }
            {
              return a.daysUntil(b);
            }
            """);

        var result = Single(run, "the_day_gap_never_reaches_the_calendar_span");
        Assert.Equal(VerificationState.Failed, result.State);
    }

    /// <summary>
    /// A timeline FIELD carries the host range too. <c>AddTemporalDomainBound</c>
    /// bounds parameters and <c>forall</c> bindings, and a field read is neither
    /// — it is an uninterpreted projection. So this true claim reported
    /// <c>Field_A = -3652059</c>, about ten thousand years before
    /// <c>DateOnly.MinValue</c>. <c>Failed</c> is the worst state to be wrong
    /// in: it tells an author a true rule is false, and names a date that does
    /// not exist.
    /// </summary>
    [Fact]
    public void AClaimOverTwoDateFields_DoesNotFailOnAnUnreachableDay()
    {
        var run = Run(FieldSpanModule(3652058));

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "the_day_gap_never_exceeds_the_bound").State);
    }

    /// <summary>
    /// The field axiom bounds the domain, and it does not excuse a false claim
    /// inside it. One day narrower than the span is false, and the endpoints the
    /// counter-example names must be REAL day numbers — the epoch-relative
    /// <c>DateOnly</c> bounds, not an arbitrary pair.
    /// </summary>
    [Fact]
    public void AFieldClaimOneDayShortOfTheSpan_FailsWithRealEndpoints()
    {
        var run = Run(FieldSpanModule(3652057));

        var result = Single(run, "the_day_gap_never_exceeds_the_bound");
        Assert.Equal(VerificationState.Failed, result.State);
        var min = DateOnly.MinValue.DayNumber - EpochDay;
        var max = DateOnly.MaxValue.DayNumber - EpochDay;
        Assert.Contains($"w = Window {{ A: {min}, B: {max} }}", result.Message!, StringComparison.Ordinal);
        Assert.DoesNotContain("Field_", result.Message!, StringComparison.Ordinal);
    }

    private static string FieldSpanModule(int bound) => $$"""
        module Test.FieldSpan

        /// A window between two calendar days.
        shape Window {
          A: Date
          B: Date
        }

        pure Span(w: Window): Integer
          verify "one day apart" {
            (Window { A: "2026-01-01", B: "2026-01-02" }) == 1
          }
          verify "the day gap never exceeds the bound" forall (w) {
            (w) <= {{bound}}
          }
        {
          return w.A.daysUntil(w.B);
        }
        """;

    /// <summary>
    /// A FALSE claim over a timeline row. The other tests here assert
    /// `Verified` or `Refused`, so nothing re-checked that the tier can still
    /// disprove a claim now that the timeline names carry `IntSort`. A day
    /// count is negative when the pair is out of order.
    /// </summary>
    [Fact]
    public void AFalseDayCountClaim_Fails()
    {
        var run = Run("""
            module Test.FalseDays

            pure Days(a: Date, b: Date): Integer
              verify "one day apart" {
                ("2026-01-01", "2026-01-02") == 1
              }
              verify "a day count is never negative" forall (a, b) {
                (a, b) >= 0
              }
            {
              return a.daysUntil(b);
            }
            """);

        var result = Single(run, "a_day_count_is_never_negative");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Contains("counter-example", result.Message!, StringComparison.Ordinal);
    }

    private readonly List<string> _dirs = new();

    private VerifyRun Run(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-domain-" + Guid.NewGuid().ToString("N"));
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
