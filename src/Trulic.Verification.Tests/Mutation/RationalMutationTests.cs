using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

public class RationalMutationTests
{
    public static IEnumerable<object[]> ExistingGridPointMutants =>
        from type in SymbolTable.BuiltInTypeNames.Order(StringComparer.Ordinal)
        where Trulic.Compiler.Analysis.ConversionLatticePolicy.ConversionLatticePolicyFunctions.RankOf(type) > 0
        from sign in new[] { -1, 1 }
        select new object[] { type, sign };

    [Theory]
    [MemberData(nameof(ExistingGridPointMutants))]
    public void GridPointPrecisionMutants_AreRetypedAndKilledByRows(string type, int sign)
    {
        var directory = Path.Combine(Path.GetTempPath(), "rational-grid-mutants-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Round.trulic");
            File.WriteAllText(path, $$"""
                module GridPointMutants
                pure Round(n: {{type}}): Rational
                  verify "signed grid and tie" {
                    ({{14 * sign}}) == {{10 * sign}}.0
                    ({{25 * sign}}) == {{30 * sign}}.0
                  }
                { return n rounded HalfUp by 10; }
                """);
            var baseline = MutationBaseline.Run([path]);
            Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");
            using var runner = new MutationRunner();
            var report = runner.Run(baseline.Value);
            var precision = report.Variants.Where(variant => variant.Variant.Op == MutationOp.RoundingDigitStep).ToArray();
            Assert.Equal(2, precision.Length);
            Assert.All(precision, variant =>
            {
                Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, variant.Outcome);
                Assert.Equal(2, variant.OracleRowCount);
                Assert.Equal(2, variant.ExecutedRowCount);
                Assert.Equal(0, variant.DisqualifiedRowCount);
                Assert.True(variant.SiteReached);
            });
            Assert.Equal(report.Variants.Count, report.DistinguishedCount);
            Assert.Equal(0, report.IndistinguishableCount);
            Assert.Equal(6, ExistingGridPointMutants.Count());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(1000003)]
    public void SerializedFractionWitness_GeneratesAnExecutableRow(int denominator)
    {
        var module = TrulicParser.Parse("""
            module RationalSerializedWitness
            pure Identity(x: Rational): Rational { return x; }
            """);
        var analysis = ModuleAnalysis.Build(module);
        var function = Assert.Single(module.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>());
        var witness = new WitnessModel(WitnessKind.Shape, Fields: new Dictionary<string, WitnessModel>
        { ["x"] = new(WitnessKind.Primitive, PrimitiveValue: "1/" + denominator) });
        var serialized = System.Text.Json.JsonSerializer.Serialize(witness);
        var restored = System.Text.Json.JsonSerializer.Deserialize<WitnessModel>(serialized);
        var arguments = EquivalenceWitness.Values(function.Params.Select(p => (p.Name, p.Type)), analysis, restored).Values;
        Assert.Equal(new Trulic.Runtime.Rational(1, denominator), arguments!["x"]);
        var literal = EquivalenceWitness.Literal(arguments!["x"], function.Params[0].Type, analysis);
        var row = $"({literal}) == {literal}";
        Assert.Equal($"((1.0 / {denominator}.0)) == (1.0 / {denominator}.0)", row);
        var directory = Path.Combine(Path.GetTempPath(), "rational-serialized-row-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Identity.trulic");
            File.WriteAllText(path, $$"""
                module RationalSerializedWitness
                pure Identity(x: Rational): Rational
                  verify "serialized" { {{row}} }
                { return x; }
                """);
            var baseline = MutationBaseline.Run([path]);
            Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");
            Assert.Equal(VerificationState.Verified, Assert.Single(baseline.Value.OracleRows).State);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("x * x == 2.0", "Refused")]
    [InlineData("3 * x == 1.0", "Disproved")]
    public void GeneratedArithmeticVariant_RequiresARealizableDistinction(string predicate, string expected)
    {
        var module = TrulicParser.Parse($$"""
            module RationalDistinction
            pure Compute(x: Rational): Rational
              verify "zero" { (0.0) == 0.0 }
            { if ({{predicate}}) { return x + 1; } return 0.0; }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var variant = Assert.Single(MutationVariantGenerator.Generate(module),
            variant => variant.Op == MutationOp.ArithmeticSwap && variant.Original == "+");
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([variant.Module]).Diagnostics,
            diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var assessment = new SmtEquivalenceProver().Check(module, [module], variant, default);
        Assert.Equal(expected, assessment.Verdict.ToString());
        var pipeline = new EquivalenceChecker().Check(module, [module], variant, default);
        if (expected == "Refused")
        {
            Assert.Equal(EquivalenceVerdict.EquivalentBySampling, pipeline.Verdict);
            Assert.NotNull(pipeline.Sampling);
            Assert.NotEmpty(pipeline.Sampling!.ProverCause!);
            Assert.Null(pipeline.Witness);
        }
        else Assert.Equal(EquivalenceVerdict.Disproved, pipeline.Verdict);
        if (expected == "Refused")
        {
            Assert.Null(assessment.Witness);
            Assert.Null(assessment.Row);
        }
        else
        {
            Assert.NotNull(assessment.Witness);
            Assert.Null(assessment.Row);
            Assert.NotNull(pipeline.Row);
        }
    }
    [Fact]
    public void GeneratedSuggestedRow_CompilesRunsAndKillsTheMutant()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rational-row-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Third.trulic");
            const string source = """
                module RationalSuggestedRow
                pure Third(x: Rational): Rational
                  verify "weak" { (0.0) == 0.0 }
                { return x / 3; }
                """;
            File.WriteAllText(path, source);
            var baseline = MutationBaseline.Run([path]);
            Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");
            using var runner = new MutationRunner();
            var survivor = Assert.Single(runner.Run(baseline.Value).Variants);
            Assert.Equal(MutationVariantOutcome.Indistinguishable, survivor.Outcome);
            var assessment = Assert.IsType<EquivalenceAssessment>(survivor.EquivalenceAssessment);
            Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
            Assert.NotNull(assessment.Row);
            File.WriteAllText(path, source.Replace("verify \"weak\" { (0.0) == 0.0 }",
                "verify \"generated\" { (0.0) == 0.0\n" + assessment.Row + "\n}", StringComparison.Ordinal));
            var replay = MutationBaseline.Run([path]);
            Assert.True(replay.IsOk, replay.IsError ? replay.Error.ToString() : "");
            var killed = Assert.Single(runner.Run(replay.Value).Variants);
            Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, killed.Outcome);
            Assert.Equal(2, killed.ExecutedRowCount);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void CommittedProjection_WithoutCurrentSemanticIdentityIsStale()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rational-committed-cache-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var evidence = new Dictionary<string, MutationRatchet.Entry>
            {
                ["M.F"] = new("0000000000000001", "0000000000000002",
                    DocMutationCounts.Of([]), []),
            };
            var text = MutationRatchet.Write(evidence);
            Assert.NotNull(MutationRatchet.Read(text).Stored);
            File.WriteAllText(Path.Combine(directory, MutationRatchet.FileName), text);
            Assert.Empty(MutationResults.Read(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void PersistedProjection_WithoutCurrentSemanticIdentityIsStale()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rational-cache-" + Guid.NewGuid());
        Directory.CreateDirectory(Path.Combine(directory, ".trulic"));
        try
        {
            File.WriteAllText(Path.Combine(directory, MutationResults.RelativePath),
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    SchemaVersion = MutationResults.SchemaVersion,
                    Declarations = new Dictionary<string, MutationResults.Declaration>
                    { ["M.F"] = new("same-source", "same-rows", 1, 0, 1, []) },
                }));
            Assert.Empty(MutationResults.Read(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
    [Theory]
    [InlineData("x + 0", "(1.0 / 3.0) == 1.0 / 3.0", "EquivalentProved")]
    [InlineData("x * 1", "(1.0 / 3.0) == 1.0 / 3.0", "EquivalentProved")]
    [InlineData("x * x", "(1.0 / 3.0) == 1.0 / 9.0", "DistinguishedByAnalysis")]
    public void GeneratedVariants_KeepInvalidAndEquivalentSeparate(string expression, string row, string expected)
    {
        var directory = Path.Combine(Path.GetTempPath(), "rational-variants-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Compute.trulic");
            File.WriteAllText(path, $$"""
                module RationalVariants
                pure Compute(x: Rational): Rational
                  verify "fraction" { {{row}} }
                { return {{expression}}; }
                """);
            var baseline = MutationBaseline.Run([path]);
            Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");
            using var runner = new MutationRunner();
            var report = runner.Run(baseline.Value);
            var variant = Assert.Single(report.Variants);
            Assert.Equal(expected, variant.Outcome.ToString());
            Assert.Equal(0, report.DenominatorSize);
            Assert.Equal(expected == "EquivalentProved" ? 1 : 0, variant.ExecutedRowCount);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void SignedRoundingVariants_AreKilledOnExactRuntimeValues()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rational-rounding-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Round.trulic");
            File.WriteAllText(path, """
                module RationalRoundingVariants
                pure Settle(x: Rational): Rational
                  verify "ties" {
                    (0.015) == 0.02
                    (-0.015) == -0.02
                    (0.025) == 0.02
                    (-0.025) == -0.02
                  }
                { return x rounded HalfEven by 0.01; }
                """);
            var baseline = MutationBaseline.Run([path]);
            Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");
            using var runner = new MutationRunner();
            var report = runner.Run(baseline.Value);
            Assert.Equal(3, report.Variants.Count);
            Assert.Equal(1, report.Variants.Count(v => v.Variant.Op == MutationOp.RoundingModeFlip));
            Assert.Equal(2, report.Variants.Count(v => v.Variant.Op == MutationOp.RoundingDigitStep));
            Assert.All(report.Variants, variant => Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, variant.Outcome));
            Assert.Equal((3, 0), (report.DistinguishedCount, report.IndistinguishableCount));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
    [Theory]
    [InlineData("(/ 1.0 1152921504606846976.0)")]
    [InlineData("(/ 1.0 3.0)")]
    public void DecimalWitness_RefusesInexactRepresentation(string model)
    {
        Assert.Null(EquivalenceWitness.Read(model, "Decimal"));
        Assert.IsType<Trulic.Runtime.Rational>(EquivalenceWitness.Read(model, "Rational"));
    }

    [Fact]
    public void ArithmeticMutation_IsRetypedCompiledAndKilledByExactRows()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rational-mutation-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Double.trulic");
            File.WriteAllText(path, """
                module RationalMutation
                pure Double(x: Rational): Rational
                  verify "fraction" { (1.0 / 3.0) == 2.0 / 3.0 }
                { return x * 2; }
                """);
            var baseline = MutationBaseline.Run([path]);
            Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");
            using var runner = new MutationRunner();
            var report = runner.Run(baseline.Value);
            var variant = Assert.Single(report.Variants);
            Assert.Equal(MutationOp.ArithmeticSwap, variant.Variant.Op);
            Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, variant.Outcome);
            Assert.Equal((1, 1, 0), (variant.OracleRowCount, variant.ExecutedRowCount, variant.DisqualifiedRowCount));
            Assert.Equal((1, 0), (report.DistinguishedCount, report.IndistinguishableCount));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
