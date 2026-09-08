using System;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The <c>Decimal</c> value bound the encoder assumes, and the discharge it
/// buys (#910).
/// <para>
/// The EXPECTED side is recomputed from the host type on every run, as
/// <c>TemporalDomainTests</c> does for the timeline. A hand-written
/// twenty-nine-digit number would pin whatever was typed the day it was typed.
/// </para>
/// </summary>
public class DecimalDomainTests
{
    [Theory]
    [InlineData("Decimal")]
    [InlineData("Money")]
    public void EveryRealEncodedName_CarriesTheHostRange(string typeName)
    {
        var domain = SmtTypeMapping.DecimalDomain(typeName);
        Assert.NotNull(domain);
        Assert.Equal(
            (decimal.MinValue, decimal.MaxValue),
            (domain!.Value.Min, domain.Value.Max));
    }

    /// <summary>A name off the Real sort carries no row: the bound is a fact
    /// about the representation, so it follows the sort the policy gives.</summary>
    [Theory]
    [InlineData("Integer")]
    [InlineData("Int32")]
    [InlineData("Boolean")]
    [InlineData("String")]
    [InlineData("Instant")]
    [InlineData("List")]
    public void EveryOtherName_CarriesNoDomain(string typeName) =>
        Assert.Null(SmtTypeMapping.DecimalDomain(typeName));

    /// <summary>The obligation range the encoder checks a Real result against
    /// is that same host range, under the name the hint prints.</summary>
    [Fact]
    public void TheObligationRange_IsTheHostRange_UnderTheDecimalName()
    {
        Assert.Equal(decimal.MinValue, SmtExprEncoder.DecimalRange.Min);
        Assert.Equal(decimal.MaxValue, SmtExprEncoder.DecimalRange.Max);
        Assert.Equal("Decimal", SmtExprEncoder.DecimalRange.Name);
    }

    /// <summary>
    /// The differential the bound buys. One claim, two domains: the product of
    /// two inputs the `where` clause bounds is inside the range and discharges,
    /// and the same product over the whole type is not and refuses. Without the
    /// obligation both answer <c>Verified</c>, which is the verdict this change
    /// retires.
    /// </summary>
    [Fact]
    public void TheBound_SeparatesAProvableProductFromAnUnprovableOne()
    {
        Assert.Equal(
            ProofDischargeEngine.Outcome.Verified,
            Discharge("where a >= 0.0 && a <= 1000.0").Outcome);
        Assert.Equal(
            ProofDischargeEngine.Outcome.Refused,
            Discharge("where a >= 0.0").Outcome);
    }

    private static ProofDischargeEngine.Result Discharge(string whereClause)
    {
        var module = TrulicParser.Parse($@"
module T

pure Square(a: Decimal): Decimal
  proof ""a square is never negative"" forall (a) {whereClause} {{
    (a) >= 0.0
  }}
{{
  return a * a;
}}
");
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ProofBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ProofBlocks[0], fn, module);
    }
}
