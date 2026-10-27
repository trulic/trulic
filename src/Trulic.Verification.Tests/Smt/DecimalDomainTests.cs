using System;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The <c>Decimal</c> value bound the encoder assumes, and the discharge it
/// buys (#910).
/// <para>
/// The direction here is the opposite of <c>TemporalDomainTests</c>', and the
/// reason is the word §3.1.4 uses. A timeline domain is INHERITED — it is
/// whatever the host type can represent — so that class recomputes the expected
/// side from the host and a drift in either reddens. The <c>Decimal</c> range is
/// GUARANTEED: it is <c>2⁹⁶ − 1</c>, derived from the model, and #910 asks for
/// "a guarantee Trulic would keep on a host whose native type differed". A test
/// that read both sides off <c>System.Decimal</c> could not fail on a host whose
/// range moved — it would move with it, in silence.
/// </para>
/// <para>
/// So the contract carries the number, one side of each comparison below is
/// computed rather than read off the constant, and the host is asserted to
/// AGREE. A host whose range parted company with the promise reddens
/// <see cref="TheHost_AgreesWithTheContract"/>, which is the check the guarantee
/// is worth stating for.
/// </para>
/// </summary>
public class DecimalDomainTests
{
    /// <summary>The bound as the MODEL gives it, computed rather than typed:
    /// <c>2⁹⁶ − 1</c>, the largest coefficient a <c>Decimal</c> holds.</summary>
    private static readonly decimal CoefficientBound =
        (decimal)(BigInteger.Pow(2, 96) - BigInteger.One);

    [Fact]
    public void Decimal_CarriesTheContractRange()
    {
        var domain = SmtTypeMapping.DecimalDomain("Decimal");
        Assert.NotNull(domain);
        Assert.Equal(
            (-CoefficientBound, CoefficientBound),
            (domain!.Value.Min, domain.Value.Max));
    }

    /// <summary>
    /// The guarantee, stated as a check the tree can fail. .NET's
    /// <c>decimal</c> is one implementation of §3.1.4's model, and this is where
    /// the toolchain asserts it satisfies the range half rather than defines it.
    /// A second host reaching the same statement is what #910 asks for.
    /// </summary>
    [Fact]
    public void TheHost_AgreesWithTheContract()
    {
        Assert.Equal(decimal.MaxValue, CoefficientBound);
        Assert.Equal(decimal.MinValue, -CoefficientBound);
        Assert.Equal(SmtTypeMapping.DecimalCoefficientBound, CoefficientBound);
    }

    /// <summary>A name off the Real sort carries no row: the bound is a fact
    /// about the representation, so it follows the sort the policy gives.</summary>
    [Theory]
    [InlineData("Integer")]
    [InlineData("Boolean")]
    [InlineData("String")]
    [InlineData("Instant")]
    [InlineData("List")]
    [InlineData("Money")]
    public void EveryOtherName_CarriesNoDomain(string typeName) =>
        Assert.Null(SmtTypeMapping.DecimalDomain(typeName));

    /// <summary>The obligation range the encoder checks a Real result against
    /// is that same contract range, under the name the hint prints.</summary>
    [Fact]
    public void TheObligationRange_IsTheContractRange_UnderTheDecimalName()
    {
        Assert.Equal(-CoefficientBound, SmtExprEncoder.DecimalRange.Min);
        Assert.Equal(CoefficientBound, SmtExprEncoder.DecimalRange.Max);
        Assert.Equal("Decimal", SmtExprEncoder.DecimalRange.Name);
    }

    /// <summary>The 29 digits every surface prints — §3.1.4's table, ADR-0009's
    /// note and the CHANGELOG — are the ones the model gives.</summary>
    [Fact]
    public void TheNumberEverySurfacePrints_IsTheOneTheModelGives() =>
        Assert.Equal(
            "79228162514264337593543950335",
            SmtExprEncoder.Numeral(CoefficientBound));

    /// <summary>
    /// The differential the bound buys. One claim, three domains: over the
    /// whole type the product leaves the range, a defect; under the `where`
    /// bound it stays inside the range, so no defect is reached, and it is
    /// refused only because a 28-digit input doubles past what a Decimal holds
    /// (#751); at one input it is exact and discharges. Without the range
    /// obligation the first answered <c>Verified</c>, which is the verdict this
    /// change retires.
    /// </summary>
    [Fact]
    public void TheBound_SeparatesAProvableProductFromAnUnprovableOne()
    {
        var unbounded = Discharge("where a >= 0.0");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, unbounded.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, unbounded.Reason);

        var bounded = Discharge("where a >= 0.0 && a <= 1000.0");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, bounded.Outcome);
        Assert.Equal(VerificationFailureReason.RefusedOperator, bounded.Reason);

        Assert.Equal(
            ProofDischargeEngine.Outcome.Verified,
            Discharge("where a == 1000.0").Outcome);
    }

    private static ProofDischargeEngine.Result Discharge(string whereClause)
    {
        var module = TrulicParser.Parse($@"
module T

pure Double(a: Decimal): Decimal
  verify ""a double is never negative"" forall (a) {whereClause} {{
    (a) >= 0.0
  }}
{{
  return a * 2;
}}
");
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
    }
}
