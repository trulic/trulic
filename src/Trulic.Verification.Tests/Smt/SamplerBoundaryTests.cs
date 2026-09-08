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
    private static ConjectureSampler.Result Sample(string source, ulong seed = 0xC0FFEE)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ConjectureBlocks.Count > 0);
        return ConjectureSampler.Sample(fn.ConjectureBlocks[0], fn, module, seed, caseCount: 50);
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
    /// The coordinate crossing, read off the index function rather than through
    /// a fixture, so the property is stated once instead of sampled. Over a
    /// table of <c>n</c> boundaries, two bindings reach every ordered pair of
    /// the non-zero ones, the all-zero case included — and a single binding
    /// takes one pass, which is the stream it had.
    /// </summary>
    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(11)]
    public void TwoBindings_ReachEveryOrderedPairOfBoundaries(int count)
    {
        var pairs = new HashSet<(int, int)>();
        for (var caseIdx = 0; ; caseIdx++)
        {
            var first = ConjectureSampler.BoundaryIndex(caseIdx, 0, 2, count);
            if (first is null) break;
            var second = ConjectureSampler.BoundaryIndex(caseIdx, 1, 2, count);
            pairs.Add((first.Value, second!.Value));
        }

        var expected = new HashSet<(int, int)> { (0, 0) };
        for (var i = 1; i < count; i++)
            for (var j = 1; j < count; j++)
                expected.Add((i, j));

        Assert.Equal(expected, pairs);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(11)]
    public void OneBinding_TakesOnePassOverTheTable(int count)
    {
        var drawn = new List<int>();
        for (var caseIdx = 0; ; caseIdx++)
        {
            var index = ConjectureSampler.BoundaryIndex(caseIdx, 0, 1, count);
            if (index is null) break;
            drawn.Add(index.Value);
        }

        Assert.Equal(Enumerable.Range(0, count), drawn);
    }

    /// <summary>
    /// The boundary sets are DERIVED from each type's range model, so a numeric
    /// type added to the generator cannot be silently clamped again — the
    /// regression ADR-0009 exists to prevent. This asserts the derivation over
    /// the population the generator itself declares, rather than over a list
    /// beside it.
    /// </summary>
    [Fact]
    public void EveryGeneratedNumericType_CarriesItsOwnExtremes()
    {
        var extremes = new Dictionary<string, (object Min, object Max)>(StringComparer.Ordinal)
        {
            ["Integer"] = ((BigInteger)long.MinValue, (BigInteger)long.MaxValue),
            ["Int64"] = ((BigInteger)long.MinValue, (BigInteger)long.MaxValue),
            ["Int32"] = ((BigInteger)int.MinValue, (BigInteger)int.MaxValue),
            ["Decimal"] = (-SmtTypeMapping.DecimalCoefficientBound, SmtTypeMapping.DecimalCoefficientBound),
        };

        foreach (var typeName in ConjectureSampler.GeneratedTypeNames)
        {
            // `Boolean` has no range and needs none: both of its values are
            // drawn on every case.
            if (!extremes.TryGetValue(typeName, out var ends)) continue;

            var drawn = DrawnBoundaries(typeName);
            Assert.Contains(ends.Min, drawn);
            Assert.Contains(ends.Max, drawn);
            Assert.Contains(drawn, v => IsZero(v));
        }
    }

    /// <summary>Every name the generator declares is a name it can draw. A name
    /// in the declared population with no arm reaches the <c>InvalidOperationException</c>
    /// the generator throws for an unknown type, and this is where that shows.</summary>
    [Fact]
    public void EveryGeneratedTypeName_HasAGenerator()
    {
        foreach (var typeName in ConjectureSampler.GeneratedTypeNames)
        {
            Assert.NotEmpty(DrawnBoundaries(typeName).Concat([RandomDraw(typeName)]));
        }
    }

    private static IReadOnlyList<object> DrawnBoundaries(string typeName) =>
        ConjectureSampler.BoundariesFor(typeName);

    /// <summary>A draw past the boundary phase, which is the random arm.</summary>
    private static object RandomDraw(string typeName) =>
        ConjectureSampler.Draw(typeName, new Random(1), caseIdx: 10_000, bindingIdx: 0, bindingCount: 1);

    private static bool IsZero(object value) =>
        value switch { BigInteger b => b.IsZero, decimal d => d == 0m, _ => false };
}
