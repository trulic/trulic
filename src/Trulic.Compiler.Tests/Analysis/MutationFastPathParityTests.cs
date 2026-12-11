using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class MutationFastPathParityTests
{
    private const string SharedSource = """
        module FastParity.Shared

        type Rate: Decimal
          check value >= 0.0 && value <= 1.0 rejects InvalidRate("Rate must be in [0, 1]")
          verify "bounds" {
            (0.0) == 0.0
            (1.0) == 1.0
            (-0.1) rejects InvalidRate
          }

        pure Clamp(x: Integer, lo: Integer, hi: Integer): Integer
          verify "clamps" {
            (5, 0, 10) == 5
            (-1, 0, 10) == 0
            (20, 0, 10) == 10
          }
        {
          if (x < lo) {
            return lo;
          }
          if (x > hi) {
            return hi;
          }
          return x;
        }
        """;

    private const string AppSource = """
        module FastParity.App

        import FastParity.Shared

        union Tier {
          Bronze
          Silver
          Gold
        }

        error QuoteError {
          NegativeAmount
        }

        pure TierBonus(tier: Tier, qty: Integer): Integer
          verify "bonuses" {
            (Tier.Bronze, 1) == 0
            (Tier.Silver, 2) == 10
            (Tier.Gold, 3) == 30
          }
        {
          return match tier {
            Bronze => 0
            Silver => Clamp(qty, 0, 10) * 5
            Gold => Clamp(qty, 0, 10) * 10
          };
        }

        pure ShippingTier(tier: Tier, amount: Integer): Integer
          verify "table" {
            (Tier.Bronze, 50) == 15
            (Tier.Silver, 100) == 5
            (Tier.Gold, 10) == 0
          }
        {
          return table (tier, amount) {
            (Gold, _) => 0
            (Silver, >= 100) => 5
            (Silver, _) => 10
            (Bronze, >= 100) => 8
            (_, _) => 15
          };
        }

        pure QuotedBonus(tier: Tier, qty: Integer): Integer
          rejects QuoteError
          check qty >= 0 rejects QuoteError.NegativeAmount
          verify "quoted" {
            (Tier.Silver, 2) == 10
            (Tier.Silver, -1) rejects QuoteError.NegativeAmount
          }
        {
          return TierBonus(tier, qty);
        }
        """;

    [Fact]
    public void IncrementalHash_MatchesFullTargetAndSpecifiedHashes_AcrossMultiModuleMutations()
    {
        var shared = TrulicParser.Parse(SharedSource);
        var app = TrulicParser.Parse(AppSource);
        var baseline = new[] { shared, app };
        var hashState = LogicHasher.CreateBaselineHashState(baseline);
        var selectedSubjects = new[]
        {
            "FastParity.Shared.Clamp",
            "FastParity.App.TierBonus",
            "FastParity.App.ShippingTier",
            "FastParity.App.QuotedBonus",
        };

        var checkedCount = 0;
        for (var modIdx = 0; modIdx < baseline.Length; modIdx++)
        {
            var variants = MutationVariantGenerator.Generate(baseline[modIdx], baseline);
            Assert.NotEmpty(variants);
            foreach (var variant in variants)
            {
                if (!hashState.TryComputeSubsetForSubstituted(
                        modIdx, variant.Module, variant.TargetFqn, selectedSubjects,
                        out var incTargetHash, out var incSubjectHashes))
                {
                    continue;
                }

                checkedCount++;
                var fullModules = baseline.ToArray();
                fullModules[modIdx] = variant.Module;
                var fullTargetHashes = LogicHasher.ComputeTargetHashes(fullModules);
                var fullSpecifiedHashes = LogicHasher.ComputeSpecifiedHashes(fullModules);

                Assert.Equal(fullTargetHashes[variant.TargetFqn], incTargetHash);
                Assert.Equal(selectedSubjects.Length, incSubjectHashes.Length);
                for (var s = 0; s < selectedSubjects.Length; s++)
                    Assert.Equal(fullSpecifiedHashes[selectedSubjects[s]], incSubjectHashes[s]);
            }
        }

        Assert.True(checkedCount > 10, $"Expected >10 incremental hash checks, got {checkedCount}.");
    }

    [Fact]
    public void SingleFunctionFastAnalysis_MatchesFullAnalysis_AcrossMatchTableAndRejectionMutations()
    {
        var shared = TrulicParser.Parse(SharedSource);
        var app = TrulicParser.Parse(AppSource);
        var baseline = new[] { shared, app };
        var context = SemanticAnalyzer.CreateScopeMutationContext(baseline, config: null, modulePaths: null, configDirectory: null);

        var fastPathCount = 0;
        for (var modIdx = 0; modIdx < baseline.Length; modIdx++)
        {
            var variants = MutationVariantGenerator.Generate(baseline[modIdx], baseline);
            foreach (var variant in variants)
            {
                if (variant.SubjectKind != MutationSubjectKind.Function)
                    continue;

                if (!SemanticAnalyzer.TryAnalyzeSingleFunctionMutation(
                        context, modIdx, variant.Module, out var fastDiags))
                {
                    continue;
                }

                fastPathCount++;
                var fullModules = baseline.ToArray();
                fullModules[modIdx] = variant.Module;
                var fullDiags = SemanticAnalyzer.Analyze(fullModules).Diagnostics;

                var fastErrors = ErrorSignature(fastDiags);
                var fullErrors = ErrorSignature(fullDiags);
                Assert.Equal(fullErrors, fastErrors);
            }
        }

        Assert.True(fastPathCount > 10, $"Expected >10 fast-analysis checks, got {fastPathCount}.");
    }

    [Fact]
    public void SingleFunctionFastAnalysis_MatchesFullAnalysis_WhenSingleMatchArmChangesReturnTypeOrShadowing()
    {
        var baseSource = """
            module FastParity.Edge

            union Color {
              Red
              Green
              Blue
            }

            pure Score(c: Color, x: Integer): Integer
              verify "scores" {
                (Color.Red, 1) == 1
                (Color.Green, 1) == 2
                (Color.Blue, 1) == 3
              }
            {
              return match c {
                Red => x
                Green => x + 1
                Blue => x + 2
              };
            }
            """;

        var badArmTypeSource = baseSource.Replace("Green => x + 1", "Green => \"not-an-int\"", StringComparison.Ordinal);
        var nonExhaustiveSource = baseSource.Replace("    Blue => x + 2\n", "", StringComparison.Ordinal)
            .Replace("    Blue => x + 2\r\n", "", StringComparison.Ordinal);

        var baseMod = TrulicParser.Parse(baseSource);
        var baseline = new[] { baseMod };
        var context = SemanticAnalyzer.CreateScopeMutationContext(baseline, config: null, modulePaths: null, configDirectory: null);

        foreach (var mutatedSource in new[] { badArmTypeSource, nonExhaustiveSource })
        {
            var parsedMut = TrulicParser.Parse(mutatedSource);
            var mutatedFn = parsedMut.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Score");
            var baseFn = baseMod.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Score");
            var mutDecls = baseMod.Declarations.Select(d => ReferenceEquals(d, baseFn)
                ? mutatedFn with { VerifyBlocks = baseFn.VerifyBlocks, ForallBlocks = baseFn.ForallBlocks }
                : d).ToList();
            var variantMod = baseMod with { Declarations = mutDecls };

            var fullErrors = ErrorSignature(SemanticAnalyzer.Analyze([variantMod]).Diagnostics);
            Assert.NotEmpty(fullErrors);

            if (SemanticAnalyzer.TryAnalyzeSingleFunctionMutation(context, 0, variantMod, out var fastDiags))
            {
                Assert.Equal(fullErrors, ErrorSignature(fastDiags));
            }
        }
    }

    /// <summary>
    /// The fast analysis of a mutated function reads a receiver call as the function it applies, as the full analysis
    /// does: <c>x.Risky()</c> in a conditional position is refused as <c>Risky(x)</c> is.
    /// </summary>
    [Theory]
    [InlineData("return if (x > 0) { Risky(x) } else { 0 };")]
    [InlineData("return if (x > 0) { x.Risky() } else { 0 };")]
    public void SingleFunctionFastAnalysis_ReadsAReceiverCallAsTheFunctionItApplies(string body)
    {
        const string baseSource = """
            module FastParity.Receiver

            error E {
              Bad
            }

            pure Risky(n: Integer): Integer
              rejects E
              verify "risky" {
                (2) == 2
                (-1) rejects E.Bad
              }
            {
              if (n < 0) {
                reject E.Bad;
              }
              return n;
            }

            pure Host(x: Integer): Integer
              rejects E
              verify "host" {
                (2) == 2
              }
            {
              return x;
            }
            """;
        var baseMod = TrulicParser.Parse(baseSource);
        var context = SemanticAnalyzer.CreateScopeMutationContext([baseMod], config: null, modulePaths: null, configDirectory: null);
        var mutatedFn = TrulicParser.Parse(baseSource.Replace("  return x;", "  " + body, StringComparison.Ordinal))
            .Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Host");
        var baseFn = baseMod.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Host");
        var variantMod = baseMod with
        {
            Declarations = baseMod.Declarations.Select(d => ReferenceEquals(d, baseFn)
                ? mutatedFn with { VerifyBlocks = baseFn.VerifyBlocks, ForallBlocks = baseFn.ForallBlocks }
                : d).ToList(),
        };

        Assert.True(SemanticAnalyzer.TryAnalyzeSingleFunctionMutation(context, 0, variantMod, out var fastDiags));
        Assert.Equal([DiagnosticCodes.EffectfulCallInConditionalPosition], ErrorSignature(fastDiags));
        Assert.Equal(ErrorSignature(SemanticAnalyzer.Analyze([variantMod]).Diagnostics), ErrorSignature(fastDiags));
    }

    [Fact]
    public void IncrementalHash_MatchesFullHashes_WhenAMutationMovesTheRejectionsAShapeDeclares()
    {
        var module = TrulicParser.Parse("""
            module FastParity.Box

            shape Box {
              A: Integer
              B: Integer
              check A > 0 rejects BadA
              check B > 0 rejects BadB
            }

            pure Make(a: Integer, b: Integer): Box
              rejects Box.BadA | Box.BadB
              verify "make" {
                (1, 1) == Box { A: 1, B: 1 }
                (0, 1) rejects Box.BadA
                (1, 0) rejects Box.BadB
              }
            {
              return Box { A: a, B: b };
            }
            """);
        Assert.Empty(ErrorSignature(SemanticAnalyzer.Analyze([module]).Diagnostics));

        var shapeVariants = MutationVariantGenerator.Generate(module, [module])
            .Where(variant => variant.TargetFqn == "FastParity.Box.Box")
            .ToList();
        Assert.NotEmpty(shapeVariants);
        foreach (var variant in shapeVariants)
            AssertFastPathParity(module, variant.Module, variant.TargetFqn, ["FastParity.Box.Make"]);
    }

    [Fact]
    public void IncrementalHash_MatchesFullHashes_WhenAnAliasLosesItsChecks()
    {
        var module = TrulicParser.Parse("""
            module FastParity.Pos

            type Pos: Integer
              check value > 0 rejects BadPos

            pure Wrap(n: Integer): Pos
              verify "ok" {
                (1) == 1
              }
            {
              return n;
            }
            """);
        Assert.Empty(ErrorSignature(SemanticAnalyzer.Analyze([module]).Diagnostics));

        var withoutChecks = module with
        {
            Declarations = module.Declarations
                .Select(declaration => declaration is TypeAliasDecl alias ? alias with { Checks = [] } : declaration)
                .ToList(),
        };
        AssertFastPathParity(module, withoutChecks, "FastParity.Pos.Pos", ["FastParity.Pos.Wrap"]);
    }

    private static void AssertFastPathParity(ModuleDecl baseline, ModuleDecl variant, string target, string[] subjects)
    {
        var state = LogicHasher.CreateBaselineHashState([baseline]);
        if (!state.TryComputeSubsetForSubstituted(0, variant, target, subjects, out var targetHash, out var subjectHashes))
            return;

        Assert.Equal(LogicHasher.ComputeTargetHashes([variant])[target], targetHash);
        var specified = LogicHasher.ComputeSpecifiedHashes([variant]);
        Assert.Equal(subjects.Select(subject => specified[subject]), subjectHashes);
    }

    private static string[] ErrorSignature(IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
}
