using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

public class SharedDefectEquivalenceTests
{
    private static ModuleDecl Parse(string body) => TrulicParser.Parse($$"""
        module Probe.SharedDefects
        pure Compute(n: Integer): Integer
          verify "zero" { (0) == 0 }
        {
          {{body}}
        }
        """);

    private static EquivalenceAssessment Compare(string originalBody, string candidateBody)
    {
        var original = Parse(originalBody);
        var candidate = Parse(candidateBody);
        return Compare(original, candidate);
    }

    private static EquivalenceAssessment Compare(ModuleDecl original, ModuleDecl candidate)
    {
        foreach (var module in new[] { original, candidate })
            Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
                diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var variant = new MutationVariant(candidate, original.Name + ".Compute",
            MutationOp.RelationalSwap, new SourceLocation(3, 3), null, "original", "candidate");
        return new SmtEquivalenceProver().Check(original, [original], variant, default);
    }

    [Fact]
    public void UnreachableOverflow_DoesNotCreateAFaultDomain()
    {
        Assert.Equal(EquivalenceAssessment.Proved(), Compare(
            "if (n < 0) { return (n + 1) - 1; } return n;", "return n;"));
    }

    [Fact]
    public void Equivalence_QuantifiesOnlyDeclaredRuntimeInputs()
    {
        Assert.Equal(EquivalenceAssessment.Proved(), Compare(
            "if (n > 9223372036854775807) { return 1; } return 0;", "return 0;"));
    }

    [Theory]
    [InlineData("n < 9223372036854775807", "return (n + 1) - 1;", "return n;", "Proved", null)]
    [InlineData("n + 1 > n", "return n;", "return n;", "Refused", "TRULIC3016")]
    public void OwnChecks_RestrictTheBodyButDoNotExcuseTheirOwnOverflow(
        string condition, string originalBody, string candidateBody, string verdict, string? code)
    {
        var template = $$"""
            module Probe.SharedCheck
            error Fault { Outside }
            pure Compute(n: Integer): Integer
              rejects Fault
              check {{condition}} rejects Fault.Outside
              verify "zero" { (0) == 0 }
              verify "bound" { (9223372036854775807) rejects Fault.Outside }
            { BODY }
            """;
        var result = Compare(TrulicParser.Parse(template.Replace("BODY", originalBody, StringComparison.Ordinal)),
            TrulicParser.Parse(template.Replace("BODY", candidateBody, StringComparison.Ordinal)));
        Assert.Equal(verdict, result.Verdict.ToString());
        Assert.Equal(code, result.DiagnosticCode);
    }

    [Fact]
    public void CalleeCheck_GuardsOnlyTheArithmeticAfterIt()
    {
        var module = TrulicParser.Parse("""
            module Probe.SharedCallee
            error Fault { Outside }
            pure Guard(n: Integer): Integer
              rejects Fault
              check n < 9223372036854775807 rejects Fault.Outside
              verify "safe" { (0) == 1 }
              verify "bound" { (9223372036854775807) rejects Fault.Outside }
            { return n + 1; }
            pure Compute(n: Integer): Integer
              rejects Fault
              verify "safe" { (0) == 0 }
              verify "bound" { (9223372036854775807) rejects Fault.Outside }
            { return Guard(n) - 1; }
            """);
        Assert.Equal(EquivalenceAssessment.Proved(), Compare(module, module));
    }

    [Fact]
    public void DecimalDivision_StillRefusesRatherThanClaimSharedRounding()
    {
        var module = TrulicParser.Parse("""
            module Probe.SharedPrecision
            pure Compute(n: Decimal): Decimal
              verify "zero" { (0.0) == 0.0 }
            { return n / 3.0; }
            """);
        var result = Compare(module, module);
        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal("TRULIC3006", result.DiagnosticCode);
    }

    [Fact]
    public void AbsSwap_ProvesDespiteSharedMinimumOverflow()
    {
        Assert.Equal(EquivalenceAssessment.Proved(), Compare(
            "if (n < 0) { return 0 - n; } return n;",
            "if (n <= 0) { return 0 - n; } return n;"));
    }

    [Theory]
    [InlineData("return (n + 1) - 1;", "return n;")]
    [InlineData("return n;", "return (n + 1) - 1;")]
    [InlineData("return (n + 1) - 1;", "return (n - 1) + 1;")]
    [InlineData("return (n + 1) - 1;", "return (n + 1) - 2;")]
    [InlineData("if (n > 0) { return (n + 1) - 1; } return n;", "if (n < 0) { return (n + 1) - 1; } return n;")]
    public void ChangedFaultDomainOrSuccessfulValue_IsDisproved(string original, string candidate)
    {
        var result = Compare(original, candidate);
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Null(result.DiagnosticCode);
        Assert.Null(result.Cause);
        Assert.NotNull(result.Witness);
    }

    [Fact]
    public void RuntimeMutationPipeline_ExcludesTheProvedAbsSwapFromTheDenominator()
    {
        var source = """
            module Probe.SharedAbs
            pure Abs(n: Integer): Integer
              verify "signs" {
                (-1) == 1
                (0) == 0
                (1) == 1
              }
            { if (n < 0) { return 0 - n; } return n; }
            """;
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var directory = Path.Combine(Path.GetTempPath(), "trulic-shared-defect-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Abs.trulic");
            File.WriteAllText(path, source);
            var baseline = MutationBaseline.Run([path]);
            Assert.True(baseline.IsOk);
            using var runner = new MutationRunner();
            var variants = runner.Run(baseline.Value).Variants.Where(v =>
                v.Variant.Op == MutationOp.RelationalSwap && v.Variant.Original == "<").ToArray();
            var variant = Assert.Single(variants);
            Assert.Equal(MutationVariantOutcome.EquivalentProved, variant.Outcome);
            Assert.Equal(EquivalenceAssessment.Proved(), variant.EquivalenceAssessment! with { Sampling = null });
            // The proof carries its cross-check (#1049): samples that agree.
            Assert.True(variant.EquivalenceAssessment.Sampling is { Limitation: null, Lost: 0, Compared: > 0 });
            Assert.False(variant.CountsInDenominator);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void OrdinaryForall_StillRefusesSharedOverflow()
    {
        var module = TrulicParser.Parse("""
            module Probe.OrdinaryDefects
            pure Compute(n: Integer): Integer
              verify "zero" { (0) == 0 }
              verify "identity" forall (n) { (n) == (n + 1) - 1 }
            { return (n + 1) - 1; }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var result = ProofDischargeEngine.Discharge(Assert.Single(function.ForallBlocks), function,
            module, ModuleAnalysis.Build(module));
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, result.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, result.Reason);
    }
}
