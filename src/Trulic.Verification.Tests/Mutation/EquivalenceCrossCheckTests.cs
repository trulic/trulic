using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// Z3's equivalence verdict on a mutation variant is checked against the
/// sampler's interpreter (#1049): a proof is sampled, and a disproof's input
/// is run. The seeded encoder fault encodes <c>*</c> as <c>+</c>, so Z3
/// answers wrongly and the run must catch it.
/// </summary>
public class EquivalenceCrossCheckTests
{
    private const string Source = """
        module Probe.EquivalenceCrossCheck
        error Fault { Negative }
        pure Compute(n: Integer): Integer
          rejects Fault
          check CHECK rejects Fault.Negative
          verify "five" { (5) == 10 }
          verify "negative" { (-1) rejects Fault.Negative }
        { BODY }
        """;

    private static EquivalenceAssessment Check(string original, string replacement,
        string check = "n >= 0", string? replacementCheck = null, string type = "Integer")
    {
        var module = TrulicParser.Parse(Source.Replace("Integer", type, StringComparison.Ordinal).Replace("CHECK", check, StringComparison.Ordinal)
            .Replace("BODY", original, StringComparison.Ordinal));
        var candidate = TrulicParser.Parse(Source.Replace("Integer", type, StringComparison.Ordinal).Replace("CHECK", replacementCheck ?? check, StringComparison.Ordinal)
            .Replace("BODY", replacement, StringComparison.Ordinal));
        foreach (var parsed in new[] { module, candidate })
            Assert.DoesNotContain(SemanticAnalyzer.Analyze([parsed]).Diagnostics,
                diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var variant = new MutationVariant(candidate, module.Name + ".Compute", MutationOp.ArgumentTransposition,
            new SourceLocation(8, 1), null, original, replacement);
        return new EquivalenceChecker().Check(module, [module], variant, CancellationToken.None);
    }

    [Fact]
    public void AProvedEquivalence_IsSampled_AndKeepsTheSamplesAsItsCrossCheck()
    {
        var result = Check("return n * 2;", "return n + n;");

        Assert.Equal(EquivalenceVerdict.Proved, result.Verdict);
        Assert.Null(result.DiagnosticCode);
        Assert.NotNull(result.Sampling);
        Assert.Null(result.Sampling.Limitation);
        Assert.Null(result.Sampling.ProverDiagnosticCode);
        Assert.True(result.Sampling.Compared > 0);
        Assert.Equal(0, result.Sampling.Lost);
    }

    [Fact]
    public void ADisproof_IsRunAtZ3sInput_AndTheRunConfirmsIt()
    {
        var result = Check("return n * 2;", "return n * 3;");

        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Null(result.DiagnosticCode);
        Assert.Null(result.Cause);
        Assert.NotNull(result.Witness);
    }

    [Fact]
    public void ACheckEditDisproof_RunsTheTwoConditions_AndTheRunConfirmsIt()
    {
        var result = Check("return n * 2;", "return n * 2;", check: "n >= 0", replacementCheck: "n > 0");

        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Null(result.DiagnosticCode);
        Assert.Null(result.Cause);
    }

    [Fact]
    public void ASeededFault_ThatProvesAFalseEquivalence_IsToldApartByTheRun_WithTrulic3024()
    {
        EquivalenceAssessment result;
        using (SmtExprEncoder.SeedMultiplyFault())
            result = Check("return n * 3;", "return n + 3;");

        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, result.DiagnosticCode);
        Assert.StartsWith("Z3 proved the variant equivalent, and the run tells it apart at ", result.Cause, StringComparison.Ordinal);
        Assert.NotNull(result.Sampling);
        Assert.EndsWith("== ___", result.Row, StringComparison.Ordinal);
    }

    [Fact]
    public void ASeededFault_ThatDisprovesATrueEquivalence_IsNotCountedAsToldApart_WithTrulic3024()
    {
        EquivalenceAssessment result;
        using (SmtExprEncoder.SeedMultiplyFault())
            result = Check("return n * 2;", "return n + n;");

        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, result.DiagnosticCode);
        Assert.StartsWith("Z3 found an input that tells the variant apart, and the run gives the same result for both there: n = ",
            result.Cause, StringComparison.Ordinal);
        Assert.NotNull(result.Witness);
    }

    [Theory]
    [InlineData("return n * 3;", "return n + 3;", "Disproved")]
    [InlineData("return n * 2;", "return n + n;", "Refused")]
    public void RationalEquivalence_KeepsMandatoryDisagreement(string original, string replacement, string expected)
    {
        EquivalenceAssessment result;
        using (SmtExprEncoder.SeedMultiplyFault())
            result = Check(original, replacement, type: "Rational");
        Assert.Equal(expected, result.Verdict.ToString());
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, result.DiagnosticCode);
        Assert.Equal(expected == "Disproved", result.Witness is not null);
    }
}
