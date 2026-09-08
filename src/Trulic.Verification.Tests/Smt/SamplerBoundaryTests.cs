using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Ast;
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
    private static ConjectureSampler.Result Sample(
        string source, ulong seed = 0xC0FFEE, int caseCount = 50)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ConjectureBlocks.Count > 0);
        return ConjectureSampler.Sample(fn.ConjectureBlocks[0], fn, module, seed, caseCount);
    }

    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ProofBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ProofBlocks[0], fn, module);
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

pure Id(x: Decimal): Decimal
  verify ""concrete"" {{ (1.0) == 1.0 }}
  conjecture ""identity"" forall (x) where {filter} {{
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
    [InlineData("Int64", "n == 9223372036854775807")]
    [InlineData("Int32", "n == 2147483647")]
    [InlineData("Int32", "n == -2147483648")]
    public void TheIntegerDraw_StillReachesItsWidth(string typeName, string filter)
    {
        var r = Sample($@"
module T

pure Id(n: {typeName}): {typeName}
  verify ""concrete"" {{ (0) == 0 }}
  conjecture ""identity"" forall (n) where {filter} {{
    (n) == n
  }}
{{
  return n;
}}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.InRange(r.CasesRun, 1, 50);
    }

    /// <summary>
    /// The point of the draw. Each body below is two operands — the shape a
    /// rule author writes — and each overflows somewhere in the type. The
    /// conjecture must find it, and the proof must decline to bless it: the two
    /// tiers agree that the claim is not `Verified`, which is the property #910
    /// asks the `Decimal` contract to hold across the tiers.
    /// <para>Before the widened draw every conjecture below reported
    /// <c>Verified</c> beside a <c>Refused</c> proof.</para>
    /// </summary>
    [Theory]
    [InlineData("Decimal", "a * a", "a >= 0.0", ">= 0.0")]
    [InlineData("Decimal", "a + a", "a >= 0.0", ">= 0.0")]
    [InlineData("Decimal", "a * 3.0", "a >= 0.0", ">= 0.0")]
    [InlineData("Decimal", "0.0 - a - a", "a <= 0.0", ">= 0.0")]
    [InlineData("Money", "a * a", "a >= 0.0", ">= 0.0")]
    public void BothTiersDeclineAnOverflowingDecimalBody(
        string typeName, string body, string filter, string claim)
    {
        var source = $@"
module T

type Money: Decimal

pure Compute(a: {typeName}): {typeName}
  verify ""concrete"" {{ (0.0) == 0.0 }}
  conjecture ""bounded"" forall (a) where {filter} {{
    (a) {claim}
  }}
  proof ""bounded"" forall (a) where {filter} {{
    (a) {claim}
  }}
{{
  return {body};
}}
";
        var sampled = Sample(source);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);
        Assert.Contains("arithmetic overflow", sampled.Detail, System.StringComparison.Ordinal);
        Assert.Contains("Decimal range", sampled.Detail, System.StringComparison.Ordinal);

        var proved = Discharge(source);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, proved.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, proved.Reason);
    }

    /// <summary>
    /// The other direction, so the widened draw is not a generator that fails
    /// everything: a bounded claim over the same body stays `Verified` in both
    /// tiers, and the boundary values the filter excludes cost it nothing.
    /// </summary>
    [Fact]
    public void BothTiersVerifyTheSameBodyOnceItIsBounded()
    {
        const string source = @"
module T

pure Square(a: Decimal): Decimal
  verify ""concrete"" { (2.0) == 4.0 }
  conjecture ""non-negative"" forall (a) where a >= 0.0 && a <= 1000.0 {
    (a) >= 0.0
  }
  proof ""non-negative"" forall (a) where a >= 0.0 && a <= 1000.0 {
    (a) >= 0.0
  }
{
  return a * a;
}
";
        Assert.Equal(ConjectureSampler.Outcome.Verified, Sample(source).Outcome);
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, Discharge(source).Outcome);
    }

    /// <summary>
    /// THE BINDING COUNT IS AN AXIS, because the interleave turns on it. A
    /// fixed per-binding offset can never put two bindings on two SAME-SIGN
    /// extremes, so a two-binding `a + b` drew `(Max, Min)` and never
    /// `(Max, Max)`, reported `Verified`, and disagreed with a `Refused` proof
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
    [InlineData("Decimal", "a + b", "b >= 0.0", "(a, b) >= a")]
    [InlineData("Decimal", "a * b", "a >= 0.0 && b >= 0.0", "(a, b) >= 0.0")]
    [InlineData("Integer", "a + b", "b >= 0", "(a, b) >= a")]
    [InlineData("Integer", "a * b", "a >= 0 && b >= 0", "(a, b) >= 0")]
    public void BothTiersDeclineAnOverflowingTwoBindingBody(
        string typeName, string body, string filter, string claim)
    {
        var source = $@"
module T

pure Compute(a: {typeName}, b: {typeName}): {typeName}
  verify ""concrete"" {{ (0, 0) == 0 }}
  conjecture ""bounded"" forall (a, b) where {filter} {{
    {claim}
  }}
  proof ""bounded"" forall (a, b) where {filter} {{
    {claim}
  }}
{{
  return {body};
}}
";
        var sampled = Sample(source);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);
        Assert.Contains("arithmetic overflow", sampled.Detail, System.StringComparison.Ordinal);

        var proved = Discharge(source);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, proved.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, proved.Reason);
    }

    /// <summary>
    /// Three bindings, where the overflow needs coordinates on the FIRST and
    /// the THIRD. A scheme that ties each binding's offset to its position
    /// leaves those two on multiples of one stride, so <c>(Max, *, Min)</c> is
    /// never drawn and this reports <c>Verified</c> beside a <c>Refused</c>
    /// proof. The middle binding takes no part in the body, which is what makes
    /// the pair non-adjacent.
    /// </summary>
    [Theory]
    [InlineData("Decimal", "a - c")]
    [InlineData("Integer", "a - c")]
    public void BothTiersDeclineAnOverflowingThreeBindingBody(string typeName, string body)
    {
        var source = $@"
module T

pure Compute(a: {typeName}, b: {typeName}, c: {typeName}): {typeName}
  verify ""concrete"" {{ (0, 0, 0) == 0 }}
  conjecture ""identity"" forall (a, b, c) {{
    (a, b, c) == {body}
  }}
  proof ""identity"" forall (a, b, c) {{
    (a, b, c) == {body}
  }}
{{
  return {body};
}}
";
        var sampled = Sample(source, caseCount: ConjectureSampler.DefaultCaseCount);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);
        Assert.Contains("arithmetic overflow", sampled.Detail, System.StringComparison.Ordinal);

        var proved = Discharge(source);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, proved.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, proved.Reason);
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

pure Sum(a: Amount, b: Amount): Decimal
  verify ""concrete"" { (1.0, 2.0) == 3.0 }
  conjecture ""the sum stays inside the alias"" forall (a, b) {
    (a, b) <= 1000000.0
  }
  proof ""the sum stays inside the alias"" forall (a, b) {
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
        for (var caseIdx = 0; ; caseIdx++)
        {
            var first = ConjectureSampler.BoundaryIndex(caseIdx, 0, bindings, count);
            if (first is null) break;
            drawn.Add(string.Join(
                ",",
                Enumerable.Range(0, bindings).Select(
                    b => ConjectureSampler.BoundaryIndex(caseIdx, b, bindings, count)!.Value)));
        }

        Assert.Equal(Tuples(bindings, count), drawn);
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
            var first = ConjectureSampler.BoundaryIndex(caseIdx, 0, 4, count);
            if (first is null) break;
            Assert.Equal(first, ConjectureSampler.BoundaryIndex(caseIdx, 3, 4, count));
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
        // Written out per type, so the expected side shares no source with the
        // derivation: zero, the unit, the ends, the magnitude whose square
        // leaves the range, and — for a fractional type — a half and the
        // smallest magnitude the type can hold.
        static object[] Whole(long min, long max, long root) =>
        [
            (BigInteger)0, (BigInteger)1, (BigInteger)(-1),
            (BigInteger)max, (BigInteger)min, (BigInteger)root, (BigInteger)(-root),
        ];

        return new TheoryData<string, object[]>
        {
            { "Integer", Whole(long.MinValue, long.MaxValue, 10_000_000_000L) },
            { "Int64", Whole(long.MinValue, long.MaxValue, 10_000_000_000L) },
            { "Int32", Whole(int.MinValue, int.MaxValue, 100_000L) },
            {
                "Decimal",
                [
                    0m, 1m, -1m,
                    SmtTypeMapping.DecimalCoefficientBound, -SmtTypeMapping.DecimalCoefficientBound,
                    1000000000000000m, -1000000000000000m,
                    0.5m, -0.5m,
                    0.0000000000000000000000000001m, -0.0000000000000000000000000001m,
                ]
            },
        };
    }

    /// <summary>Every name the generator declares is a name it can draw, past
    /// the boundary phase as well as inside it. `Boolean` carries no boundary
    /// set — both its values come from the random arm — so the two halves are
    /// asserted apart rather than merged into one that cannot fail.</summary>
    [Fact]
    public void EveryGeneratedTypeName_HasARandomArm()
    {
        Assert.NotEmpty(ConjectureSampler.GeneratedTypeNames);
        foreach (var typeName in ConjectureSampler.GeneratedTypeNames)
        {
            Assert.NotNull(RandomDraw(typeName));
        }
    }

    /// <summary>A draw past the boundary phase, which is the random arm.</summary>
    private static object RandomDraw(string typeName) =>
        ConjectureSampler.Draw(
            typeName,
            ConjectureSampler.BoundariesFor(typeName),
            new Random(1),
            caseIdx: 100_000,
            bindingIdx: 0,
            bindingCount: 1);
}
