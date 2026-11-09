using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The values the sampler draws, and the property that makes them worth
/// drawing (ADR-0009, #910).
/// <para>
/// The rule ADR-0009 states for <c>Integer</c> is the rule for every numeric
/// type: draw the FULL runtime range, because a clamped generator makes the
/// overflow defect UNWITNESSABLE — the tier whose whole job is finding a
/// counter-example cannot draw one. The <c>Decimal</c> generator carried that
/// clamp until this change: its widest draw was a magnitude of 1024 against a
/// range near <c>7.9 × 10²⁸</c>, so `a * a` was `Refused` in the proof tier and
/// `Verified` in this one — the tier disagreement the audit fixture was filed
/// for, reopened one shape smaller.
/// </para>
/// <para>
/// The draw is observed through a `where` filter that admits ONE value, so a
/// run that evaluates any case proves the sampler drew it. That is an
/// observable of the shipped generator rather than a reading of its table: a
/// row deleted from the table turns the case count to zero and reddens here.
/// </para>
/// </summary>
public class SamplerBoundaryTests
{
    [Theory]
    [InlineData("en-US")]
    [InlineData("sv-SE")]
    [InlineData("de-DE")]
    public void Counterexample_UsesInvariantNumericText(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var result = Sample("""
                module Test.CounterexampleCulture
                error RangeError { Outside }
                type Narrow: Decimal
                  check value >= 0.0 && value < 1.0 rejects RangeError.Outside
                pure Id(n: Narrow): Rational
                  verify "inside" { (0.5) == 0.5 }
                  verify "not the edge" forall (n) {
                    (n) != 0.9999999999999999999999999999
                  }
                { return n; }
                """);

            Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
            Assert.Equal("counter-example at case 13: n = 0.9999999999999999999999999999", result.Detail);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>Every fixture in this suite passes semantic analysis first.
    /// Production aborts before either tier when analysis reports an error, so
    /// an assertion over a fixture no gate admits pins a verdict no user can
    /// reach — the wrong-altitude axis of
    /// <c>docs/testing/unfalsifiable-surface-taxonomy.md</c>, which this
    /// suite's `high` row in the harness-altitude audit names.</summary>
    private static ModuleDecl Analysed(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze(new[] { module });
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return module;
    }

    private static ConjectureSampler.Result Sample(
        string source, ulong seed = 0xC0FFEE, int caseCount = 50)
    {
        var module = Analysed(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ConjectureSampler.Sample(fn.ForallBlocks[0], fn, module, seed, caseCount);
    }

    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = Analysed(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
    }

    /// <summary>The magnitudes a <c>Decimal</c> binding must reach. Each filter
    /// admits exactly one value, so the claim is evaluated only if the
    /// generator drew it.</summary>
    [Theory]
    // The type's extremes: 2⁹⁶ − 1, both signs.
    [InlineData("x == 79228162514264337593543950335.0")]
    [InlineData("x == -79228162514264337593543950335.0")]
    // The magnitude whose SQUARE leaves the range, so a two-operand body
    // reaches the defect without needing eleven factors.
    [InlineData("x == 1000000000000000.0")]
    [InlineData("x == -1000000000000000.0")]
    // The scale extreme: one unit at scale 28, where a Decimal loses
    // information rather than throwing.
    [InlineData("x == 0.0000000000000000000000000001")]
    [InlineData("x == -0.0000000000000000000000000001")]
    public void TheDecimalDraw_ReachesEveryBoundary(string filter)
    {
        var r = Sample($@"
module T

pure Id(x: Decimal): Rational
  verify ""concrete"" {{ (1.0) == 1.0 }}
  verify ""identity"" forall (x) where {filter} {{
    (x) == x
  }}
{{
  return x;
}}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.InRange(r.CasesRun, 1, 50);
    }

    /// <summary>The integer stream is unchanged by the per-type tables. The
    /// widths were already full-range, and a refactor that moved them would
    /// take ADR-0009's own guarantee with it.</summary>
    [Theory]
    [InlineData("Integer", "n == 9223372036854775807")]
    [InlineData("Integer", "n == -9223372036854775808")]
    public void TheIntegerDraw_StillReachesItsWidth(string typeName, string filter)
    {
        var r = Sample($@"
module T

pure Id(n: {typeName}): {typeName}
  verify ""concrete"" {{ (0) == 0 }}
  verify ""identity"" forall (n) where {filter} {{
    (n) == n
  }}
{{
  return n;
}}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.InRange(r.CasesRun, 1, 50);
    }

    /// <summary>The proof tier does not bless an overflowing body: Z3 fails
    /// it where the run meets the defect at Z3's input, and refuses where Z3
    /// cannot decide the definedness query. A Refused row names that, so a
    /// Z3 model the run cannot build shows as a change here.</summary>
    private static void AssertTheProofDoesNotBlessIt(ProofDischargeEngine.Result proved, ProofDischargeEngine.Outcome proof, DefectKind kind)
    {
        if (proof == ProofDischargeEngine.Outcome.Failed)
        {
            ReachableDefect.IsFailedByZ3(proved, kind);
            return;
        }
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, proved.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, proved.Reason);
        Assert.StartsWith("defect-freedom could not be established — the solver could not bound an intermediate", proved.Detail, StringComparison.Ordinal);
    }

    private static DefectKind DefectFor(string typeName) =>
        typeName == "Decimal" ? DefectKind.NonRepresentableConversion : DefectKind.ArithmeticOverflow;

    /// <summary>
    /// The point of the draw. Each body below is two operands — the shape a
    /// rule author writes — and each overflows somewhere in the type. The
    /// conjecture must find it, and the proof must not bless it: the two tiers
    /// agree that the claim is not `Verified`, which is the property #910 asks
    /// the `Decimal` contract to hold across the tiers. The proof fails where
    /// the run meets the defect at Z3's input, and refuses where Z3 cannot
    /// decide the definedness query over the input's 28-place grid (#1261).
    /// <para>Before the widened draw every conjecture below reported
    /// <c>Verified</c> beside a <c>Refused</c> proof.</para>
    /// </summary>
    [Theory]
    [InlineData("Decimal", "a * 2", "a >= 0.0", ">= 0.0", ProofDischargeEngine.Outcome.Refused)]
    [InlineData("Decimal", "a + a", "a >= 0.0", ">= 0.0", ProofDischargeEngine.Outcome.Refused)]
    [InlineData("Decimal", "a * 3.0", "a >= 0.0", ">= 0.0", ProofDischargeEngine.Outcome.Failed)]
    [InlineData("Decimal", "0.0 - a - a", "a <= 0.0", ">= 0.0", ProofDischargeEngine.Outcome.Failed)]
    [InlineData("Money", "a * 2", "a >= 0.0", ">= 0.0", ProofDischargeEngine.Outcome.Refused)]
    public void NeitherTierBlessesAnOverflowingDecimalBody(
        string typeName, string body, string filter, string claim, ProofDischargeEngine.Outcome proof)
    {
        body = "(" + body + ").toDecimalExact()";
        var source = $@"
module T

type Money: Decimal

pure Compute(a: {typeName}): {typeName}
  verify ""concrete"" {{ (0.0) == 0.0 }}
  verify ""bounded"" forall (a) where {filter} {{
    (a) {claim}
  }}
{{
  return {body};
}}
";
        var sampled = Sample(source);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);
        Assert.Contains("non-representable conversion", sampled.Detail, StringComparison.Ordinal);

        AssertTheProofDoesNotBlessIt(Discharge(source), proof, DefectKind.NonRepresentableConversion);
    }

    /// <summary>
    /// The other direction, so the widened draw is not a generator that fails
    /// everything: a bounded claim over the same body stays `Verified` in the
    /// sampler, and the proof reaches no defect. The host rounds a doubled
    /// 28-digit input, and a rounding keeps the sign (R2.11, #751), so the
    /// proof answers <c>Verified</c> too.
    /// </summary>
    [Fact]
    public void BothTiersReachNoDefectOnceTheBodyIsBounded()
    {
        const string source = @"
module T

pure Double(a: Decimal): Rational
  verify ""concrete"" { (2.0) == 4.0 }
  verify ""non-negative"" forall (a) where a >= 0.0 && a <= 1000.0 {
    (a) >= 0.0
  }
{
  return a * 2;
}
";
        Assert.Equal(ConjectureSampler.Outcome.Verified, Sample(source).Outcome);
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, Discharge(source).Outcome);
    }

    /// <summary>
    /// THE BINDING COUNT IS AN AXIS, because the interleave turns on it. A
    /// fixed per-binding offset can never put two bindings on two SAME-SIGN
    /// extremes, so a two-binding `a + b` drew `(Max, Min)` and never
    /// `(Max, Max)`, reported `Verified`, and disagreed with a declining proof
    /// — the tier split this change closes, one binding count over.
    /// <para>
    /// The sweeps close it: sweep 0 moves every binding in lockstep. Every row
    /// below reported `Verified` in the sampler before that, and the same
    /// bodies over ONE binding are the theory above, so the two counts are
    /// crossed rather than one being measured.
    /// </para>
    /// <para>The `Integer` rows are here for the same reason: the interleave
    /// was the mechanism, not the `Decimal` table, so the clamp ADR-0009
    /// removed for a single integer binding was still in place for two.</para>
    /// </summary>
    [Theory]
    [InlineData("Decimal", "a + b", "b >= 0.0", "(a, b) >= a", ProofDischargeEngine.Outcome.Failed)]
    [InlineData("Decimal", "a * 2 + b", "a >= 0.0 && b >= 0.0", "(a, b) >= 0.0", ProofDischargeEngine.Outcome.Refused)]
    [InlineData("Integer", "a + b", "b >= 0", "(a, b) >= a", ProofDischargeEngine.Outcome.Failed)]
    [InlineData("Integer", "a * b", "a >= 0 && b >= 0", "(a, b) >= 0", ProofDischargeEngine.Outcome.Failed)]
    public void NeitherTierBlessesAnOverflowingTwoBindingBody(
        string typeName, string body, string filter, string claim, ProofDischargeEngine.Outcome proof)
    {
        if (typeName == "Decimal") body = "(" + body + ").toDecimalExact()";
        var source = $@"
module T

pure Compute(a: {typeName}, b: {typeName}): {typeName}
  verify ""concrete"" {{ (0, 0) == 0 }}
  verify ""bounded"" forall (a, b) where {filter} {{
    {claim}
  }}
{{
  return {body};
}}
";
        var sampled = Sample(source);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);
        Assert.Contains(typeName == "Decimal" ? "non-representable conversion" : "arithmetic overflow", sampled.Detail, System.StringComparison.Ordinal);

        AssertTheProofDoesNotBlessIt(Discharge(source), proof, DefectFor(typeName));
    }

    /// <summary>
    /// Three bindings, where the overflow needs coordinates on the FIRST and
    /// the THIRD. A scheme that ties each binding's offset to its position
    /// leaves those two on multiples of one stride, so <c>(Max, *, Min)</c> is
    /// never drawn and this reports <c>Verified</c> beside a declining
    /// proof. The middle binding takes no part in the body, which is what makes
    /// the pair non-adjacent.
    /// </summary>
    [Theory]
    [InlineData("Decimal", "a - c", ProofDischargeEngine.Outcome.Failed)]
    [InlineData("Integer", "a - c", ProofDischargeEngine.Outcome.Failed)]
    public void NeitherTierBlessesAnOverflowingThreeBindingBody(string typeName, string body, ProofDischargeEngine.Outcome proof)
    {
        if (typeName == "Decimal") body = "(" + body + ").toDecimalExact()";
        var source = $@"
module T

pure Compute(a: {typeName}, b: {typeName}, c: {typeName}): {typeName}
  verify ""concrete"" {{ (0, 0, 0) == 0 }}
  verify ""identity"" forall (a, b, c) {{
    (a, b, c) == {body}
  }}
{{
  return {body};
}}
";
        var sampled = Sample(source, caseCount: ConjectureSampler.DefaultCaseCount);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);
        Assert.Contains(typeName == "Decimal" ? "non-representable conversion" : "arithmetic overflow", sampled.Detail, System.StringComparison.Ordinal);

        AssertTheProofDoesNotBlessIt(Discharge(source), proof, DefectFor(typeName));
    }

    /// <summary>
    /// A refined alias narrows the type, so the base extremes are all excluded
    /// and the alias's OWN bounds are the only edges left. Drawing them is what
    /// keeps the tiers together on the shape the reference teaches as the
    /// remedy: the proof tier states the alias's bound as an antecedent and
    /// finds the counter-example at its edge, and the sampler must reach the
    /// same edge to find it too.
    /// </summary>
    [Fact]
    public void ARefinedAliasDrawsItsOwnExtremes()
    {
        const string source = @"
module T

error AmountError {
  OutOfRange
}

type Amount: Decimal
  check value >= -1000000.0 && value <= 1000000.0 rejects AmountError.OutOfRange

pure Sum(a: Amount, b: Amount): Rational
  verify ""concrete"" { (1.0, 2.0) == 3.0 }
  verify ""the sum stays inside the alias"" forall (a, b) {
    (a, b) <= 1000000.0
  }
{
  return a + b;
}
";
        var sampled = Sample(source);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);

        var proved = Discharge(source);
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, proved.Outcome);
    }

    /// <summary>
    /// The coordinate crossing, read off the index function rather than through
    /// a fixture, so the property is stated once instead of sampled. Over a
    /// table of <c>n</c> boundaries, <c>k</c> bindings reach every ordered
    /// <c>k</c>-tuple of the non-zero ones for <c>k</c> up to
    /// <see cref="ConjectureSampler.MaxCrossedBindings"/>, with the all-zero
    /// case beside them.
    /// <para>
    /// The binding count is the axis, so it is crossed rather than measured at
    /// one value: a scheme that ties the bindings' offsets to one another
    /// passes at <c>k = 2</c> and fails here at <c>k = 3</c>, which is where
    /// the previous one lost <c>(Max, *, Min)</c>.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(1, 5)]
    [InlineData(1, 11)]
    [InlineData(2, 5)]
    [InlineData(2, 7)]
    [InlineData(2, 11)]
    [InlineData(3, 5)]
    [InlineData(3, 7)]
    public void EveryTupleOfBoundaries_IsReached(int bindings, int count)
    {
        var drawn = new HashSet<string>(StringComparer.Ordinal);
        var radix = count - 1;
        for (var caseIdx = 0; ; caseIdx++)
        {
            var first = ConjectureSampler.BoundaryIndex(caseIdx, 0, bindings, count, radix);
            if (first is null) break;
            drawn.Add(string.Join(
                ",",
                Enumerable.Range(0, bindings).Select(
                    b => ConjectureSampler.BoundaryIndex(caseIdx, b, bindings, count, radix)!.Value)));
        }

        Assert.Equal(Tuples(bindings, count), drawn);
    }

    /// <summary>
    /// Bindings whose tables are DIFFERENT SIZES are crossed too. A `Decimal`
    /// beside an `Integer` is the ordinary case — eleven boundaries beside
    /// seven — and a per-binding radix would put the two on different clocks,
    /// so a pair needing the wide table's far coordinate and the narrow one's
    /// extreme would never be drawn.
    /// <para>
    /// The schedule takes ONE radix, the widest table's, and a narrower table
    /// wraps inside it. This asserts the whole Cartesian product over the two
    /// tables' own index ranges, in both orders, so neither position is the
    /// privileged one.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(11, 7)]
    [InlineData(7, 11)]
    [InlineData(5, 11)]
    [InlineData(3, 7)]
    public void EveryPairOverDifferentlySizedTables_IsReached(int countA, int countB)
    {
        var radix = Math.Max(countA - 1, countB - 1);
        var drawn = new HashSet<(int A, int B)>();
        for (var caseIdx = 1; ; caseIdx++)
        {
            var a = ConjectureSampler.BoundaryIndex(caseIdx, 0, 2, countA, radix);
            var b = ConjectureSampler.BoundaryIndex(caseIdx, 1, 2, countB, radix);
            if (a is null || b is null) break;
            drawn.Add((a.Value, b.Value));
        }

        var expected = new HashSet<(int A, int B)>();
        for (var a = 1; a < countA; a++)
            for (var b = 1; b < countB; b++)
                expected.Add((a, b));

        Assert.Equal(expected, drawn);
    }

    /// <summary>
    /// The independent sweep digits go to the WIDEST tables, not to the
    /// leftmost bindings. <see cref="ConjectureSampler.MaxCrossedBindings"/>
    /// caps how many bindings get one, and a narrow table spends a whole digit
    /// on a factor of two, so three `Boolean` bindings standing in front of two
    /// `Integer` ones would take every digit and leave the numbers holding one
    /// coordinate for the entire phase.
    /// <para>
    /// Measured through the shipped pipeline rather than off the index
    /// function, because the mapping from a binding's POSITION to its
    /// coordinate is what this asserts, and only the sampler owns it. The two
    /// `Integer` bindings' difference overflows at the width; the proof tier
    /// fails that at Z3's input, and the sampler must reach the pair rather
    /// than reporting a clean run.
    /// </para>
    /// </summary>
    [Fact]
    public void TheWidestTables_TakeTheCrossedCoordinates()
    {
        const string source = @"
module T

pure Gap(p: Boolean, q: Boolean, r: Boolean, a: Integer, b: Integer): Integer
  verify ""concrete"" { (true, true, true, 1, 0) == 1 }
  verify ""the difference is the difference"" forall (p, q, r, a, b) {
    (p, q, r, a, b) == a - b
  }
{
  return a - b;
}
";
        var sampled = Sample(source, caseCount: ConjectureSampler.DefaultCaseCount);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);
        Assert.Contains("arithmetic overflow", sampled.Detail, StringComparison.Ordinal);

        ReachableDefect.IsFailedByZ3(Discharge(source), DefectKind.ArithmeticOverflow);
    }

    /// <summary>
    /// Every pair of a numeric boundary and a COIN is reached inside the
    /// deterministic phase. A `Boolean` carries no magnitude, so its table is
    /// written out — and it repeats `false` at the smoke position precisely so
    /// that both of its values take crossed coordinates.
    /// <para>
    /// Without the repeat, `true` would hold the only non-zero slot and a claim
    /// false at `(Decimal.Max, true)` would rest on the random arm's coin
    /// landing right. Stated as a property over the index function, so it holds
    /// for every seed rather than for the one a fixture happened to draw.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(NumericGeneratedTypes))]
    public void EveryPairOfABoundaryAndACoin_IsReached(string typeName)
    {
        var numeric = ConjectureSampler.BoundariesFor(typeName);
        var coins = ConjectureSampler.BoundariesFor("Boolean");
        Assert.NotEmpty(numeric);
        Assert.NotEmpty(coins);

        var radix = Math.Max(numeric.Count - 1, coins.Count - 1);
        var drawn = new HashSet<(int Boundary, object Coin)>();
        for (var caseIdx = 0; ; caseIdx++)
        {
            var n = ConjectureSampler.BoundaryIndex(caseIdx, 0, 2, numeric.Count, radix);
            var c = ConjectureSampler.BoundaryIndex(caseIdx, 1, 2, coins.Count, radix);
            if (n is null || c is null) break;
            drawn.Add((n.Value, coins[c.Value]));
        }

        // Every non-zero boundary, against both coin values. Index 0 is the
        // all-zero smoke case, which is one pair by construction.
        var expected = new HashSet<(int Boundary, object Coin)> { (0, false) };
        for (var i = 1; i < numeric.Count; i++)
        {
            expected.Add((i, false));
            expected.Add((i, true));
        }

        Assert.Equal(expected, drawn);
    }

    /// <summary>
    /// The same property through the shipped pipeline, over twelve seeds. A
    /// claim false only at `(Decimal.Max, true)` is the shape the coin pairing
    /// exists for: the deterministic phase must find it whatever the random arm
    /// does, so every seed reports `Failed`.
    /// <para>Twelve rather than one, because a single seed cannot tell a
    /// deterministic draw from a lucky coin — which is exactly the reading this
    /// pins against.</para>
    /// </summary>
    [Theory]
    [InlineData("Decimal", "79228162514264337593543950335.0", "0.0")]
    [InlineData("Integer", "9223372036854775807", "0")]
    public void AClaimFalseOnlyAtAnExtremeAndACoin_IsCaughtAtEverySeed(
        string typeName, string extreme, string zero)
    {
        var source = $@"
module T

pure Pick(a: {typeName}, p: Boolean): {typeName}
  verify ""concrete"" {{ ({zero}, true) == {zero} }}
  verify ""below the extreme"" forall (a, p) {{
    (a, p) < {extreme}
  }}
{{
  return if (p) {{ a }} else {{ {zero} }};
}}
";
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var r = Sample(source, seed, ConjectureSampler.DefaultCaseCount);
            Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        }
    }

    /// <summary>
    /// A STRICT alias bound admits the adjacent representable value and nothing
    /// between, so that value is the edge the generator has to draw.
    /// `value &lt; 1.0` admits `0.9999999999999999999999999999`; a whole-unit
    /// step from the named literal lands on `0.0`, which is inside the domain
    /// but is not its edge, and the random arm draws fractions with
    /// denominators up to sixteen, so nothing else reaches it either.
    /// <para>The claim below is false ONLY at that value, so a run that
    /// evaluates any case and reports `Verified` proves the generator missed
    /// it. Its `Integer` twin is the control: there the unit step and the
    /// adjacent value are the same, so the row measures that the second step
    /// costs nothing where a type has no finer one.</para>
    ///
    /// <para>The MAGNITUDE is an axis of its own, because a `Decimal` keeps a
    /// fixed number of significant digits: the type's finest step is absorbed
    /// near a larger value, so `100.0 - 10⁻²⁸` is `100.0` again and the legal
    /// predecessor is `99.99999999999999999999999999`. The step is widened
    /// until it moves the value, and the rows below cross three magnitudes to
    /// say so.</para>
    /// </summary>
    [Theory]
    [InlineData("Decimal", "value >= 0.0 && value < 1.0", "0.5", "0.9999999999999999999999999999")]
    [InlineData("Decimal", "value >= 0.0 && value < 100.0", "50.0", "99.99999999999999999999999999")]
    [InlineData("Decimal", "value >= 0.0 && value < 1000000.0", "50.0", "999999.9999999999999999999999")]
    [InlineData("Integer", "value >= 0 && value < 10", "5", "9")]
    public void AStrictAliasBound_DrawsTheAdjacentValue(
        string baseType, string check, string inside, string edge)
    {
        var source = $@"
module T

error EdgeError {{
  OutOfRange
}}

type Narrow: {baseType}
  check {check} rejects EdgeError.OutOfRange

pure Id(n: Narrow): {baseType}
  verify ""concrete"" {{ ({inside}) == {inside} }}
  verify ""never the top edge"" forall (n) {{
    (n) != {edge}
  }}
{{
  return n;
}}
";
        var sampled = Sample(source, caseCount: ConjectureSampler.DefaultCaseCount);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);
        Assert.Contains(edge, sampled.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// A phase length past <c>int</c> SATURATES rather than wrapping. A refined
    /// alias can name enough literals to push a three-binding radix past 1290,
    /// where <c>radix³</c> leaves the type — and a negative length fails twice
    /// in the same direction: every case after the smoke case falls to the
    /// random arm, AND the truncation note is suppressed because the length
    /// reads as shorter than the budget. The run would report a completed sweep
    /// it never drew.
    /// <para>One case is enough to see it: with a wrapping multiply the phase
    /// is negative, so case 1 is already past its end and the index function
    /// answers <c>null</c>.</para>
    /// </summary>
    [Fact]
    public void APhaseLongerThanTheIntRange_Saturates_RatherThanWrapping()
    {
        Assert.NotNull(ConjectureSampler.BoundaryIndex(
            caseIdx: 1, crossedRank: 0, crossedCount: 3, count: 2, sweepRadix: 2000));
    }

    /// <summary>
    /// A boundary phase longer than the run's case budget SAYS SO. A refined
    /// `Decimal` alias naming two bounds carries twenty-one boundaries, whose
    /// pair phase is 401 cases against a default budget of 200, so the promise
    /// "every ordered pair is drawn" does not hold for that run — and a silent
    /// truncation reads exactly like a completed sweep.
    /// <para>The WHOLE note is asserted, both numbers and the nouns between
    /// them. The note counts cases of the PHASE, and the row's own
    /// `sampled N cases` counts the samples the claim was evaluated on — a
    /// filter can exclude or reject any of them, so the two differ, and a
    /// reader who took the phase number for coverage would be reading the
    /// schedule as the measurement. A substring match on the marker alone
    /// cannot see that.</para>
    /// <para>The control is the same claim over one binding, whose phase fits:
    /// it carries no note, so the note tracks the budget rather than the alias.
    /// </para>
    /// </summary>
    [Fact]
    public void ABoundaryPhaseTheBudgetCutsShort_SaysSo()
    {
        const string pair = @"
module T

error AmountError { OutOfRange }

type Amount: Decimal
  check value >= -1000000.0 && value <= 1000000.0 rejects AmountError.OutOfRange

pure Add(a: Amount, b: Amount): Rational
  verify ""concrete"" { (1.0, 2.0) == 3.0 }
  verify ""commutes"" forall (a, b) {
    (a, b) == b + a
  }
{
  return a + b;
}
";
        var truncated = Sample(pair, caseCount: ConjectureSampler.DefaultCaseCount);
        Assert.Equal(ConjectureSampler.Outcome.Verified, truncated.Outcome);
        Assert.Contains(
            "; boundary sweep did not finish — the phase is 401 case(s) and this run "
            + "reached 200, so some boundary tuples were never drawn",
            truncated.Detail,
            StringComparison.Ordinal);
        // The samples the claim was evaluated on are the row's other number,
        // and they are FEWER: the alias rejects most of the drawn indices.
        Assert.Contains(
            $"sampled {truncated.CasesRun} cases", truncated.Detail, StringComparison.Ordinal);
        Assert.True(
            truncated.CasesRun < ConjectureSampler.DefaultCaseCount,
            "the fixture is chosen so the two numbers differ; if they stop differing the "
            + "note's two nouns can no longer be told apart by a reader");

        const string single = @"
module T

error AmountError { OutOfRange }

type Amount: Decimal
  check value >= -1000000.0 && value <= 1000000.0 rejects AmountError.OutOfRange

pure Id(a: Amount): Rational
  verify ""concrete"" { (1.0) == 1.0 }
  verify ""identity"" forall (a) {
    (a) == a + 0.0
  }
{
  return a;
}
";
        var complete = Sample(single, caseCount: ConjectureSampler.DefaultCaseCount);
        Assert.Equal(ConjectureSampler.Outcome.Verified, complete.Outcome);
        Assert.DoesNotContain(
            "boundary sweep did not finish", complete.Detail, StringComparison.Ordinal);
    }

    /// <summary>The numeric half of the generator's own population, taken the
    /// same way <see cref="EveryNumericGeneratedType_IsPinnedAbove"/> takes it:
    /// a type whose random arm draws a NUMBER. Derived rather than listed, so a
    /// type added to the generator is crossed with a coin without an edit
    /// here — an enumerated axis stops seeing the case it was written to
    /// see.</summary>
    public static TheoryData<string> NumericGeneratedTypes()
    {
        var data = new TheoryData<string>();
        foreach (var typeName in ConjectureSampler.GeneratedTypeNames)
        {
            if (RandomDraw(typeName) is not bool) data.Add(typeName);
        }
        return data;
    }

    /// <summary>Every ordered tuple over the non-zero boundaries, plus the
    /// all-zero smoke case — built by construction, so the expected side of the
    /// comparison shares no source with the index function.</summary>
    private static HashSet<string> Tuples(int bindings, int count)
    {
        var expected = new HashSet<string>(StringComparer.Ordinal)
        {
            string.Join(",", Enumerable.Repeat("0", bindings)),
        };
        var current = new int[bindings];
        void Fill(int position)
        {
            if (position == bindings)
            {
                expected.Add(string.Join(",", current));
                return;
            }
            for (var value = 1; value < count; value++)
            {
                current[position] = value;
                Fill(position + 1);
            }
        }
        Fill(0);
        return expected;
    }

    /// <summary>
    /// Past <see cref="ConjectureSampler.MaxCrossedBindings"/> the enumeration
    /// covers a SUB-CUBE, and the limit is stated here rather than left for a
    /// reader to discover: a fourth binding repeats the first's coordinate, so
    /// the phase does not grow to <c>(n-1)⁴</c> cases.
    /// </summary>
    [Fact]
    public void PastTheCrossedBindings_TheEnumerationRepeatsTheFirstCoordinate()
    {
        const int count = 5;
        for (var caseIdx = 1; ; caseIdx++)
        {
            var first = ConjectureSampler.BoundaryIndex(caseIdx, 0, 4, count, count - 1);
            if (first is null) break;
            Assert.Equal(first, ConjectureSampler.BoundaryIndex(caseIdx, 3, 4, count, count - 1));
        }
    }

    /// <summary>
    /// The WHOLE derived set per numeric type, over the population the
    /// generator itself declares rather than a list beside it. The sets are
    /// DERIVED from each type's range model, so a numeric type added to the
    /// generator cannot be silently clamped again — the regression ADR-0009
    /// exists to prevent. Asserting only the ends would let the derivation lose
    /// the square-overflow magnitude or the scale extreme — the two rows that
    /// make a two-operand body and a rounding claim reachable — without
    /// reddening anything.
    /// </summary>
    [Theory]
    [MemberData(nameof(DerivedBoundaries))]
    public void EveryGeneratedNumericType_DrawsItsDerivedSet(string typeName, object[] expected)
    {
        Assert.Equal(expected, ConjectureSampler.BoundariesFor(typeName));
    }

    public static TheoryData<string, object[]> DerivedBoundaries()
    {
        var data = new TheoryData<string, object[]>();
        foreach (var (typeName, expected) in ExpectedSets) data.Add(typeName, expected);
        return data;
    }

    /// <summary>The expected set per numeric type, written out so the expected
    /// side shares no source with the derivation: zero, the unit, the ends, the
    /// magnitude whose square leaves the range, and — for a fractional type — a
    /// half and the smallest magnitude the type can hold.
    /// <para>One owner, read by the theory above and by the population gate
    /// below, so a type can be neither pinned without being generated nor
    /// generated without being pinned.</para></summary>
    private static readonly IReadOnlyDictionary<string, object[]> ExpectedSets =
        BuildExpectedSets();

    private static Dictionary<string, object[]> BuildExpectedSets()
    {
        static object[] Whole(long min, long max, long root) =>
        [
            (BigInteger)0, (BigInteger)1, (BigInteger)(-1),
            (BigInteger)max, (BigInteger)min, (BigInteger)root, (BigInteger)(-root),
        ];

        return new Dictionary<string, object[]>(StringComparer.Ordinal)
        {
            ["Integer"] = Whole(long.MinValue, long.MaxValue, 10_000_000_000L),
            ["Rational"] =
            [
                new Trulic.Runtime.Rational(0), new Trulic.Runtime.Rational(1, 3),
                new Trulic.Runtime.Rational(-1, 3), new Trulic.Runtime.Rational(1, 1000003),
                new Trulic.Runtime.Rational(-1, 1000003), new Trulic.Runtime.Rational(BigInteger.Pow(10, 50)), new Trulic.Runtime.Rational(1000), new Trulic.Runtime.Rational(-1000),
            ],
            ["Decimal"] =
            [
                0m, 1m, -1m,
                SmtTypeMapping.DecimalCoefficientBound, -SmtTypeMapping.DecimalCoefficientBound,
                1000000000000000m, -1000000000000000m,
                0.5m, -0.5m,
                0.0000000000000000000000000001m, -0.0000000000000000000000000001m,
            ],
        };
    }

    /// <summary>Every name the generator declares is a name it can draw, past
    /// the boundary phase as well as inside it. The random arm is asserted on
    /// its own rather than merged with the boundary set, because a merged
    /// assertion cannot fail for either half; what each type's boundary set
    /// holds is <see cref="ConjectureSampler.BoundariesFor"/>'s to say and is
    /// asserted above.</summary>
    [Fact]
    public void EveryGeneratedTypeName_HasARandomArm()
    {
        Assert.NotEmpty(ConjectureSampler.GeneratedTypeNames);
        foreach (var typeName in ConjectureSampler.GeneratedTypeNames)
        {
            Assert.NotNull(RandomDraw(typeName));
        }
    }

    /// <summary>
    /// The theory's population is the generator's own, taken twice and
    /// compared. A type whose random arm draws a NUMBER must carry a derived
    /// boundary set and a row above; without this the derivation has a
    /// denominator of its own, and a numeric generator added with no domain
    /// model draws nothing but the ±1024 random window — the clamp ADR-0009
    /// removed, arriving with every gate green.
    /// </summary>
    [Fact]
    public void EveryNumericGeneratedType_IsPinnedAbove()
    {
        var numeric = ConjectureSampler.GeneratedTypeNames
            .Where(t => RandomDraw(t) is not bool)
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(numeric);
        foreach (var typeName in numeric)
        {
            Assert.NotEmpty(ConjectureSampler.BoundariesFor(typeName));
        }

        Assert.Equal(numeric, ExpectedSets.Keys.OrderBy(t => t, StringComparer.Ordinal));
    }

    [Fact]
    public void DecimalRandomDraw_ConstructsAnExactCoefficientAndScale()
    {
        Assert.Equal(0.001m, ConjectureSampler.Draw("Decimal", [], new CoefficientAndScaleRandom(),
            caseIdx: 100_000, crossedRank: 0, crossedCount: 1, sweepRadix: 1));
    }

    private sealed class CoefficientAndScaleRandom : Random
    {
        public override int Next(int minValue, int maxValue) => minValue < 0 ? 1 : 3;
    }

    /// <summary>A draw past the boundary phase, which is the random arm.</summary>
    private static object RandomDraw(string typeName) =>
        ConjectureSampler.Draw(
            typeName,
            ConjectureSampler.BoundariesFor(typeName),
            new Random(1),
            caseIdx: 100_000,
            crossedRank: 0,
            crossedCount: 1,
            sweepRadix: 1);
}
