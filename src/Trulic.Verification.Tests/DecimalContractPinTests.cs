using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Turnstile pins for limits this tree does NOT hold yet, one per
/// <c>[Fact]</c>: the <c>Decimal</c> rounding gap at each end of the range
/// (#910), the verdict a <c>verify</c> row gives a defect, an obligation no
/// tier raises for a result's alias check, and a value no input can carry
/// (#979). Each records the CURRENT answer exactly, in both directions, as
/// <c>probes/README.md</c> prescribes: a fix flips the pin red, and retiring it
/// means asserting the corrected answer and re-citing.
///
/// <para>None is a defect this change introduces. All are limits the
/// <c>Decimal</c> contract now names in the reference, and the reason they are
/// pins rather than prose is that a limit stated only in prose has no
/// executable counterpart — the axis
/// <c>docs/testing/unfalsifiable-surface-taxonomy.md</c> calls out.</para>
///
/// <para>They live at the tier where a verdict is produced: parse → analyze →
/// emit → Roslyn → execute → discharge, from source on disk, so a claim written
/// three ways is read three ways in one run.</para>
/// </summary>
public class DecimalContractPinTests : IDisposable
{
    private readonly string _tempDir;

    public DecimalContractPinTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-decimal-pin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    private void WriteSource(string name, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, name), content);

    /// <summary>
    /// A `Decimal` ROUNDS at the 28th fractional digit rather than throwing, and
    /// the PROOF tier does not model that: it encodes `Decimal` as an exact
    /// real, where halving a positive is positive. The runtime rounds
    /// <c>Halve(1e-28)</c> to <c>0</c>, so the claim is false for the smallest
    /// positive `Decimal` and the proof reports `Verified` anyway.
    ///
    /// <para>The other two surfaces see it. The sampler evaluates in the host
    /// decimal AND now draws the scale extreme, so it reports `Failed` with
    /// that value as the counter-example; a `verify` row states the rounding
    /// directly and passes. So the three surfaces answer three ways on one
    /// body, and the PROOF is the one that is wrong.</para>
    ///
    /// <para>THAT is the #910 rounding gap, and this asserts all three as
    /// measured. Retire by stating the rounding rule as Trulic's own (§3.1.4's
    /// open row) and making the proof tier answer for it: it either models the
    /// scale limit or refuses a `*` that adds scale. This is #910's, not
    /// #979's — the pin cites the issue whose fix retires it.</para>
    /// </summary>
    [Fact]
    public void HalvingAtTheScaleLimit_IsProvedTrue_AndFalsifiedByTheOtherTwoTiers()
    {
        WriteSource("halve.trulic", """
            module Audit.DecimalPrecision

            pure Halve(a: Decimal): Decimal
              verify "ordinary" { (4.0) == 2.0 }
              verify "the smallest positive Decimal halves to zero" {
                (0.0000000000000000000000000001) == 0.0
              }
              verify "a positive input stays positive" forall (a) where a > 0.0 {
                (a) > 0.0
              }
            {
              return a * 0.5;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // The row demonstrates the rounding: halving the smallest positive
        // Decimal is zero at run time.
        var row = Assert.Single(
            run.Results, r => r.EntryName.Contains("halves_to_zero", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, row.State);

        // The proof says every positive input stays positive, over the reals,
        // where it is true.
        var proof = Assert.Single(run.Results, r => r.EntryName == "forall_Halve_a_positive_input_stays_positive");
        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.SampledCases);

        // And the sampler falsifies the proof with the value the row states,
        // because it evaluates where the host rounds.
        var conjecture = SamplerTier.Answer(run, "forall_Halve_a_positive_input_stays_positive");
        Assert.Equal(VerificationState.Failed, conjecture.State);
        Assert.Contains(
            "0.0000000000000000000000000001", conjecture.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A defect reached by a `verify` ROW gets a third answer. The conjecture
    /// tier reports `failed` naming the defect and the proof tier reports
    /// `refused`, both through one owner; the emitted verify delegate catches
    /// first and calls `ctx.Unverified(__ex.Message)`, so the row reports
    /// `unverified` carrying the host's own sentence.
    ///
    /// <para>The verdict question — is a defect inside a row `failed` or
    /// `unverified` — is #941's, which owns one answer across all three tiers
    /// (ADR-0002's table assigns it to `unverified` today). The MESSAGE is not a
    /// separate question: naming the defect needs the exception, and the
    /// emitted delegate hands the executor a string. So this pin records both
    /// halves, and retiring it means the row names the defect the way the other
    /// two tiers do.</para>
    ///
    /// <para>The host sentence is asserted as a SUBSTRING of the row's message
    /// and nothing else about it, because the text belongs to the host and this
    /// language promises nothing about its wording. What must go red is the row
    /// ceasing to be `unverified`, or ceasing to carry host text at all — so
    /// the assertion names a phrase only the host writes, and not merely the
    /// absence of the defect's name.</para>
    /// </summary>
    [Fact]
    public void ADefectInAVerifyRow_IsUnverified_CarryingTheHostsOwnSentence()
    {
        WriteSource("row-defect.trulic", """
            module Audit.DecimalRowDefect

            pure Square(a: Decimal): Decimal
              verify "ordinary" { (2.0) == 4.0 }
              verify "the vector overflows at run time" {
                (79228162514264337593543950335.0) == 0.0
              }
            {
              return a * a;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var row = Assert.Single(
            run.Results, r => r.EntryName.Contains("overflows_at_run_time", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Unverified, row.State);
        // The language's own sentence for this defect is "result exceeds the
        // Decimal range", so asserting the DEFECT NAME's absence is not enough
        // — a row that gained Trulic's wording would still satisfy it. The host
        // substring is what says the row still carries host text.
        Assert.DoesNotContain("arithmetic overflow", row.Message, StringComparison.Ordinal);
        Assert.Contains("too large or too small", row.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A function whose declared RETURN is a refined alias can produce a value
    /// the alias rejects, and no tier raises an obligation for it. Three
    /// answers on one body, all asserted here as measured: the quantified proof
    /// says <c>Verified</c>, the runtime rejects the return, and the same
    /// bound written as a claim of its own is disproven.
    ///
    /// <para>The engine assumes a refined alias's `check` clauses for every
    /// binding OF that type (#458b), so the inputs are constrained and the
    /// result is not. `Sum` over two values the alias admits can leave the
    /// range it declares, and the row that reaches that pair is rejected at the
    /// alias boundary while the proof above it reads green.</para>
    ///
    /// <para>Pre-existing and reachable from every function returning a refined
    /// alias; the corpus still declares the shape at
    /// <c>examples/Orders.trulic</c> and <c>patterns/money.trulic</c>, where no
    /// quantified claim reaches the pair. Retiring it is an owner's choice
    /// between two doors — the tier records an obligation for the result's
    /// alias check, or `compile check` requires such a function to declare the
    /// alias's rejection — and this pin reddens on either, which is why it
    /// prescribes neither. It cites #979 until the decision has an issue of its
    /// own.</para>
    /// </summary>
    [Fact]
    public void AResultLeavingItsAliasRange_IsProvedVerified_AndRejectedAtRunTime()
    {
        WriteSource("result-alias.trulic", """
            module Audit.ResultAlias

            error AmountError {
              OutOfRange
            }

            type Amount: Decimal
              check value >= -1000000.0 && value <= 1000000.0 rejects AmountError.OutOfRange

            pure Sum(a: Amount, b: Amount): Amount
              verify "ordinary" { (1.0, 2.0) == 3.0 }
              verify "the sum leaves the Amount range" {
                (1000000.0, 1000000.0) == 2000000.0
              }
              verify "addition commutes" forall (a, b) {
                (a, b) == it(b, a)
              }
              verify "the result is inside Amount" forall (a, b) {
                (a, b) <= 1000000.0
              }
            {
              return a + b;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // The quantified claim over a body whose result the alias rejects.
        var commutes = Assert.Single(
            run.Results, r => r.EntryName.Contains("addition_commutes", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, commutes.State);

        // The runtime disagrees, at the alias boundary rather than in the body.
        var row = Assert.Single(
            run.Results, r => r.EntryName.Contains("leaves_the_Amount_range", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Unverified, row.State);
        Assert.Contains("is not a valid Amount", row.Message, StringComparison.Ordinal);

        // And the tier CAN state the bound; it is never asked to.
        var bound = Assert.Single(
            run.Results, r => r.EntryName.Contains("result_is_inside_Amount", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Failed, bound.State);
    }

    /// <summary>
    /// A refined alias whose <c>check</c> arithmetic can overflow declares
    /// values no input can carry, and the row that names one is
    /// <c>unverified</c> with the HOST's sentence.
    ///
    /// <para><c>value * value</c> leaves the <c>Decimal</c> range past about
    /// <c>2.8 x 10^14</c>, so the constructor for <c>Big(10^15)</c> throws while
    /// evaluating the check rather than deciding it. Both quantified tiers
    /// exclude that band from the claim's domain (reference 6.9.3), which is
    /// the same answer read two ways; a ROW names one input and cannot exclude
    /// it.</para>
    ///
    /// <para>Pre-existing, and reachable from any refined alias whose check
    /// carries arithmetic. Retiring it is an owner's choice between two doors —
    /// <c>compile check</c> reports an alias whose check can raise a defect, or
    /// the alias boundary answers a rejection for it — and this pin reddens on
    /// either, which is why it prescribes neither. The host sentence it asserts
    /// is the same divergence #941 owns for the three surfaces; the uninhabited
    /// band belongs to #910's contract, and the pin cites #979 until the
    /// decision has an issue of its own.</para>
    /// </summary>
    [Fact]
    public void AnAliasCheckThatOverflows_LeavesTheRowUnverified_WithTheHostsSentence()
    {
        WriteSource("alias-check-overflow.trulic", """
            module Audit.AliasCheckOverflow

            error BigError {
              OutOfRange
            }

            type Big: Decimal
              check value * value >= 0.0 rejects BigError.OutOfRange

            pure Id(n: Big): Decimal
              verify "inside the band the check can be evaluated on" {
                (2.0) == 2.0
              }
              verify "the check cannot be evaluated on this input" {
                (1000000000000000.0) == 1000000000000000.0
              }
              verify "bounded" forall (n) {
                (n) < 100000000000000000000.0
              }
              verify "bounded sampled" forall (n) {
                (n) < 100000000000000000000.0
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // The band the check CAN be evaluated on: the row runs and passes.
        var inside = Assert.Single(
            run.Results, r => r.EntryName.Contains("inside_the_band", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, inside.State);

        // Outside it the alias constructor throws, and the row carries the
        // host's own sentence rather than a rejection or a defect name.
        var outside = Assert.Single(
            run.Results, r => r.EntryName.Contains("cannot_be_evaluated", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Unverified, outside.State);
        Assert.Contains("too large or too small", outside.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("BigError", outside.Message, StringComparison.Ordinal);

        // Both quantified tiers exclude the band, so neither disagrees with the
        // other about a claim the row cannot answer.
        var proved = Assert.Single(run.Results, r => r.EntryName == "forall_Id_bounded");
        Assert.Equal(VerificationState.Verified, proved.State);
        var sampled = SamplerTier.Answer(run, "forall_Id_bounded_sampled");
        Assert.Equal(VerificationState.Verified, sampled.State);
    }

    /// <summary>
    /// The rounding limit at the OTHER end. §3.1.4 marks Rounding inherited,
    /// and the proof tier's exact-rational model misses it in both directions:
    /// at the scale limit a <c>Decimal</c> rounds toward zero where the tier
    /// proves an identity (the pin above), and at the range edge it rounds back
    /// INSIDE the range where the tier refuses an overflow.
    ///
    /// <para><c>Decimal.MaxValue + 0.1</c> needs a 29th digit, so the host drops
    /// the fractional scale and returns <c>Decimal.MaxValue</c> — no throw. The
    /// encoder bounds the EXACT rational, which does pass the coefficient
    /// bound, so Z3 refuses for a defect no run reaches while the row and the
    /// sampler both pass. Since #922 the refusal hands the claim to the
    /// sampler, so the pipeline's row is sampled, and keeps Z3's reason.</para>
    ///
    /// <para>At THIS end the direction is the safe one — a refusal, never a
    /// false <c>Verified</c> — which is the refuse-don't-pretend posture
    /// ADR-0002 asks for rather than a soundness hole. The other end is not:
    /// the pin above holds a <c>Verified</c> the run falsifies at the scale
    /// limit. The gap is one limit read at two ends, and only one of them
    /// declines.</para>
    ///
    /// <para>Retiring it is an owner's choice between two doors, and this pin
    /// reddens on either: the tier models the scale reduction the host performs
    /// before it throws, which costs the linear arithmetic core the way
    /// ADR-0007 §2 says <c>FPSort</c> does, and which ADR-0007 §1 already names
    /// as the reason a rounding-bearing operation is kept away from the solver;
    /// or the emitted runtime enforces the exact-result bound the encoder
    /// states. #910 owns the rounding rule; the pin cites it and #979 until the
    /// decision has an issue of its own.</para>
    /// </summary>
    [Fact]
    public void AResultThatRoundsBackIntoRange_IsRefusedByZ3_ForAnOverflowNoRunReaches()
    {
        WriteSource("round-back.trulic", """
            module Audit.RoundBack

            pure Nudge(a: Decimal): Decimal
              verify "at the maximum the tenth rounds away" {
                (79228162514264337593543950335.0) == 79228162514264337593543950335.0
              }
              verify "adding a tenth does not decrease" forall (a) {
                (a) >= a
              }
              verify "adding a tenth does not decrease, sampled" forall (a) {
                (a) >= a
              }
            {
              return a + 0.1;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // The host rounds rather than throwing, so the row that names the
        // maximum runs and passes.
        var row = Assert.Single(
            run.Results, r => r.EntryName.Contains("the_tenth_rounds_away", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, row.State);

        // The sampler evaluates in the host decimal and draws that maximum, so
        // it agrees with the row.
        var sampled = SamplerTier.Answer(run, "forall_Nudge_adding_a_tenth_does_not_decrease__sampled");
        Assert.Equal(VerificationState.Verified, sampled.State);

        // Z3 reasons over exact rationals and refuses the overflow the
        // rounding removes. The refusal sends the claim to the sampler, so the
        // row is sampled, not proven, and the reason is still Z3's.
        var proved = Assert.Single(run.Results, r => r.EntryName == "forall_Nudge_adding_a_tenth_does_not_decrease");
        Assert.Equal(VerificationState.Verified, proved.State);
        Assert.NotNull(proved.SampledCases);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, proved.Reason);
        Assert.Contains("(Z3 refused to prove it: ", proved.Message, StringComparison.Ordinal);
    }
}
