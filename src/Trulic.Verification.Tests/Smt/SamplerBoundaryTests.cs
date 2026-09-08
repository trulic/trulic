using System.Linq;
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
}
