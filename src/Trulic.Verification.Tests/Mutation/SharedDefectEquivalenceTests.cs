using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

public class SharedDefectEquivalenceTests
{
    private static ParsedModule Parse(string body) => TrulicParser.Parse($$"""
        module Probe.SharedDefects
        pure Compute(n: Integer): Integer
        {
          {{body}}

          verify "zero" { (0) == 0 }
        }
        """);

    private static EquivalenceAssessment Compare(string originalBody, string candidateBody)
    {
        var original = Parse(originalBody);
        var candidate = Parse(candidateBody);
        return Compare(original, candidate);
    }

    private static EquivalenceAssessment Compare(ParsedModule original, ParsedModule candidate)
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
            {
              BODY

              verify "zero" { (0) == 0 }
              verify "bound" { (9223372036854775807) rejects Fault.Outside }
            }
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
            {
              return n + 1

              verify "safe" { (0) == 1 }
              verify "bound" { (9223372036854775807) rejects Fault.Outside }
            }
            pure Compute(n: Integer): Integer
              rejects Fault
            {
              return Guard(n) - 1

              verify "safe" { (0) == 0 }
              verify "bound" { (9223372036854775807) rejects Fault.Outside }
            }
            """);
        Assert.Equal(EquivalenceAssessment.Proved(), Compare(module, module));
    }

    [Fact]
    public void DecimalDivision_ProducesAnExactRational()
    {
        var module = TrulicParser.Parse("""
            module Probe.SharedPrecision
            pure Compute(n: Decimal): Rational
            {
              return n / 3.0

              verify "zero" { (0.0) == 0.0 }
            }
            """);
        var result = Compare(module, module);
        Assert.Equal(EquivalenceVerdict.Proved, result.Verdict);
        Assert.Null(result.DiagnosticCode);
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
            {
              if (n < 0) { return 0 - n } return n

              verify "signs" {
                (-1) == 1
                (0) == 0
                (1) == 1
              }
            }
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
    public void OrdinaryForall_StillFailsOnSharedOverflow()
    {
        var module = TrulicParser.Parse("""
            module Probe.OrdinaryDefects
            pure Compute(n: Integer): Integer
            {
              return (n + 1) - 1

              verify "zero" { (0) == 0 }
              verify "identity" forall (n) { (n) == (n + 1) - 1 }
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var hir = HirBinder.Bind(module, [module]);
        var function = Assert.Single(hir.DeclarationsOf<BoundFunctionDecl>());
        var result = ProofDischargeEngine.Discharge(Assert.Single(function.Forall), function, hir);
        Trulic.Verification.Tests.Smt.ReachableDefect.IsFailedByZ3(result, DefectKind.ArithmeticOverflow);
    }
}
