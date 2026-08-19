using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A `proof` row is never emitted, so nothing type-checks it (#796, ADR-0029).
/// <para>
/// A `verify` row reaches Roslyn, which rejects a row that fills a `long` slot
/// with a `DateTimeOffset`. A `proof` row and a `where` clause reach neither
/// Roslyn nor a type rule in the analyzer. Once a timeline name carries a HOST
/// RANGE, a row could hand that range to a value that has none, and the proof
/// reported `Verified`.
/// </para>
/// <para>
/// The test is the NAME, over `SmtTypeMapping.IsTimelineName`. Two names OFF
/// the timeline still meet, so `Integer` against `Int32` is untouched.
/// </para>
/// </summary>
public class ProofRowTypeTests : IDisposable
{
    private static readonly long InstantFloor =
        DateTime.MinValue.Ticks - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    /// <summary>
    /// The row writes a correctly-typed binding into the WRONG slot. Both
    /// bindings agree with their own parameters, so the binding resolver is
    /// right and the slot is what disagrees. `Pick` returns `p`, and the claim
    /// is about the `Instant` floor.
    /// </summary>
    [Fact]
    public void ARowThatFillsAnIntegerSlotWithAnInstant_IsRefused()
    {
        var run = Run($$"""
            module Test.SlotMismatch

            pure Pick(p: Integer, q: Instant): Integer
              verify "picks the integer" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              proof "the integer slot gets the instant" forall (p: Integer, q: Instant) {
                (q, q) >= {{InstantFloor}}
              }
            {
              return p;
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "the_integer_slot_gets_the_instant").State);
    }

    /// <summary>
    /// The control for the row above. The same claim over the same function,
    /// with each binding in its own slot, is FALSE and must say so. Without
    /// this row a change that refused every such proof would look like a fix.
    /// </summary>
    [Fact]
    public void ARowThatFillsEachSlotWithItsOwnBinding_StillReportsTheCounterExample()
    {
        var run = Run($$"""
            module Test.SlotControl

            pure Pick(p: Integer, q: Instant): Integer
              verify "picks the integer" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              proof "the integer slot gets the integer" forall (p: Integer, q: Instant) {
                (p, q) >= {{InstantFloor}}
              }
            {
              return p;
            }
            """);

        var result = Single(run, "the_integer_slot_gets_the_integer");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Contains(
            (InstantFloor - 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            result.Message!,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A `forall` over a SUBSET of the parameters. The one binding fills the
    /// first slot, which is not the parameter it names.
    /// </summary>
    [Fact]
    public void ARowWhoseSubsetBindingFillsAnotherSlot_IsRefused()
    {
        var run = Run($$"""
            module Test.SubsetSlot

            pure Pick(p: Integer, q: Instant): Integer
              verify "picks the integer" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              proof "a subset binding fills the integer slot" forall (q: Instant) {
                (q, q) >= {{InstantFloor}}
              }
            {
              return p;
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "a_subset_binding_fills_the_integer_slot").State);
    }

    /// <summary>
    /// A binding that names NO parameter. Its written type is the only source,
    /// which is why the resolver still reads it. The slot is what refuses.
    /// </summary>
    [Fact]
    public void ABindingThatNamesNoParameter_IsRefusedAtTheSlot()
    {
        var run = Run($$"""
            module Test.UnnamedBinding

            pure Echo(n: Integer): Integer
              verify "echo" {
                (5) == 5
              }
              proof "an unnamed binding lends its range" forall (k: Instant) {
                (k) >= {{InstantFloor}}
              }
            {
              return n;
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "an_unnamed_binding_lends_its_range").State);
    }

    /// <summary>
    /// The alias spelling of the same route. `ResolveBaseTypeName` collapses
    /// the alias, so the refusal reads the host range and not the written name.
    /// </summary>
    [Fact]
    public void ABindingTypedByAnAliasOverATimeline_IsRefusedAtTheSlot()
    {
        var run = Run($$"""
            module Test.AliasBinding

            type Stamp: Instant

            pure Echo(n: Integer): Integer
              verify "echo" {
                (5) == 5
              }
              proof "an alias lends its range" forall (k: Stamp) {
                (k) >= {{InstantFloor}}
              }
            {
              return n;
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "an_alias_lends_its_range").State);
    }

    /// <summary>
    /// The `where` clause reaches the same leak without touching a slot. The
    /// row is correctly typed, and the antecedent equates the two parameters.
    /// `==` took the FIRST non-null base type, which hid the disagreement.
    /// </summary>
    [Fact]
    public void AWhereClauseThatEquatesTwoHostRanges_IsRefused()
    {
        var run = Run($$"""
            module Test.WhereBridge

            pure Echo(p: Integer, q: Instant): Integer
              verify "echo" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              proof "a where clause bridges the two ranges" forall (p: Integer, q: Instant) where p == q {
                (p, q) >= {{InstantFloor}}
              }
            {
              return p;
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "a_where_clause_bridges_the_two_ranges").State);
    }

    /// <summary>
    /// Silence. Two names OFF the timeline still meet. `Int32` and `Integer`
    /// differ as names, and a rule that refused every name disagreement would
    /// refuse this legal proof.
    /// </summary>
    [Fact]
    public void AComparisonOfTwoNonTemporalWidths_StillDischarges()
    {
        var run = Run("""
            module Test.WidthMix

            pure AtLeast(a: Int32, b: Integer): Boolean
              verify "smoke" {
                (1, 2) == false
              }
              proof "a value under another is not at least it" forall (a: Int32, b: Integer) where a < b {
                (a, b) == false
              }
            {
              return a >= b;
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "a_value_under_another_is_not_at_least_it").State);
    }

    /// <summary>
    /// Silence. Two `Duration` values still compare. `Duration` IS on the
    /// timeline, so this row pins that the rule refuses a name DISAGREEMENT and
    /// not the timeline itself.
    /// </summary>
    [Fact]
    public void AComparisonOfTwoWindows_StillDischarges()
    {
        var run = Run("""
            module Test.WindowCompare

            pure Ordered(a: Instant, b: Instant): Boolean
              verify "smoke" {
                ("2026-01-01T00:00:00Z", "2026-01-02T00:00:00Z") == true
              }
              proof "an ordered pair gives a window at or above zero" forall (a: Instant, b: Instant) where a <= b {
                (a, b) == true
              }
            {
              return (b - a) >= (a - a);
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "an_ordered_pair_gives_a_window_at_or_above_zero").State);
    }

    /// <summary>
    /// A row input the encoder cannot type. No timeline literal encodes, so an
    /// integer literal in an `Instant` slot is an untagged integer term. The
    /// obligation then read `Int64` rather than the slot's range, and this
    /// overflowing shift reported `Verified` with no diagnostic at all.
    /// </summary>
    [Fact]
    public void ARowThatWritesALiteralIntoATimelineSlot_IsRefused()
    {
        var run = Run("""
            module Test.LiteralSlot

            pure Shift(at: Instant, a: Instant, b: Instant): Instant
              verify "a zero window leaves the instant alone" {
                ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
              }
              proof "an epoch literal in the instant slot" forall (a, b) where a <= b {
                (0, a, b) >= 0
              }
            {
              return at + (b - a);
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "an_epoch_literal_in_the_instant_slot").State);
    }

    /// <summary>
    /// The ROW's own operator. No `BinaryExpr` node exists for it, so the
    /// analyzer never sees it and the in-body rule never runs on it. The claim
    /// discharged against `q <= InstantCeiling`, a bound only the `Instant`
    /// carries.
    /// </summary>
    [Fact]
    public void ARowOperatorComparingTwoHostRanges_IsRefused()
    {
        var run = Run("""
            module Test.RowOperator

            pure Echo(n: Integer, q: Instant): Integer
              verify "echo" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              proof "a big integer is at or above every instant" forall (n: Integer, q: Instant) where n >= 3155378975999999999 {
                (n, q) >= q
              }
            {
              return n;
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "a_big_integer_is_at_or_above_every_instant").State);
    }

    /// <summary>
    /// The ORDERING arm of the in-expression comparison rule, reached through
    /// the `where` clause. `IsTemporalBase` names `Instant` and `Duration`
    /// only, so the analyzer declines every `Date`, `Time` and `DateTime` pair
    /// and this reaches the encoder.
    /// <para>
    /// The refusal names `&lt;`, the `where` operator, NOT the row's `&lt;=`. The
    /// row arm is held by
    /// <see cref="ARowOperatorComparingTwoHostRanges_IsRefused"/>.
    /// </para>
    /// </summary>
    [Fact]
    public void AnOrderingComparisonAcrossTwoHostRanges_IsRefused()
    {
        var run = Run("""
            module Test.OrderingArm

            pure Echo(n: Integer, d: Date): Integer
              verify "echo" {
                (5, "2026-01-01") == 5
              }
              proof "an integer under a date stays under the date ceiling" forall (n: Integer, d: Date) where n < d {
                (n, d) <= 2932896
              }
            {
              return n;
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "an_integer_under_a_date_stays_under_the_date_ceiling").State);
    }

    /// <summary>
    /// Silence for the SLOT rule, which the comparison rows do not cover. An
    /// `Int32` field fills an `Integer` slot. The names differ and neither is
    /// on the timeline, so the row is legal and must stay legal.
    /// </summary>
    [Fact]
    public void AnInt32FieldInAnIntegerSlot_StillDischarges()
    {
        var run = Run("""
            module Test.WidthSlot

            shape Row {
              Count: Int32

              example Sample { Count: 1 }
            }

            pure Identity(n: Integer): Integer
              verify "smoke" {
                (5) == 5
              }
              proof "an int32 field fills an integer slot" forall (r: Row) {
                (r.Count) == r.Count
              }
            {
              return n;
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "an_int32_field_fills_an_integer_slot").State);
    }

    /// <summary>
    /// A CALLEE's parameter slot. The row slot and the callee slot are the
    /// same question, and the callee one had neither a rule nor a seed. A
    /// `where` clause calling `Shift(0, a, b)` put an untyped literal in an
    /// `Instant` parameter, so the overflow obligation read `Int64`.
    /// </summary>
    [Fact]
    public void ACallThatFillsATimelineParameterWithALiteral_IsRefused()
    {
        var run = Run("""
            module Test.CalleeSlot

            pure Shift(at: Instant, a: Instant, b: Instant): Instant
              verify "a zero window leaves the instant alone" {
                ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
              }
            {
              return at + (b - a);
            }

            pure Echo(n: Integer): Integer
              verify "echo" {
                (5) == 5
              }
              proof "a literal fills the callee instant slot" forall (n: Integer, a: Instant, b: Instant) where Shift(0, a, b) >= a {
                (n) == n
              }
            {
              return n;
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "a_literal_fills_the_callee_instant_slot").State);
    }

    /// <summary>
    /// The row operator must read the DECLARED result type, not the term's tag.
    /// `TrackArithmetic` writes a tag only when `ClassifyTemporalArithmetic`
    /// answers, so a body of `n + 0` leaves none. Keyed on the tag, the rule
    /// went silent and the claim discharged against the `Instant` bound again.
    /// <para>
    /// The body differs from
    /// <see cref="ARowOperatorComparingTwoHostRanges_IsRefused"/> by `+ 0`
    /// alone.
    /// </para>
    /// </summary>
    [Fact]
    public void ARowOperatorWhoseResultTagWasErasedByArithmetic_IsStillRefused()
    {
        var run = Run("""
            module Test.TagErased

            pure Echo(n: Integer, q: Instant): Integer
              verify "echo" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              proof "a big integer is at or above every instant" forall (n: Integer, q: Instant) where n >= 3155378975999999999 {
                (n, q) >= q
              }
            {
              return n + 0;
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "a_big_integer_is_at_or_above_every_instant").State);
    }

    /// <summary>
    /// The row's `==` and `!=` arms returned before the host-range test.
    /// `Equate` does not make it either: it expands ONE declared type over both
    /// sides rather than asking whether the two agree.
    /// </summary>
    [Fact]
    public void ARowInequalityAcrossTwoHostRanges_IsRefused()
    {
        var run = Run("""
            module Test.RowNotEquals

            pure Echo(n: Integer, q: Instant): Integer
              verify "echo" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              proof "a big integer is never an instant" forall (n: Integer, q: Instant) where n >= 3155378975999999999 {
                (n, q) != q
              }
            {
              return n;
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "a_big_integer_is_never_an_instant").State);
    }

    /// <summary>
    /// The rule keys on the NAME, and this row is why. `Instant` and `DateTime`
    /// carry the SAME host range, so a rule keyed on the range passed a
    /// `DateTime` binding into an `Instant` slot. Its name then found no row in
    /// `ClassifyTemporalArithmetic`, which carries `Instant` and `Duration`
    /// only, and the overflow obligation fell back to `Int64`.
    /// <para>
    /// The row's right-hand side is a LITERAL on purpose. Written as `>= dt`
    /// the row operator compares an `Instant` result against a `DateTime` and
    /// refuses first, so the slot rule never runs and the row certifies
    /// nothing. Re-keying the slot rule to the host range left the whole suite
    /// green while that spelling stood.
    /// </para>
    /// <para>
    /// The function, its body and the reachable inputs are identical to
    /// <see cref="ATimelineSlotFilledByItsOwnType_StillRefusesAnUnboundedShift"/>.
    /// Only the binding's type differs.
    /// </para>
    /// </summary>
    [Fact]
    public void ATimelineSlotFilledByAnotherTimelineOfEqualRange_IsRefused()
    {
        var run = Run($$"""
            module Test.EqualRangeNames

            pure Shift(at: Instant, a: Instant, b: Instant): Instant
              verify "a zero window leaves the instant alone" {
                ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
              }
              proof "a forward window stays at or above the floor" forall (dt: DateTime, a: Instant, b: Instant) where a <= b {
                (dt, a, b) >= {{InstantFloor}}
              }
            {
              return at + (b - a);
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "a_forward_window_stays_at_or_above_the_floor").State);
    }

    /// <summary>
    /// The control for the row above. The same shift, with the slot's own type
    /// in it, must still refuse for the REAL reason — an unbounded window. A
    /// change that refused every timeline row would look like a fix without it.
    /// </summary>
    [Fact]
    public void ATimelineSlotFilledByItsOwnType_StillRefusesAnUnboundedShift()
    {
        var run = Run("""
            module Test.OwnTypeControl

            pure Shift(at: Instant, a: Instant, b: Instant): Instant
              verify "a zero window leaves the instant alone" {
                ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
              }
              proof "a non negative window never moves the instant back" forall (at: Instant, a: Instant, b: Instant) where a <= b {
                (at, a, b) >= at
              }
            {
              return at + (b - a);
            }
            """);

        var result = Single(run, "a_non_negative_window_never_moves_the_instant_back");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains("overflow is reachable", result.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The THIRD consumer of "which name does this term carry".
    /// `SmtExprEncoder.Ite` seeds its result from BOTH branches, and the merge
    /// compared host RANGES. `Duration` is on the timeline and has no range
    /// row, so its tag was discarded for the other branch's name, the shift
    /// found no arithmetic row, and the obligation fell back to `Int64`.
    /// <para>
    /// Branch ORDER decided the answer: this module reported `Verified`, and
    /// the same module with the two branches swapped reported `Refused`. Both
    /// spellings are held, because a fix that read one side only would pass
    /// one of them.
    /// </para>
    /// <para>
    /// The `q` rows carry `{Duration, Instant}`, which is why no "keep the
    /// tighter tag" ordering works. Tightness is a property of the PAIR: for
    /// `at + tag` the tight answer is `Duration`, because `Instant + Duration`
    /// is an arithmetic row and `Instant + Instant` is not; for `tag - w` it is
    /// `Instant`. A total order is loose in one column whichever way it runs,
    /// and preferring `Instant` here discharged this very shift.
    /// </para>
    /// <para>
    /// So the merge keeps a tag only for `{Instant, DateTime}`, the one pair
    /// the host unifies, and refuses the rest. The legal body that motivated
    /// the earlier attempt is
    /// <see cref="AnIfInAnEmittedBodyOverTwoTimelineNames_StillDischarges"/>.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("if (c) { w } else { n }")]
    [InlineData("if (c) { n } else { w }")]
    [InlineData("if (c) { w } else { q }")]
    [InlineData("if (c) { q } else { w }")]
    public void AnIfWhoseBranchesCarryTwoDifferentNames_IsRefused(string shifted)
    {
        var run = Run($$"""
            module Test.BranchMerge

            pure Echo(k: Integer): Integer
              verify "smoke" {
                (1) == 1
              }
              proof "a bounded window shifts the instant forward" forall (k: Integer, at: Instant, w: Duration, n: Integer, q: Instant, lo: Instant, hi: Instant, c: Boolean) where ((w >= (at - at)) && (w <= (hi - lo)) && (n >= 0) && (n <= 100) && ((at + ({{shifted}})) >= at)) {
                (k) == k
              }
            {
              return k;
            }
            """);

        var result = Single(run, "a_bounded_window_shifts_the_instant_forward");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains("carries both", result.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// Silence for the merge rule. Both branches carry ONE name, so the merge
    /// has nothing to disagree about and the shift refuses for the real reason.
    /// Without this row a change that refused every `if` would look like a fix.
    /// </summary>
    [Fact]
    public void AnIfWhoseBranchesCarryOneName_StillRefusesForTheOverflow()
    {
        var run = Run("""
            module Test.BranchAgree

            pure Echo(k: Integer): Integer
              verify "smoke" {
                (1) == 1
              }
              proof "a bounded window shifts the instant forward" forall (k: Integer, at: Instant, w: Duration, n: Integer, lo: Instant, hi: Instant, c: Boolean) where ((w >= (at - at)) && (w <= (hi - lo)) && (n >= 0) && (n <= 100) && ((at + (if (c) { w } else { w })) >= at)) {
                (k) == k
              }
            {
              return k;
            }
            """);

        var result = Single(run, "a_bounded_window_shifts_the_instant_forward");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains("can exceed the Instant range", result.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// Silence across the POSITION axis. The merge rule was first written as a
    /// refusal, on the premise that mixed branches only appear in a `where`
    /// clause, which is never emitted. That premise is false: `Ite` also lowers
    /// an `if` STATEMENT in a body and an inlined callee.
    /// <para>
    /// C# widens `DateTime` to `DateTimeOffset`, so this function compiles,
    /// emits and runs — its own `verify` row passes. Refusing the merge left
    /// every function shaped like it with no dischargeable proof.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("if (c) { return q; } else { return dt; }")]
    [InlineData("if (c) { return dt; } else { return q; }")]
    public void AnIfInAnEmittedBodyOverTwoTimelineNames_StillDischarges(string body)
    {
        var run = Run($$"""
            module Test.EmittedBranch

            pure Pick(q: Instant, dt: DateTime, c: Boolean): Instant
              verify "smoke" {
                ("2026-01-01T00:00:00Z", "2025-01-01T00:00:00", true) == "2026-01-01T00:00:00Z"
              }
            {
              {{body}}
            }

            pure Echo(k: Integer): Integer
              verify "echo" {
                (1) == 1
              }
              proof "a picked instant is at or above itself" forall (k: Integer, q: Instant, dt: DateTime, c: Boolean) where (Pick(q, dt, c) >= Pick(q, dt, c)) {
                (k) == k
              }
            {
              return k;
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "a_picked_instant_is_at_or_above_itself").State);
    }

    /// <summary>
    /// WHICH HALF of `{Instant, DateTime}` the merge keeps. This is the whole
    /// substance of the exemption, and one token decides it.
    /// <para>
    /// `ClassifyTemporalArithmetic` has rows for `Instant` and none for
    /// `DateTime`. So keeping `DateTime` leaves the shift unclassified, the
    /// obligation falls back to `Int64`, and this overflowing shift reports
    /// `Verified`. Returning `"DateTime"` from the exemption passes every other
    /// row in this assembly — 1334 of them — and fails only here.
    /// </para>
    /// <para>
    /// The window is bounded by an instant span, so `Pick(...) + w` can pass
    /// `DateTimeOffset.MaxValue`, and `DateTimeOffset.op_Addition` is not a
    /// checked operator.
    /// </para>
    /// </summary>
    [Fact]
    public void AMergedInstantAndDateTime_KeepsTheInstantObligation()
    {
        var run = Run("""
            module Test.MergedHalf

            pure Pick(q: Instant, dt: DateTime, c: Boolean): Instant
              verify "smoke" {
                ("2026-01-01T00:00:00Z", "2025-01-01T00:00:00", true) == "2026-01-01T00:00:00Z"
              }
            {
              if (c) { return q; } else { return dt; }
            }

            pure Echo(k: Integer): Integer
              verify "echo" {
                (1) == 1
              }
              proof "a window bounded shift of a picked instant stays in range" forall (k: Integer, q: Instant, dt: DateTime, w: Duration, lo: Instant, hi: Instant, c: Boolean) where ((w >= (q - q)) && (w <= (hi - lo)) && ((Pick(q, dt, c) + w) >= Pick(q, dt, c))) {
                (k) == k
              }
            {
              return k;
            }
            """);

        var result = Single(run, "a_window_bounded_shift_of_a_picked_instant_stays_in_range");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains("can exceed the Instant range", result.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// Silence for the COMPARISON half of the same exemption. A body may merge
    /// `{Instant, DateTime}` and then compare the result against the `DateTime`
    /// half. That program compiles, emits and runs — its `verify` row executes
    /// — so refusing it left a legal function with no dischargeable proof.
    /// <para>
    /// The merge row above only RETURNS the merged value. This row crosses the
    /// second axis: what the merged value is then compared with.
    /// </para>
    /// </summary>
    [Fact]
    public void AComparisonAgainstAMergedInstantAndDateTime_StillDischarges()
    {
        var run = Run("""
            module Test.MergedCompare

            pure AtLeast(a: DateTime, b: Instant, c: Boolean): Boolean
              verify "on the true branch the value is a itself" {
                ("2026-01-01T09:30", "2026-01-01T00:00:00Z", true) == true
              }
              proof "on the true branch the pick is at or above a" forall (a: DateTime, b: Instant, c: Boolean) where c {
                (a, b, c) == true
              }
            {
              return (if (c) { a } else { b }) >= a;
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "on_the_true_branch_the_pick_is_at_or_above_a").State);
    }

    /// <summary>
    /// The refusal message for a division over a base that carries no Decimal
    /// encoding. The guard is "not a whole-number base", which is wider than
    /// "is a Decimal", so a `Date` reaches it. Naming the Decimal→Real encoding
    /// there would be false of a program holding no Decimal — #807's own defect.
    /// <para>
    /// A `where` clause is never emitted, so Roslyn does not reject the `Date`
    /// division before the proof tier reads it.
    /// </para>
    /// </summary>
    [Fact]
    public void ADivisionOverANonDecimalBase_RefusesWithoutNamingDecimal()
    {
        var run = Run("""
            module Test.DateDivision

            pure Echo(k: Integer): Integer
              verify "echo" {
                (1) == 1
              }
              proof "a halved date is bounded" forall (k: Integer, d: Date) where ((d / 2 rounded Floor to 0) >= 0) {
                (k) == k
              }
            {
              return k;
            }
            """);

        var result = Single(run, "a_halved_date_is_bounded");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains("not whole-number division", result.Message!, StringComparison.Ordinal);
        Assert.DoesNotContain("Decimal", result.Message!, StringComparison.Ordinal);
    }

    private readonly List<string> _dirs = new();

    private VerifyRun Run(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-rowtype-" + Guid.NewGuid().ToString("N"));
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
