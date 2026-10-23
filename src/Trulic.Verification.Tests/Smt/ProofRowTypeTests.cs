using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A `verify … forall` row is never emitted, so nothing type-checks it (#796, ADR-0029).
/// <para>
/// A `verify` row reaches Roslyn, which rejects a row that fills a `long` slot
/// with a `DateTimeOffset`. A `verify … forall` row and a `where` clause reach neither
/// Roslyn nor a type rule in the analyzer. Once a timeline name carries a HOST
/// RANGE, a row could hand that range to a value that has none, and the proof
/// reported `Verified`.
/// </para>
/// <para>
/// The test is the NAME, over `SmtTypeMapping.IsTimelineName`. Two names OFF
/// the timeline still meet, so `Integer` against `Decimal` is untouched.
/// </para>
/// </summary>
public class ProofRowTypeTests : IDisposable
{
    private static readonly long InstantFloor =
        System.DateTime.MinValue.Ticks - new System.DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    /// <summary>
    /// The row writes a correctly-typed binding into the WRONG slot. Both
    /// bindings agree with their own parameters, so the binding resolver is
    /// right and the slot is what disagrees. `Pick` returns `p`, and the claim
    /// is about the `Instant` floor.
    /// </summary>
    [Fact]
    public void ARowThatFillsAnIntegerSlotWithAnInstant_IsRefused()
    {
        var source = $$"""
            module Test.SlotMismatch

            pure Pick(p: Integer, q: Instant): Integer
              verify "picks the integer" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              verify "the integer slot gets the instant" forall (p: Integer, q: Instant) {
                (q, q) >= {{InstantFloor}}
              }
            {
              return p;
            }
            """;

        Assert.Equal(
            ProofDischargeEngine.Outcome.Refused,
            RefusedBelowAnalysis(
                source, "the integer slot gets the instant",
                DiagnosticCodes.ScalarSlotTypeMismatch).Outcome);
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
              verify "the integer slot gets the integer" forall (p: Integer, q: Instant) {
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
        var source = $$"""
            module Test.SubsetSlot

            pure Pick(p: Integer, q: Instant): Integer
              verify "picks the integer" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              verify "a subset binding fills the integer slot" forall (q: Instant) {
                (q, q) >= {{InstantFloor}}
              }
            {
              return p;
            }
            """;

        Assert.Equal(
            ProofDischargeEngine.Outcome.Refused,
            RefusedBelowAnalysis(
                source, "a subset binding fills the integer slot",
                DiagnosticCodes.ScalarSlotTypeMismatch).Outcome);
    }

    /// <summary>
    /// A binding that names NO parameter. Its written type is the only source,
    /// which is why the resolver still reads it. The slot is what refuses.
    /// </summary>
    [Fact]
    public void ABindingThatNamesNoParameter_IsRefusedAtTheSlot()
    {
        var source = $$"""
            module Test.UnnamedBinding

            pure Echo(n: Integer): Integer
              verify "echo" {
                (5) == 5
              }
              verify "an unnamed binding lends its range" forall (k: Instant) {
                (k) >= {{InstantFloor}}
              }
            {
              return n;
            }
            """;

        Assert.Equal(
            ProofDischargeEngine.Outcome.Refused,
            RefusedBelowAnalysis(
                source, "an unnamed binding lends its range",
                DiagnosticCodes.ScalarSlotTypeMismatch).Outcome);
    }

    /// <summary>
    /// The alias spelling of the same route. `BaseTypeName` collapses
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
              verify "an alias lends its range" forall (k: Stamp) {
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
    /// <para>
    /// Analysis owns the site under #789; the encoder guard stays measured via
    /// the direct-discharge route.
    /// </para>
    /// </summary>
    [Fact]
    public void AWhereClauseThatEquatesTwoHostRanges_IsRefused()
    {
        var source = $$"""
            module Test.WhereBridge

            pure Echo(p: Integer, q: Instant): Integer
              verify "echo" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              verify "a where clause bridges the two ranges" forall (p: Integer, q: Instant) where p == q {
                (p, q) >= {{InstantFloor}}
              }
            {
              return p;
            }
            """;

        var result = RefusedBelowAnalysis(
            source, "a where clause bridges the two ranges",
            DiagnosticCodes.MismatchedScalarEquality);

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, result.Outcome);
    }

    /// <summary>
    /// Silence. Two names OFF the timeline still meet. `Integer` and `Decimal`
    /// differ as names, and a rule that refused every name disagreement would
    /// refuse this legal proof.
    /// </summary>
    [Fact]
    public void AComparisonOfTwoNonTemporalNumbers_StillDischarges()
    {
        var run = Run("""
            module Test.WidthMix

            pure AtLeast(a: Integer, b: Decimal): Boolean
              verify "smoke" {
                (1, 2) == false
              }
              verify "a value under another is not at least it" forall (a: Integer, b: Decimal) where a < b {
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
              verify "an ordered pair gives a window at or above zero" forall (a: Instant, b: Instant) where a <= b {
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
    /// obligation then read the 64-bit `Integer` range rather than the slot's range, and this
    /// overflowing shift reported `Verified` with no diagnostic at all.
    /// </summary>
    [Fact]
    public void ARowThatWritesALiteralIntoATimelineSlot_IsRefused()
    {
        var source = """
            module Test.LiteralSlot

            pure Shift(at: Instant, a: Instant, b: Instant): Instant
              verify "a zero window leaves the instant alone" {
                ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
              }
              verify "an epoch literal in the instant slot" forall (a, b) where a <= b {
                (0, a, b) >= 0
              }
            {
              return at + (b - a);
            }
            """;

        Assert.Equal(
            ProofDischargeEngine.Outcome.Refused,
            RefusedBelowAnalysis(
                source, "an epoch literal in the instant slot",
                DiagnosticCodes.ScalarSlotTypeMismatch).Outcome);
    }

    /// <summary>
    /// The ROW's own operator. The claim discharged against
    /// `q &lt;= InstantCeiling`, a bound only the `Instant` carries.
    /// <para>
    /// Analysis owns the site now: a row is lowered to the comparison it states
    /// and answered by the temporal table, so TRULIC2107 refuses
    /// `Integer &gt;= Instant` before any obligation exists — the same answer
    /// the `where` twin has always had (#908). The encoder's guard is not
    /// retired by that, and this takes the direct-discharge route to keep it
    /// measured, asserting the analysis refusal alongside so both tiers stay
    /// pinned by one test.
    /// </para>
    /// </summary>
    [Fact]
    public void ARowOperatorComparingTwoHostRanges_IsRefused()
    {
        var source = """
            module Test.RowOperator

            pure Echo(n: Integer, q: Instant): Integer
              verify "echo" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              verify "a big integer is at or above every instant" forall (n: Integer, q: Instant) where n >= 3155378975999999999 {
                (n, q) >= q
              }
            {
              return n;
            }
            """;

        Assert.Equal(
            ProofDischargeEngine.Outcome.Refused,
            RefusedBelowAnalysis(
                source, "a big integer is at or above every instant",
                DiagnosticCodes.UndefinedTemporalArithmetic).Outcome);
    }

    /// <summary>
    /// An ordering across two HOST RANGES does not reach this tier at all. The
    /// fixture puts the ordering in a `where` clause, where the encoder's
    /// ordering arm would otherwise see it: `IsTemporalBase` covers the civil
    /// names, so TRULIC2107 answers `Integer &lt; Date` at ANALYSIS and the
    /// pipeline aborts before any verify phase runs.
    /// <para>
    /// Asserted as an analysis diagnostic AND an empty result set, because the
    /// claim is that no verification outcome exists any more. A test asserting
    /// only the diagnostic could pass while the tier still produced a result.
    /// </para>
    /// <para>
    /// The encoder's ordering arm keeps its own coverage, reached the same way:
    /// <see cref="AnOrderingOverAnUninterpretedName_NamesTheOrdering"/> puts an
    /// uninterpreted `LocalDateTime` ordering in a `where`, and
    /// <see cref="ARowOperatorComparingTwoHostRanges_IsRefused"/> holds the row
    /// route across two host ranges — a row operator is no `BinaryExpr`, so the
    /// analyzer never sees it.
    /// </para>
    /// </summary>
    [Fact]
    public void AnOrderingComparisonAcrossTwoHostRanges_StopsAtAnalysis()
    {
        var run = Run("""
            module Test.OrderingArm

            pure Echo(n: Integer, d: Date): Integer
              verify "echo" {
                (5, "2026-01-01") == 5
              }
              verify "an integer under a date stays under the date ceiling" forall (n: Integer, d: Date) where n < d {
                (n, d) <= 2932896
              }
            {
              return n;
            }
            """);

        Assert.Contains(
            run.Diagnostics,
            d => d.Code == DiagnosticCodes.UndefinedTemporalArithmetic);
        Assert.Empty(run.Results);
    }

    /// <summary>
    /// Silence for the SLOT rule, which the comparison rows do not cover. An
    /// `Integer` field fills a `Decimal` slot. The names differ and neither is
    /// on the timeline, so the row is legal and must stay legal.
    /// </summary>
    [Fact]
    public void AnIntegerFieldInADecimalSlot_StillDischarges()
    {
        var run = Run("""
            module Test.WidthSlot

            shape Row {
              Count: Integer

              example Sample { Count: 1 }
            }

            pure Identity(n: Decimal): Boolean
              verify "smoke" {
                (5) == true
              }
              verify "an integer field fills a decimal slot" forall (r: Row) {
                (r.Count) == true
              }
            {
              return n == n;
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "an_integer_field_fills_a_decimal_slot").State);
    }

    /// <summary>
    /// A CALLEE's parameter slot. The row slot and the callee slot are the
    /// same question, and the callee one had neither a rule nor a seed. A
    /// `where` clause calling `Shift(0, a, b)` put an untyped literal in an
    /// `Instant` parameter, so the overflow obligation read the 64-bit `Integer` range.
    /// </summary>
    [Fact]
    public void ACallThatFillsATimelineParameterWithALiteral_IsRefused()
    {
        var source = """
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
              verify "a literal fills the callee instant slot" forall (n: Integer, a: Instant, b: Instant) where Shift(0, a, b) >= a {
                (n) == n
              }
            {
              return n;
            }
            """;

        Assert.Equal(
            ProofDischargeEngine.Outcome.Refused,
            RefusedBelowAnalysis(
                source, "a literal fills the callee instant slot",
                DiagnosticCodes.ScalarSlotTypeMismatch).Outcome);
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
        var source = """
            module Test.TagErased

            pure Echo(n: Integer, q: Instant): Integer
              verify "echo" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              verify "a big integer is at or above every instant" forall (n: Integer, q: Instant) where n >= 3155378975999999999 {
                (n, q) >= q
              }
            {
              return n + 0;
            }
            """;

        Assert.Equal(
            ProofDischargeEngine.Outcome.Refused,
            RefusedBelowAnalysis(
                source, "a big integer is at or above every instant",
                DiagnosticCodes.UndefinedTemporalArithmetic).Outcome);
    }

    /// <summary>
    /// The row's `==` and `!=` arms returned before the host-range test.
    /// `Equate` does not make it either: it expands ONE declared type over both
    /// sides rather than asking whether the two agree.
    /// </summary>
    [Fact]
    public void ARowInequalityAcrossTwoHostRanges_IsRefused()
    {
        var source = """
            module Test.RowNotEquals

            pure Echo(n: Integer, q: Instant): Integer
              verify "echo" {
                (5, "2026-01-01T00:00:00Z") == 5
              }
              verify "a big integer is never an instant" forall (n: Integer, q: Instant) where n >= 3155378975999999999 {
                (n, q) != q
              }
            {
              return n;
            }
            """;

        Assert.Equal(
            ProofDischargeEngine.Outcome.Refused,
            RefusedBelowAnalysis(
                source, "a big integer is never an instant",
                DiagnosticCodes.MismatchedScalarEquality).Outcome);
    }

    /// <summary>
    /// The rule keys on the NAME, and this row is why. `Instant` and `LocalDateTime`
    /// carry the SAME host range, so a rule keyed on the range passed a
    /// `LocalDateTime` binding into an `Instant` slot. Its name then found no row in
    /// `ClassifyTemporalArithmetic`, which carries `Instant` and `Duration`
    /// only, and the overflow obligation fell back to the 64-bit `Integer` range.
    /// <para>
    /// The row's right-hand side is a LITERAL on purpose. Written as `&gt;= dt`
    /// the row operator compares an `Instant` result against a `LocalDateTime` and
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
        var source = $$"""
            module Test.EqualRangeNames

            pure Shift(at: Instant, a: Instant, b: Instant): Instant
              verify "a zero window leaves the instant alone" {
                ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
              }
              verify "a forward window stays at or above the floor" forall (dt: LocalDateTime, a: Instant, b: Instant) where a <= b {
                (dt, a, b) >= {{InstantFloor}}
              }
            {
              return at + (b - a);
            }
            """;

        Assert.Equal(
            ProofDischargeEngine.Outcome.Refused,
            RefusedBelowAnalysis(
                source, "a forward window stays at or above the floor",
                DiagnosticCodes.ScalarSlotTypeMismatch).Outcome);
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
              verify "a non negative window never moves the instant back" forall (at: Instant, a: Instant, b: Instant) where a <= b {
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
    /// `SmtExprEncoder.Ite` seeds its result from BOTH branches. A merge that
    /// compares host RANGES discards the `Duration` tag, which is on the
    /// timeline and has no range row, for the other branch's name; the shift
    /// then finds no arithmetic row and the obligation falls back to the 64-bit `Integer` range.
    /// <para>
    /// Branch ORDER would then decide the answer: this module reports
    /// `Verified`, and the same module with the two branches swapped reports
    /// `Refused`. Both spellings are held, because a merge that reads one side
    /// only passes one of them.
    /// </para>
    /// <para>
    /// The `q` rows carry `{Duration, Instant}`, which is why no "keep the
    /// tighter tag" ordering works. Tightness is a property of the PAIR: for
    /// `at + tag` the tight answer is `Duration`, because `Instant + Duration`
    /// is an arithmetic row and `Instant + Instant` is not; for `tag - w` it is
    /// `Instant`. A total order is loose in one column whichever way it runs,
    /// and preferring `Instant` here discharges this very shift.
    /// </para>
    /// <para>
    /// So the merge keeps NO tag when two timeline names disagree. The pair
    /// `{Instant, LocalDateTime}` gets no exemption either, although C# converts a
    /// `System.DateTime` to a `DateTimeOffset` implicitly: the host compiles
    /// it without preserving it, because the conversion reads
    /// `TimeZoneInfo.Local`, shifts the ticks, and throws at the top of the
    /// range. `SortFamily` keeps `LocalDateTime` off the Int sort, so the pair
    /// cannot reach this merge —
    /// <see cref="AMergedInstantAndDateTime_IsRefusedWithItsOwnReason"/>.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("if (c) { w } else { n }")]
    [InlineData("if (c) { n } else { w }")]
    [InlineData("if (c) { w } else { q }")]
    [InlineData("if (c) { q } else { w }")]
    public void AnIfWhoseBranchesCarryTwoDifferentNames_IsRefused(string shifted)
    {
        var source = $$"""
            module Test.BranchMerge

            pure Echo(k: Integer): Integer
              verify "smoke" {
                (1) == 1
              }
              verify "a bounded window shifts the instant forward" forall (k: Integer, at: Instant, w: Duration, n: Integer, q: Instant, lo: Instant, hi: Instant, c: Boolean) where ((w >= (at - at)) && (w <= (hi - lo)) && (n >= 0) && (n <= 100) && ((at + ({{shifted}})) >= at)) {
                (k) == k
              }
            {
              return k;
            }
            """;

        // Branches with no common type leave the `if` untyped, so the typing
        // pass refuses the claim at analysis (#1241). The encoder's merge is
        // still the answer on the route with no analyzer in it.
        var result = RefusedBelowAnalysis(
            source, "a bounded window shifts the instant forward",
            DiagnosticCodes.TypeNotInferred);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, result.Outcome);
        Assert.Contains("carries both", result.Detail!, StringComparison.Ordinal);
    }

    /// <summary>
    /// Silence for the merge rule. Both branches carry ONE name, so the merge
    /// has nothing to disagree about and the claim is answered rather than
    /// declined. Without this row a change that refused every `if` would look
    /// like a fix.
    /// <para>The shift sits in the `where` clause, which states the claim's
    /// DOMAIN, so its own arithmetic is assumed rather than proved (ADR-0009's
    /// note): the merge's silence is the whole of what this measures, and the
    /// sibling above is the positive control that a disagreement still
    /// speaks.</para>
    /// </summary>
    [Fact]
    public void AnIfWhoseBranchesCarryOneName_IsNotDeclinedByTheMerge()
    {
        var run = Run("""
            module Test.BranchAgree

            pure Echo(k: Integer): Integer
              verify "smoke" {
                (1) == 1
              }
              verify "a bounded window shifts the instant forward" forall (k: Integer, at: Instant, w: Duration, n: Integer, lo: Instant, hi: Instant, c: Boolean) where ((w >= (at - at)) && (w <= (hi - lo)) && (n >= 0) && (n <= 100) && ((at + (if (c) { w } else { w })) >= at)) {
                (k) == k
              }
            {
              return k;
            }
            """);

        var result = Single(run, "a_bounded_window_shifts_the_instant_forward");
        Assert.Equal(VerificationState.Verified, result.State);
        Assert.DoesNotContain("carries both", result.Message ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// `LocalDateTime` is off this tier, and a proof that reaches one refuses with a
    /// reason naming it. This row replaces three that pinned the opposite.
    /// <para>
    /// Those three exempted `{Instant, LocalDateTime}` from the merge rule and from
    /// the comparison rule, because C# converts a `System.DateTime` to a
    /// `DateTimeOffset` implicitly. The conversion reads `TimeZoneInfo.Local`.
    /// So it shifts the ticks by the machine offset, and it throws at the top
    /// of the range. The two names never shared one tick line, and a proof that
    /// merged them reported `Verified` while its own `verify` row failed in
    /// another zone (#831).
    /// </para>
    /// <para>
    /// The fix is upstream of every rule here: `SmtEncodingPolicy.SortFamily`
    /// leaves `LocalDateTime` on the uninterpreted family. So no `LocalDateTime` term
    /// reaches an ordering or an arithmetic operator at all.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("if (c) { return q; } else { return dt; }")]
    [InlineData("if (c) { return dt; } else { return q; }")]
    public void AMergedInstantAndDateTime_IsRefusedWithItsOwnReason(string body)
    {
        var source = $$"""
            module Test.EmittedBranch

            pure Pick(q: Instant, dt: LocalDateTime, c: Boolean): Instant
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
              verify "a picked instant is at or above itself" forall (k: Integer, q: Instant, dt: LocalDateTime, c: Boolean) where (Pick(q, dt, c) >= Pick(q, dt, c)) {
                (k) == k
              }
            {
              return k;
            }
            """;

        var result = RefusedBelowAnalysis(
            source, "a picked instant is at or above itself",
            DiagnosticCodes.ScalarSlotTypeMismatch);

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, result.Outcome);
        Assert.Contains("encodes no common sort", result.Detail, StringComparison.Ordinal);
        // The AUTHOR's type names, not Z3's sorts. Naming the sorts is what the
        // rule exists to stop, and for `LocalDateTime` the uninterpreted sort is
        // named `LocalDateTime` too — so only a row over a pair whose sorts are NOT
        // named for the types can see the difference. That row is
        // `AnIfOverAnIntegerAndADecimal_StillDischarges`, which would print
        // `Int` and `Real` if this fell back to the sort.
        Assert.Contains("`Instant`", result.Detail, StringComparison.Ordinal);
        Assert.Contains("`LocalDateTime`", result.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// The CALLEE-RETURN route into the same hole, and the row that would have
    /// caught it. `EncodeCall` guards every argument slot and every row-input
    /// slot. It never guarded the RETURN, so an inlined body kept the body's
    /// tag rather than the callee's declared `Instant`.
    /// <para>
    /// `ClassifyTemporalArithmetic` then found no row for `LocalDateTime`, the
    /// obligation fell back to the 64-bit `Integer` range, and this overflowing shift reported
    /// `Verified` at `TZ=UTC` — while the identical claim written directly over
    /// an `Instant` refused, and the module's own `verify` row threw inside the
    /// proof's quantified domain.
    /// </para>
    /// <para>
    /// Taking `LocalDateTime` off the Int sort closed the route. The guard itself
    /// landed with #836: the RETURN is a slot, and it is now checked against
    /// `callee.ReturnType` the same way every argument slot is. So the refusal
    /// names the callee's declared return rather than the arithmetic tier the
    /// term reached afterwards — the earlier and more precise of the two.
    /// </para>
    /// </summary>
    [Fact]
    public void ACalleeWideningADateTimeIntoAnInstantReturn_DoesNotDischarge()
    {
        var source = """
            module Test.CalleeWiden

            pure ToInstant(dt: LocalDateTime): Instant
              verify "smoke" {
                ("2026-01-01T00:00:00") == "2026-01-01T00:00:00Z"
              }
            {
              return dt;
            }

            pure Shift(dt: LocalDateTime, w: Duration): Instant
              verify "a one hour shift past the top of the range" {
                ("9999-12-31T23:00:00", "02:00:00") == "9999-12-31T23:00:00Z"
              }
              verify "a window bounded shift of a widened datetime stays in range" forall (dt: LocalDateTime, w: Duration, lo: Instant, hi: Instant) where ((w >= (lo - lo)) && (w <= (hi - lo))) {
                (dt, w) >= ToInstant(dt)
              }
            {
              return ToInstant(dt) + w;
            }
            """;

        var result = RefusedBelowAnalysis(
            source, "a window bounded shift of a widened datetime stays in range",
            DiagnosticCodes.ScalarSlotTypeMismatch);

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, result.Outcome);
        Assert.Contains(
            "the value `ToInstant` returns is a `LocalDateTime`", result.Detail, StringComparison.Ordinal);
        Assert.Contains("the return of `ToInstant`", result.Detail, StringComparison.Ordinal);
        Assert.Contains("`Instant`", result.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// SILENCE for the whole `LocalDateTime` decline. Taking the name off the Int
    /// sort must not take its EQUALITY with it.
    /// <para>
    /// An element of an uninterpreted sort carries its own value, so Z3's `=`
    /// over two of them is exact. That matches the host: two `System.DateTime`
    /// values compare with `Equals`, and no offset conversion runs — the
    /// conversion is what made arithmetic and ordering unsound, and equality
    /// never reaches it.
    /// </para>
    /// <para>
    /// Without this row, a change that refused every `LocalDateTime` obligation
    /// would look like a fix, and the docs asserting exactly that would look
    /// true.
    /// </para>
    /// </summary>
    [Fact]
    public void AnEqualityOverTwoDateTimes_StillDischarges()
    {
        var run = Run("""
            module Test.DateTimeEquality

            pure SameDt(a: LocalDateTime): Boolean
              verify "smoke" {
                ("2026-01-01T09:30") == true
              }
              verify "a datetime equals itself" forall (a: LocalDateTime) {
                (a) == true
              }
            {
              return a == a;
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "a_datetime_equals_itself").State);
    }

    /// <summary>
    /// SILENCE for the merge rule, across the SORT axis. Two arithmetic
    /// branches always meet, so this must stay quiet.
    /// <para>
    /// The rule was first keyed on Z3 `Sort` HANDLE identity, and that refused
    /// this program. `Int` and `Real` are distinct handles that Z3 unifies:
    /// `MkITE` coerces the `Int` side with `to_real`, which is exact, and the
    /// emitted C# widens the `long` to `decimal`, which is exact too. So the
    /// question is whether Z3 has ONE sort for the two, never whether the two
    /// handles are one object.
    /// </para>
    /// <para>
    /// Both `verify` rows execute, so this is a real program, and it discharged
    /// at the merge base. AGENTS.md requires a new refusal to ship the legal
    /// programs it must stay quiet on; this is the one this refusal took.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("if (c) { return a; } else { return b; }", "!c", "7.0", "3.5")]
    [InlineData("if (c) { return b; } else { return a; }", "c", "3.5", "7.0")]
    public void AnIfOverAnIntegerAndADecimal_StillDischarges(
        string body, string guard, string whenTrue, string whenFalse)
    {
        // The rows follow the body, so they pass and the proof runs (Q48
        // skips the proofs of a function whose row failed).
        var run = Run($$"""
            module Test.IteIntReal

            pure PickNum(a: Integer, b: Decimal, c: Boolean): Decimal
              verify "when c" {
                (7, 3.5, true) == {{whenTrue}}
              }
              verify "when not c" {
                (7, 3.5, false) == {{whenFalse}}
              }
              verify "one branch of the pick is b" forall (a: Integer, b: Decimal, c: Boolean) where ({{guard}}) {
                (a, b, c) == b
              }
            {
              {{body}}
            }
            """);

        var result = Single(run, "one_branch_of_the_pick_is_b");
        Assert.Equal(VerificationState.Verified, result.State);
    }

    /// <summary>
    /// An ordering over a name this tier leaves uninterpreted refuses, and the
    /// reason names the ORDERING rather than a sort mismatch.
    /// <para>
    /// Both operands are a `LocalDateTime`, so the sorts DO meet. Reporting "no
    /// common sort" of that program would be false of it — the #807 defect, a
    /// refusal naming a reason untrue of what it refuses. Before this route was
    /// given an answer it reported an unreadable construct and failed the build.
    /// </para>
    /// </summary>
    [Fact]
    public void AnOrderingOverAnUninterpretedName_NamesTheOrdering()
    {
        var run = Run("""
            module Test.NoOrdering

            pure Echo(n: Integer): Integer
              verify "echo" {
                (5) == 5
              }
              verify "a datetime is at or above itself" forall (n: Integer, dt: LocalDateTime) where ((dt) >= dt) {
                (n) == n
              }
            {
              return n;
            }
            """);

        var result = Single(run, "a_datetime_is_at_or_above_itself");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains("cannot state `>=` over a `LocalDateTime`", result.Message!, StringComparison.Ordinal);
        Assert.DoesNotContain("common sort", result.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// A refusal names the type the AUTHOR wrote, even for an operand that
    /// seeded no base type. A literal seeds none, so the message falls back to
    /// the sort — and Z3 spells the integer sort `Int`, a name appearing
    /// nowhere in the program. That is the #729 defect, and it is what these
    /// refusals exist to avoid, so the fallback maps the interpreted sorts back
    /// to Trulic names.
    /// <para>
    /// #789's analysis rule owns the site when both sides are governed scalars
    /// (<c>LocalDateTime == Integer</c>). The encoder's guard is not retired: the
    /// direct discharge route still reaches it. Both tiers stay measured.
    /// </para>
    /// </summary>
    [Fact]
    public void ARefusalOverALiteral_NamesTheTrulicTypeNotTheZ3Sort()
    {
        var source = """
            module Test.LiteralNaming

            pure Keep(dt: LocalDateTime): LocalDateTime
              verify "keep" {
                ("2026-01-01T09:30") == "2026-01-01T09:30"
              }
              verify "a datetime equals five" forall (dt: LocalDateTime) where (dt == 5) {
                (dt) == dt
              }
            {
              return dt;
            }
            """;

        var result = RefusedBelowAnalysis(
            source, "a datetime equals five",
            DiagnosticCodes.MismatchedScalarEquality);

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, result.Outcome);
        Assert.Contains("`Integer`", result.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("`Int`", result.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// The same ordering refusal reached through the ROW operator rather than a
    /// `where` clause. Two comparison paths exist — `SmtExprEncoder.Compare`
    /// for an expression and `SmtEncoder.BuildComparison` for the row — and a
    /// row pinning one says nothing about the other.
    /// <para>
    /// Without this, deleting the `OrderableOperands` call from
    /// `BuildComparison` passes the whole assembly while flipping the build
    /// outcome: the proof reports `Unverified` and fails the build instead of
    /// refusing with a reason.
    /// </para>
    /// </summary>
    [Fact]
    public void AnOrderingROWOperatorOverAnUninterpretedName_NamesTheOrdering()
    {
        var run = Run("""
            module Test.RowOrdering

            pure Keep(dt: LocalDateTime): LocalDateTime
              verify "keep" {
                ("2026-01-01T09:30") == "2026-01-01T09:30"
              }
              verify "the kept datetime is at or above itself" forall (dt: LocalDateTime) {
                (dt) >= dt
              }
            {
              return dt;
            }
            """);

        var result = Single(run, "the_kept_datetime_is_at_or_above_itself");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains("cannot state `>=` over a `LocalDateTime`", result.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// An equality across two sorts that do not meet refuses, naming both
    /// types. Handing Z3 two incompatible sorts would show the author
    /// `Sorts LocalDateTime and Int are incompatible` — a solver error, not a
    /// reason. The tier gives ONE answer for such a pair, at the merge, at
    /// an ordering, and here.
    /// <para>
    /// Analysis owns the site under #789; the encoder guard stays measured via
    /// the direct-discharge route.
    /// </para>
    /// </summary>
    [Fact]
    public void AnEqualityAcrossTwoSortsThatDoNotMeet_IsRefused()
    {
        var source = """
            module Test.NoCommonSort

            pure Echo(n: Integer): Integer
              verify "echo" {
                (5) == 5
              }
              verify "a datetime equals a whole number" forall (n: Integer, dt: LocalDateTime) where ((dt) == 5) {
                (n) == n
              }
            {
              return n;
            }
            """;

        var result = RefusedBelowAnalysis(
            source, "a datetime equals a whole number",
            DiagnosticCodes.MismatchedScalarEquality);

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, result.Outcome);
        Assert.Contains("encodes no common sort", result.Detail, StringComparison.Ordinal);
        Assert.Contains("`LocalDateTime`", result.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// The refusal message for a division over a base that carries no Decimal
    /// encoding. The guard is "not a whole-number base", which is wider than
    /// "is a Decimal", so a `Uuid` reaches it. Naming the Decimal→Real encoding
    /// there would be false of a program holding no Decimal — #807's own defect.
    /// <para>
    /// A `where` clause is never emitted, so Roslyn does not reject the
    /// division before the proof tier reads it. The base has to be one the
    /// ANALYZER declines to judge: TRULIC2107 refuses a division over any
    /// temporal operand (#793) and TRULIC2117 over any other governed scalar
    /// (#882), so a `Uuid` no longer reaches this tier. A SHAPE is not
    /// governed — no ABI row maps it. The typing pass now refuses the
    /// division at analysis, since it has no type (#1241), so the case takes
    /// the route with no analyzer in it, where the encoder's own guard is
    /// what answers.
    /// </para>
    /// </summary>
    [Fact]
    public void ADivisionOverANonDecimalBase_RefusesWithoutNamingDecimal()
    {
        var source = """
            module Test.ShapeDivision

            shape Box {
              N: Integer
            }

            pure Echo(k: Integer): Integer
              verify "echo" {
                (1) == 1
              }
              verify "a halved box is bounded" forall (k: Integer, b: Box) where ((b / 2 rounded Floor to 0) >= 0) {
                (k) == k
              }
            {
              return k;
            }
            """;

        var result = RefusedBelowAnalysis(
            source, "a halved box is bounded", DiagnosticCodes.TypeNotInferred);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, result.Outcome);
        Assert.Contains("not whole-number division", result.Detail!, StringComparison.Ordinal);
        Assert.DoesNotContain("Decimal", result.Detail!, StringComparison.Ordinal);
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

    /// <summary>
    /// Discharge one proof DIRECTLY, with no analysis in the path,
    /// and assert that analysis WOULD have refused the fixture.
    /// <para>
    /// #835's slot rule refuses a scalar slot mismatch at analysis now, so
    /// <see cref="Run"/> aborts on these fixtures before any obligation is
    /// built. The encoder's guard is not retired by that:
    /// <c>SmtEquivalenceProver</c> builds a <c>ModuleAnalysis</c> and calls
    /// <c>ProofDischargeEngine.Discharge</c> with no analyzer in the path, so
    /// dropping it would reopen the defect for that route. This helper takes
    /// that route, and asserting the ANALYSIS refusal alongside keeps both
    /// tiers measured by one test rather than leaving either implied.
    /// </para>
    /// </summary>
    private static ProofDischargeEngine.Result RefusedBelowAnalysis(
        string source, string proofFragment, string analysisCode)
    {
        var module = TrulicParser.Parse(source);

        Assert.Contains(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == analysisCode);

        var fn = module.Declarations.OfType<FunctionDecl>()
            .Single(f => f.ForallBlocks.Count > 0);
        var proof = fn.ForallBlocks.Single(
            p => p.Name.Contains(proofFragment, StringComparison.Ordinal));
        return ProofDischargeEngine.Discharge(proof, fn, module);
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
