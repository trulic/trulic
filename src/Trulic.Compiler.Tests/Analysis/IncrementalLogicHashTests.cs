using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>The logic hashes of a mutation variant computed from the baseline's hash state, for only the target and the
/// subjects a variant's rows reach, against the hashes of the whole changed program.</summary>
public class IncrementalLogicHashTests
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
        var sources = new[] { SourceModule.Parse(SharedSource), SourceModule.Parse(AppSource) };
        var baseline = sources.Select(source => source.Module).ToArray();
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
            var variants = MutationVariantGenerator.Generate(baseline[modIdx], baseline, sources[modIdx]);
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
    public void IncrementalHash_MatchesFullHashes_WhenAMutationMovesTheRejectionsAShapeDeclares()
    {
        var source = SourceModule.Parse("""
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
        var module = source.Module;
        Assert.Empty(ErrorSignature(SemanticAnalyzer.Analyze([module]).Diagnostics));

        var shapeVariants = MutationVariantGenerator.Generate(source)
            .Where(variant => variant.TargetFqn == "FastParity.Box.Box")
            .ToList();
        Assert.NotEmpty(shapeVariants);
        foreach (var variant in shapeVariants)
            AssertIncrementalHashes(module, variant.Module, variant.TargetFqn, ["FastParity.Box.Make"]);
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

        var withoutChecks = TrulicParser.Parse("""
            module FastParity.Pos

            type Pos: Integer

            pure Wrap(n: Integer): Pos
              verify "ok" {
                (1) == 1
              }
            {
              return n;
            }
            """);
        AssertIncrementalHashes(module, withoutChecks, "FastParity.Pos.Pos", ["FastParity.Pos.Wrap"]);
    }

    private static void AssertIncrementalHashes(ModuleDecl baseline, ModuleDecl variant, string target, string[] subjects)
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
