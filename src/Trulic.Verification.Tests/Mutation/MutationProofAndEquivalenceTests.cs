using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// The two SMT tiers (ADR-0019): the opt-in proof tier — re-discharging the
/// baseline-Verified proofs of the mutated declaration and upgrading an
/// otherwise-indistinguishable variant on a Verified→Failed flip —
/// and the lazy equivalence slot, whose refusals leave the variant
/// Indistinguishable with a diagnostic code and cause, never silently Equivalent.
/// </summary>
public sealed class MutationProofAndEquivalenceTests : IDisposable
{
    private readonly string _tempDir;

    public MutationProofAndEquivalenceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-mutsmt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private MutationBaseline Baseline(params string[] sources) => Baseline(null, sources);

    private MutationBaseline Baseline(Trulic.Compiler.Config.TrulicProjectConfig? config, params string[] sources)
    {
        var paths = sources.Select(source =>
        {
            var path = Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".trulic");
            File.WriteAllText(path, source);
            return path;
        }).ToList();
        var result = MutationBaseline.Run(paths, config);
        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");
        return result.Value;
    }

    private static void AssertAnalysisClean(params Trulic.Compiler.Syntax.ParsedModule[] modules)
    {
        var analysis = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(analysis.Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
    }

    // ---- Opt-in proof tier ----------------------------------------------------

    // The rows never probe the boundary, so the swap is row-indistinguishable;
    // the proof pins Sign(0) == 0 exactly where `>` → `>=` moves behavior.
    private const string ProofTierSource = """
        module Probe.MutationProofTier

        pure Sign(n: Integer): Integer
        {
          if (n > 0) {
            return 1
          } else {
            return 0
          }

          verify "sign" {
            (5) == 1
          }
          verify "zero stays zero" forall (n) where n == 0 {
            (n) == 0
          }
        }
        """;

    [Fact]
    public void VariantStopsAfterTheFirstVerifiedClaimFlipsButTheProjectChecksBoth()
    {
        var source = ProofTierSource.Replace("verify \"zero stays zero\"", """
            verify "not negative" forall (n) {
                  (n) >= 0
                }
                verify "zero stays zero"
            """, StringComparison.Ordinal);
        var baseline = Baseline(source);
        var variant = TrulicParser.Parse(source.Replace("return 1", "return -1", StringComparison.Ordinal));
        var project = Trulic.Verification.Smt.ProofConjectureDispatcher.Run([variant], baseline.ModulePaths);
        Assert.Equal([VerificationState.Failed, VerificationState.Verified], project.Results.Select(r => r.State));
        Assert.Single(project.ClaimOutcomes);

        var rerun = MutationRunner.RerunForallClaims(baseline, [variant], 0, "Sign", default);
        var first = Assert.Single(rerun.Results);
        Assert.Equal(project.Results[0].EntryName, first.EntryName);
        Assert.Equal(VerificationState.Failed, first.State);
        Assert.Equal(CrossCheckKind.Confirmed, first.CrossCheck?.Kind);

        var last = MutationRunner.RerunForallClaims(baseline, [variant], 0, "Sign", default,
            new HashSet<string> { project.Results[1].EntryName });
        var held = Assert.Single(last.Results);
        Assert.Equal(VerificationState.Verified, held.State);
        Assert.Equal(CrossCheckKind.Confirmed, held.CrossCheck?.Kind);
        Assert.Empty(last.ClaimOutcomes);
    }

    [Fact]
    public void SampledVariantKeepsTheVerdictWithoutProjectCoverage()
    {
        var source = ProofTierSource.Replace("forall (n) where n == 0",
            "forall (n, scope: Scope) where n == 0 && scope.Values == scope.Values", StringComparison.Ordinal)
            + "\nshape Scope { Values: List<Integer> }";
        var baseline = Baseline(source);
        var project = Trulic.Verification.Smt.ProofConjectureDispatcher.Run(
            baseline.Modules, baseline.ModulePaths, targetHashes: baseline.TargetHashes);
        var claim = Assert.Single(project.Results);
        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.True(claim.SampledCases > 0);
        Assert.Single(Assert.Single(project.ClaimOutcomes).Value);

        var variant = MutationRunner.RerunForallClaims(baseline, baseline.Modules, 0, "Sign", default);
        Assert.Equal(claim, Assert.Single(variant.Results));
        Assert.Empty(variant.ClaimOutcomes);
    }

    [Fact]
    public void ProofTier_OffByDefault_LeavesTheVariantIndistinguishable()
    {
        var baseline = Baseline(ProofTierSource);
        Assert.Contains(baseline.Results, r =>
            r.EntryName.StartsWith("forall_", StringComparison.Ordinal)
            && r.State == VerificationState.Verified);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        var variant = Assert.Single(report.Variants, result => result.Variant.Op == MutationOp.RelationalSwap);
        Assert.Equal(MutationOp.RelationalSwap, variant.Variant.Op);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, variant.Outcome);
    }

    [Fact]
    public void ProofTier_OptedIn_UpgradesTheVariantOnAProofFlip()
    {
        var baseline = Baseline(ProofTierSource);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline, new MutationRunOptions { IncludeProofTier = true });

        var variant = Assert.Single(report.Variants);
        Assert.Equal(MutationVariantOutcome.DistinguishedByProof, variant.Outcome);
        Assert.True(variant.CountsInDenominator);
        Assert.Equal(1, report.DistinguishedCount);
    }

    private static string RoundingTierSource(string mode, string claim) => $$"""
        module Probe.MutationForallTier

        pure Third(n: Integer): Rational
        {
          return n / 3 rounded {{mode}} to 0;

          verify "thirds that both modes agree on" {
            (9) == 3
            (0) == 0
          }
          verify "the claim" forall (n) where n >= 1 && n <= 1000 {
            {{claim}}
          }
        }
        """;

    private static MutationVariantResult RoundingFlip(MutationRunReport report) =>
        Assert.Single(report.Variants, v => v.Variant.Op == MutationOp.RoundingModeFlip);

    [Fact]
    public void ForallTier_ExactCeilingClaim_JudgesTheVariant()
    {
        var baseline = Baseline(RoundingTierSource("Ceiling", "(n) >= 1"));
        var claim = Assert.Single(baseline.Results, r => r.EntryName == "forall_Third_the_claim");
        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.Null(claim.SampledCases);

        using var runner = new MutationRunner();
        var withTier = RoundingFlip(runner.Run(baseline, new MutationRunOptions { IncludeProofTier = true }));
        Assert.Equal(MutationVariantOutcome.DistinguishedByProof, withTier.Outcome);

        var withoutTier = RoundingFlip(runner.Run(baseline, new MutationRunOptions { CheckEquivalence = false }));
        Assert.Equal(MutationVariantOutcome.Indistinguishable, withoutTier.Outcome);
    }

    [Theory]
    [InlineData("n > 0", VerificationState.Unverified, false)]
    [InlineData("n * n >= 0", VerificationState.Failed, true)]
    public void ForallTier_OnlyAConfirmedFailureDistinguishesTheVariant(
        string filter, VerificationState state, bool distinguishes)
    {
        const string source = """
            module Probe.Scope
            error Bad { NonPositive }
            pure Net(n: Integer): Integer
              rejects Bad
              check n > 0 rejects Bad.NonPositive
            {
              return n

              verify "works" {
                (0) rejects Bad.NonPositive
                (1) == 1
              }
              verify "same" forall (n) where n >= -10 && n <= 10 {
                (n) == n
                (-n) == -n
              }
            }
            """;
        var baseline = Baseline(source);
        var claim = Assert.Single(baseline.Results, r => r.EntryName == "forall_Net_same");
        Assert.Equal(VerificationState.Verified, claim.State);
        var variant = TrulicParser.Parse(source.Replace("n >= -10 && n <= 10", filter, StringComparison.Ordinal));
        var rerun = MutationRunner.RerunForallClaims(baseline, [variant], 0, "Net", default);
        var result = Assert.Single(rerun.Results);
        Assert.Equal(state, result.State);
        Assert.Equal(distinguishes, MutationOutcomePolicy.ProofFlipDistinguishes(result.State));
    }

    [Fact]
    public void ForallTier_RerunsTheExactBaselineClaim()
    {
        var baseline = Baseline(RoundingTierSource("Ceiling", "(n) >= 1"));
        var claim = Assert.Single(baseline.Results, r => r.EntryName == "forall_Third_the_claim");
        Assert.Null(claim.SampledCases);
        Assert.Null(claim.Message);

        var rerun = MutationRunner.RerunForallClaims(
            baseline, baseline.Modules, moduleIndex: 0, "Third", System.Threading.CancellationToken.None);

        var again = Assert.Single(rerun.Results, r => r.EntryName == "forall_Third_the_claim");
        Assert.Equal(claim.State, again.State);
        Assert.Equal(claim.SampledCases, again.SampledCases);
        Assert.Equal(claim.Message, again.Message);
    }

    [Fact]
    public void ForallTier_ExactRoundingPreservesTheValidClaim()
    {
        var baseline = Baseline(RoundingTierSource("Floor", "(n) >= 0"));
        var claim = Assert.Single(baseline.Results, r => r.EntryName == "forall_Third_the_claim");
        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.Null(claim.SampledCases);

        using var runner = new MutationRunner();
        var variant = RoundingFlip(runner.Run(baseline, new MutationRunOptions { IncludeProofTier = true }));
        Assert.Equal(MutationVariantOutcome.Indistinguishable, variant.Outcome);
    }

    // ---- Equivalence slot -----------------------------------------------------

    [Fact]
    public void Equivalence_IsEnabledByDefault()
    {
        Assert.True(new MutationRunOptions().CheckEquivalence);
    }

    [Fact]
    public void Equivalence_EarlyReturnFallthrough_ProvesTheEquivalentVariant()
    {
        var baseline = Baseline("""
            module Probe.MutationClamp

            pure Clamp(n: Integer): Integer
            {
              if (n > 0) {
                return n
              }
              return 0

              verify "positive passes through" {
                (5) == 5
                (0) == 0
                (0 - 3) == 0
              }
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline, new MutationRunOptions { CheckEquivalence = true });

        var variant = Assert.Single(report.Variants, v => v.Variant.Op == MutationOp.RelationalSwap);
        Assert.Equal(MutationVariantOutcome.EquivalentProved, variant.Outcome);
        Assert.Equal(EquivalenceVerdict.Proved, variant.EquivalenceAssessment?.Verdict);
        Assert.False(variant.CountsInDenominator);
        // The denominator holds only the guard deletion, which the (5) row kills.
        var deletion = Assert.Single(report.Variants, v => v.Variant.Op == MutationOp.GuardDeletion);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, deletion.Outcome);
        Assert.Equal(1, report.DenominatorSize);
    }

    /// <summary>`n + 0.0` and `n - 0.0` are both `n`. Z3 folds the sum to `n` itself, and `n` stays the `Decimal`
    /// that the parameter of the variant requires.</summary>
    [Fact]
    public void Equivalence_ProvesAZeroStepOnADecimalParameter()
    {
        var baseline = Baseline("""
            module Probe.MutationDecimalStep

            pure Third(n: Decimal): Rational
            {
              return (n + 0.0) / 3.0

              verify "third" {
                (0.0) == 0.0
                (3.0) == 1.0
              }
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline, new MutationRunOptions { CheckEquivalence = true });

        var step = Assert.Single(report.Variants, v => v.Variant.Original == "+");
        Assert.Equal(MutationVariantOutcome.EquivalentProved, step.Outcome);
        Assert.Equal(EquivalenceVerdict.Proved, step.EquivalenceAssessment?.Verdict);
    }

    [Fact]
    public void Equivalence_OptedIn_ProvesAnEquivalentVariant_AndExcludesItFromTheDenominator()
    {
        // `a && a` ≡ `a || a`: the connective swap is a genuinely equivalent
        // variant, provable inside the Boolean fragment.
        var baseline = Baseline("""
            module Probe.MutationEquivalent

            pure Both(a: Boolean): Boolean
            {
              return a && a

              verify "both" {
                (true) == true
                (false) == false
              }
            }
            """);

        using var runner = new MutationRunner();
        var withoutCheck = runner.Run(baseline, new MutationRunOptions { CheckEquivalence = false });
        var candidate = Assert.Single(withoutCheck.Variants);
        Assert.Equal(MutationOp.BooleanConnectiveSwap, candidate.Variant.Op);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, candidate.Outcome);
        Assert.Null(candidate.EquivalenceAssessment);

        var withCheck = runner.Run(baseline, new MutationRunOptions { CheckEquivalence = true });
        var proved = Assert.Single(withCheck.Variants);
        Assert.Equal(MutationVariantOutcome.EquivalentProved, proved.Outcome);
        Assert.Equal(EquivalenceVerdict.Proved, proved.EquivalenceAssessment?.Verdict);
        Assert.False(proved.CountsInDenominator);
        Assert.Equal(0, withCheck.DenominatorSize);
    }

    [Fact]
    public void Equivalence_Disproof_LeavesTheVariantIndistinguishable_NotUnassessed()
    {
        // `<` vs `<=` differ at n == 10; the rows never probe it, but the
        // prover finds the separating input — the variant is distinguishable
        // in principle, just not by the current rows, so the finding stands.
        var baseline = Baseline("""
            module Probe.MutationDisproof

            pure Grade(n: Integer): Integer
            {
              if (n < 10) {
                return 0
              } else {
                return 1
              }

              verify "graded" {
                (5) == 0
                (20) == 1
              }
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline, new MutationRunOptions { CheckEquivalence = true });

        var variant = Assert.Single(report.Variants, result => result.Variant.Op == MutationOp.RelationalSwap);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, variant.Outcome);
        Assert.Equal(EquivalenceVerdict.Disproved, variant.EquivalenceAssessment?.Verdict);
        Assert.True(variant.CountsInDenominator);
    }

    [Fact]
    public void Equivalence_ZeroCoverageVariant_StillRunsTheDefaultCheck()
    {
        var baseline = Baseline("""
            module Probe.MutationUncoveredEquivalent

            pure Normalize(n: Integer): Integer
            {
              if (n > 0) {
                return n + 0
              }
              return 0

              verify "zero" {
                (0) == 0
              }
              verify "one" forall (n) where n == 1 { (n) == 1 }
            }
            """);

        using var runner = new MutationRunner();
        var variant = Assert.Single(
            runner.Run(baseline).Variants,
            v => v.Variant.Op == MutationOp.ArithmeticSwap);

        Assert.False(variant.SiteReached);
        Assert.Equal(0, variant.ExecutedRowCount);
        Assert.Equal(MutationVariantOutcome.EquivalentProved, variant.Outcome);
        Assert.Equal(EquivalenceVerdict.Proved, variant.EquivalenceAssessment?.Verdict);
        Assert.False(variant.CountsInDenominator);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProofTier_ZeroCoverageVariant_RunsBeforeEquivalence(bool includeProofTier)
    {
        var baseline = Baseline("""
            module Probe.MutationUncoveredProof

            pure Positive(n: Integer): Boolean
            {
              return n > 0 ? true : false

              verify "positive" { (1) == true }
              verify "nonpositive" forall (n) where n <= 0 { (n) == false }
            }
            """);
        Assert.Equal(VerificationState.Verified, Assert.Single(baseline.Results,
            result => result.EntryName == "forall_Positive_nonpositive").State);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline, new MutationRunOptions { IncludeProofTier = includeProofTier });
        var variant = Assert.Single(report.Variants,
            result => result.Variant.Op == MutationOp.VariantValueStep && result.Variant.Original == "false");

        Assert.Equal("true", variant.Variant.Replacement);
        Assert.Equal(1, variant.OracleRowCount);
        Assert.False(variant.SiteReached);
        Assert.Equal(0, variant.ExecutedRowCount);
        Assert.Equal(includeProofTier ? MutationVariantOutcome.DistinguishedByProof : MutationVariantOutcome.Indistinguishable,
            variant.Outcome);
        Assert.Equal(includeProofTier ? null : EquivalenceVerdict.Disproved, variant.EquivalenceAssessment?.Verdict);
    }

    [Fact]
    public void Equivalence_Disproof_NamesTheInput_AndTheRowThatKillsTheVariant()
    {
        // #922: Z3's input is read back, and the original is run on it, so
        // the survivor message can name the row to add.
        var baseline = Baseline("""
            module Probe.MutationWitness

            pure Grade(n: Integer): Integer
            {
              if (n < 10) {
                return 0
              } else {
                return 1
              }

              verify "graded" {
                (5) == 0
                (20) == 1
              }
            }
            """);

        using var runner = new MutationRunner();
        var assessment = Assert.Single(runner.Run(baseline).Variants).EquivalenceAssessment;

        Assert.Equal(new EquivalenceAssessment(EquivalenceVerdict.Disproved, Witness: "n = 10", Row: "(10) == 1",
            EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput), assessment! with { Observation = null });
    }

    [Fact]
    public void Equivalence_DisproofOverRecords_NamesEachFieldOfTheInput_AndTheRow()
    {
        // #922 Q27: every disproved survivor names its input and its row, so
        // a shape parameter is read back field by field.
        var baseline = Baseline("""
            module Probe.MutationRecordWitness

            shape Price {
              Amount: Decimal
              Currency: String
            }

            error PriceError {
              CurrencyMismatch
            }

            pure Cheaper(a: Price, b: Price): Boolean
              rejects PriceError
              check a.Currency == b.Currency rejects PriceError.CurrencyMismatch
            {
              return a.Amount < b.Amount

              verify "orders by amount" {
                (Price { Amount: 1.0, Currency: "USD" }, Price { Amount: 2.0, Currency: "USD" }) == true
                (Price { Amount: 1.0, Currency: "USD" }, Price { Amount: 1.0, Currency: "EUR" }) rejects PriceError.CurrencyMismatch
              }
            }
            """);

        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(baseline).Variants,
            v => v.Variant.Op == MutationOp.RelationalSwap && v.Variant.Original == "<").EquivalenceAssessment;

        Assert.Equal(
            new EquivalenceAssessment(
                EquivalenceVerdict.Disproved,
                Witness: "a = Price { Amount: 0, Currency: A }, b = Price { Amount: 0, Currency: A }",
                Row: "(Price { Amount: 0.0, Currency: \"A\" }, Price { Amount: 0.0, Currency: \"A\" }) == false",
                EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput),
            assessment! with { Observation = null });
    }

    [Fact]
    public void Equivalence_DisproofThroughAnImportedCall_ReadsTheRowByRunningTheImport()
    {
        // #922 Q27: the expected side of the row is what the original does at
        // the witness, and here that runs a function of another module.
        var baseline = Baseline(
            """
            module Probe.MutationImportLib

            pure Double(n: Integer): Integer
            {
              return n + n

              verify "doubles" {
                (2) == 4
              }
            }
            """,
            """
            module Probe.MutationImportUse

            import Probe.MutationImportLib as Lib { Double }

            error UseError {
              Negative
            }

            pure Twice(n: Integer): Integer
              rejects UseError
              check n >= 0 rejects UseError.Negative
            {
              return Double(n)

              verify "twice" {
                (3) == 6
                (-1) rejects UseError.Negative
              }
            }
            """);

        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(baseline).Variants,
            v => v.Variant.TargetFqn == "Probe.MutationImportUse.Twice" && v.Variant.Original == ">=").EquivalenceAssessment;

        Assert.Equal(
            new EquivalenceAssessment(EquivalenceVerdict.Disproved, Witness: "n = 0", Row: "(0) == 0",
                EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput),
            assessment! with { Observation = null });
    }

    [Fact]
    public void Equivalence_SamplesTheValueOfANamedThreshold()
    {
        // The threshold is an imported constant, so the sample must try the value the build establishes for it.
        var baseline = Baseline(
            """
            module Probe.MutationLimits

            const Limit: Integer = 10
            """,
            """
            module Probe.MutationBands

            import Probe.MutationLimits

            pure Fee(n: Integer): Integer
            {
              return match n { < Limit => 1, >= Limit => 2 }

              verify "bands" {
                (9) == 1
                (11) == 2
              }
            }
            """);

        using var runner = new MutationRunner();
        var assessment = Assert.Single(runner.Run(baseline).Variants, v => v.Variant.Original == "<").EquivalenceAssessment!;

        Assert.Equal((EquivalenceVerdict.Disproved, "n = 10", "(10) == 2"),
            (assessment.Verdict, assessment.Witness, assessment.Row));
    }

    [Fact]
    public void Equivalence_LeavesAProtectedConstantOutOfTheSampledInputs()
    {
        // The constant decides nothing, so the evidence is public, and a seed from it would show its value.
        var baseline = Baseline(
            """
            module Probe.MutationFloors

            tag Secret propagates redacts

            @Secret
            const Cap: Integer = 4711

            pure Floor(n: Integer): Integer {
              let x = Cap
              return n

              verify "floor" {
                (3) == 3
              }
            }
            """,
            """
            module Probe.MutationPayout

            import Probe.MutationFloors

            pure Payout(n: Integer): Integer {
              return Floor(n) > 0 ? Floor(n) : 0

              verify "payout" {
                (5) == 5
                (-5) == 0
              }
            }
            """);

        using var runner = new MutationRunner();
        var sampling = Assert.Single(runner.Run(baseline).Variants,
            v => v.Variant.TargetFqn == "Probe.MutationPayout.Payout" && v.Variant.Original == ">")
            .EquivalenceAssessment!.Sampling!;

        Assert.Equal(
            ["n = 0", "n = 0", "n = 1", "n = -1", "n = 9223372036854775807", "n = -9223372036854775808",
                "n = 10000000000", "n = -10000000000"],
            sampling.BoundaryInputs);
    }

    [Fact]
    public void Equivalence_ThroughAnImportAlias_RunsTheAliasedModule_NotAModuleNamedAsTheAlias()
    {
        // `R.F` names `F` of the module imported as `R`. The module `R`, which
        // `Domain.Bump` imports, declares an `F` too; the row runs the import's.
        var baseline = Baseline(
            """
            module R

            pure F(n: Integer): Integer
            {
              return n + 1

              verify "adds one" {
                (2) == 3
              }
            }
            """,
            """
            module Domain.Real

            pure F(n: Integer): Integer
            {
              return n + n

              verify "doubles" {
                (2) == 4
              }
            }
            """,
            """
            module Domain.Bump

            import R

            pure Bumped(n: Integer): Integer
            {
              return F(n)

              verify "bumps" {
                (2) == 3
              }
            }
            """,
            """
            module Probe.AliasUse

            import Domain.Real as R
            import Domain.Bump

            error UseError {
              Negative
            }

            pure Twice(n: Integer): Integer
              rejects UseError
              check n >= 0 rejects UseError.Negative
            {
              return R.F(n) + Bumped(0) - 1

              verify "twice" {
                (3) == 6
                (-1) rejects UseError.Negative
              }
            }
            """);

        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(baseline).Variants,
            v => v.Variant.TargetFqn == "Probe.AliasUse.Twice" && v.Variant.Original == ">=").EquivalenceAssessment;

        Assert.Equal(
            new EquivalenceAssessment(EquivalenceVerdict.Disproved, Witness: "n = 0", Row: "(0) == 0",
                EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput),
            assessment! with { Observation = null });
    }

    // The checks are antecedents (#499): the body is compared only where
    // `n >= 0` admits the input, and an edit to the check is decided by where
    // the check passes. That makes `return 0` dead (no input the check
    // admits is <= -1), which TRULIC3022 reports as an error (#1276); the
    // fixture keeps it, because an edit the check makes equivalent is the
    // point, so the build lowers the rule to a warning.
    private static readonly Trulic.Compiler.Config.TrulicProjectConfig DeadCodeAllowed =
        Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = new System.Collections.Generic.Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
            {
                [Trulic.Compiler.Diagnostics.DiagnosticCodes.UnreachableOutcome] = Trulic.Compiler.Config.ConfigSeverityOverride.Warning,
            },
        };

    private const string CheckedSource = """
        module Probe.MutationChecked

        error PickError {
          TooSmall
        }

        pure Pick(n: Integer): Integer
          rejects PickError
          check n >= 0 rejects PickError.TooSmall
        {
          if (n > -1) {
            return 1
          }
          return 0

          verify "pick" {
            (5) == 1
            (-1) rejects PickError.TooSmall
          }
        }
        """;

    [Fact]
    public void Equivalence_AssumesTheChecks_SoACheckBearingFunctionIsDecided()
    {
        using var runner = new MutationRunner();
        var variants = runner.Run(Baseline(DeadCodeAllowed, CheckedSource)).Variants;
        var verdicts = variants
            .Select(v => $"{v.Variant.Original} -> {v.Variant.Replacement}: {v.Outcome} {(v.EquivalenceAssessment is { } a ? a with { Sampling = null, Observation = null } : null)}")
            .ToList();

        Assert.Equal(
            [
                // Removing the check admits -1, which the rejection row sees.
                "n >= 0 -> true: DistinguishedByRowFailure ",
                // The check edit: `n > 0` rejects 0, which the original admits.
                ">= -> >: Indistinguishable EquivalenceAssessment { Verdict = Disproved, DiagnosticCode = , Cause = , "
                    + "Witness = n = 0, Row = (0) == 1, Sampling = , Reason = , Arguments = , ArgumentsComplete = False, "
                    + "EvidenceKind = DistinguishedAtInput, Observation =  }",
                // Without the guard every n returns 0, which the rows see.
                "if (n > -1) { … } -> (removed): DistinguishedByRowFailure ",
                // The body edit differs only at n == -1, which the check excludes.
                "> -> >=: EquivalentProved EquivalenceAssessment { Verdict = Proved, DiagnosticCode = , Cause = , "
                    + "Witness = , Row = , Sampling = , Reason = , Arguments = , ArgumentsComplete = False, EvidenceKind = , Observation =  }",
            ],
            verdicts);
        // The proof carries its cross-check (#1049): samples that agree.
        var proved = Assert.Single(variants, v => v.Outcome == MutationVariantOutcome.EquivalentProved).EquivalenceAssessment!;
        Assert.True(proved.Sampling is { Limitation: null, Lost: 0, Compared: > 0 }, $"{proved.Sampling}");
    }

    [Fact]
    public void Equivalence_ACheckEditThatRejectsTheWitness_NamesARejectsRow()
    {
        // `n >= 0` -> `n > 0` the other way round: the variant admits what the
        // original rejects, so the row states the rejection.
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline(DeadCodeAllowed, CheckedSource.Replace("check n >= 0", "check n > 0", StringComparison.Ordinal)
                .Replace("(-1) rejects", "(-5) rejects", StringComparison.Ordinal))).Variants,
            v => v.Variant.Original == ">" && v.Variant.Replacement == ">=" && v.Variant.Location.Line == 9).EquivalenceAssessment;

        Assert.Equal(
            new EquivalenceAssessment(EquivalenceVerdict.Disproved, Witness: "n = 0", Row: "(0) rejects PickError.TooSmall",
                EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput),
            assessment! with { Observation = null });
    }

    [Fact]
    public void Equivalence_AVariantThatMakesACalleeRejectMore_IsDisproved()
    {
        // `a < b` makes Guard reject at a == b, where the original returns a.
        // Assumed, Guard's check hid that: the two were compared only where
        // both calls pass. Z3 picks a == b == 0.
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline("""
                module Probe.MutationMask

                error GateError {
                  Closed
                }

                pure Guard(open: Boolean, v: Integer): Integer
                  rejects GateError
                  check open rejects GateError.Closed
                {
                  return v

                  verify "passes when open" {
                    (true, 7) == 7
                    (false, 7) rejects GateError.Closed
                  }
                }

                pure Use(a: Integer, b: Integer): Integer
                  rejects GateError
                {
                  return Guard(a <= b, a)

                  verify "use" {
                    (1, 2) == 1
                    (3, 2) rejects GateError.Closed
                  }
                }
                """)).Variants,
            v => v.Variant.TargetFqn == "Probe.MutationMask.Use" && v.Variant.Original == "<="
                && v.Variant.Replacement == "<").EquivalenceAssessment;

        Assert.Equal(
            new EquivalenceAssessment(EquivalenceVerdict.Disproved, Witness: "a = 0, b = 0", Row: "(0, 0) == 0",
                EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput),
            assessment! with { Observation = null });
    }

    [Fact]
    public void Equivalence_AVariantThatMakesACalleeRejectLess_NamesTheCalleesRejectsRow()
    {
        // `a < b` -> `a <= b`: at a == b the original's call to Guard rejects
        // and the variant returns a. The rejection propagates from the callee,
        // so the row names the member the callee's check rejects with.
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline("""
                module Probe.MutationMaskRev

                error GateError {
                  Closed
                }

                pure Guard(open: Boolean, v: Integer): Integer
                  rejects GateError
                  check open rejects GateError.Closed
                {
                  return v

                  verify "passes when open" {
                    (true, 7) == 7
                    (false, 7) rejects GateError.Closed
                  }
                }

                pure Use(a: Integer, b: Integer): Integer
                  rejects GateError
                {
                  return Guard(a < b, a)

                  verify "use" {
                    (1, 2) == 1
                    (3, 2) rejects GateError.Closed
                  }
                }
                """)).Variants,
            v => v.Variant.TargetFqn == "Probe.MutationMaskRev.Use" && v.Variant.Original == "<"
                && v.Variant.Replacement == "<=").EquivalenceAssessment;

        Assert.Equal(
            new EquivalenceAssessment(
                EquivalenceVerdict.Disproved, Witness: "a = 0, b = 0", Row: "(0, 0) rejects GateError.Closed",
                EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput),
            assessment! with { Observation = null });
    }

    [Fact]
    public void Equivalence_ACalleesRejectionPayload_TakesTheCalleesArguments()
    {
        // The callee's payload reads the callee's own `a`, which the caller
        // passes as `a + 1`; the caller's `a` has the same name.
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline("""
                module Probe.MutationMaskPayload

                error GateError {
                  Closed(At: Integer)
                }

                pure Guard(open: Boolean, a: Integer): Integer
                  rejects GateError
                  check open rejects GateError.Closed(a)
                {
                  return a

                  verify "passes when open" {
                    (true, 7) == 7
                    (false, 7) rejects GateError.Closed(7)
                  }
                }

                pure Use(a: Integer, b: Integer): Integer
                  rejects GateError
                {
                  return Guard(a < b, a + 1)

                  verify "use" {
                    (1, 2) == 2
                    (3, 2) rejects GateError.Closed(4)
                  }
                }
                """)).Variants,
            v => v.Variant.TargetFqn == "Probe.MutationMaskPayload.Use" && v.Variant.Original == "<"
                && v.Variant.Replacement == "<=").EquivalenceAssessment;

        Assert.Equal(
            new EquivalenceAssessment(
                EquivalenceVerdict.Disproved, Witness: "a = 0, b = 0", Row: "(0, 0) rejects GateError.Closed(1)",
                EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput),
            assessment! with { Observation = null });
    }

    [Fact]
    public void Equivalence_ACalleeRejectingWithADifferentPayload_OffersTheKillingPayloadRow()
    {
        // `a > 50` -> `a >= 50`: Guard returns 0 whenever it passes, so the
        // two agree on every input Guard lets through. At a == 50 both reject,
        // with a different payload, and a caller sees the payload.
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline("""
                module Probe.MutationPayloadOnly

                error GateError {
                  Closed(Late: Boolean)
                }

                pure Guard(open: Boolean, late: Boolean): Integer
                  rejects GateError
                  check open rejects GateError.Closed(late)
                {
                  return 0

                  verify "passes when open" {
                    (true, true) == 0
                    (false, true) rejects GateError.Closed(true)
                  }
                }

                pure Use(a: Integer): Integer
                  rejects GateError
                {
                  return Guard(a > 100, a > 50)

                  verify "use" {
                    (200) == 0
                    (0) rejects GateError.Closed(false)
                  }
                }
                """)).Variants,
            v => v.Variant.TargetFqn == "Probe.MutationPayloadOnly.Use" && v.Variant.Original == ">"
                && v.Variant.Replacement == ">=" && v.Variant.Location.Column == 25).EquivalenceAssessment;

        Assert.Equal(
            new EquivalenceAssessment(
                EquivalenceVerdict.Disproved, Witness: "a = 50", Row: "(50) rejects GateError.Closed(false)",
                EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput),
            assessment! with { Observation = null });
        Assert.Equal(EquivalenceOutcomeKind.Rejected, assessment.Observation!.Original);
        Assert.Equal(EquivalenceOutcomeKind.Rejected, assessment.Observation.Variant);
        Assert.Equal("GateError.Closed(True)", assessment.Observation.VariantRejectionDisplay);
        Assert.Equal([new EquivalenceNamedValue("a", "50")], assessment.Observation.ComparedInput);
    }

    [Fact]
    public void Equivalence_AnOuterCheckAndCalleeRejectingWithDifferentPayloads_OffersTheOuterRow()
    {
        const string source = """
            module Probe.MutationNestedPayload

            error CapError {
              TooBig(Limit: Integer)
            }

            private pure Inner(n: Integer): Integer
              rejects CapError
              check n <= 100 rejects CapError.TooBig(200)
            {
              return n

              verify "inner" {
                (100) == 100
                (101) rejects CapError.TooBig(200)
              }
            }

            pure Outer(n: Integer): Integer
              rejects CapError
              check n >= 0 && n <= 100 rejects CapError.TooBig(100)
            {
              return Inner(n)

              verify "outer" {
                (0) == 0
                (100) == 100
                (-1) rejects CapError.TooBig(100)
              }
            }
            """;
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline(source)).Variants,
            result => result.Variant.TargetFqn == "Probe.MutationNestedPayload.Outer"
                && result.Variant.Op == MutationOp.CheckOperandDrop
                && result.Variant.Replacement == "n >= 0").EquivalenceAssessment;

        Assert.NotNull(assessment);
        Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
        Assert.EndsWith(" rejects CapError.TooBig(100)", assessment.Row, StringComparison.Ordinal);
        Assert.Equal("CapError.TooBig(200)", assessment.Observation!.VariantRejectionDisplay);
        AssertSuggestedRowKills(source, "verify \"outer\" {", assessment.Row!, result =>
            result.Variant.TargetFqn == "Probe.MutationNestedPayload.Outer"
            && result.Variant.Op == MutationOp.CheckOperandDrop
            && result.Variant.Replacement == "n >= 0");
    }

    [Fact]
    public void Equivalence_AMultiFieldRejection_OffersANamedRowThatCompilesAndKillsTheVariant()
    {
        const string source = """
            module Probe.MutationNamedPayload

            error E {
              Bad(A: Integer, B: Integer)
            }

            pure Cap(n: Integer): Integer
              rejects E
              check n >= 0 && n <= 10 rejects E.Bad { A: 1, B: 2 }
            {
              return n

              verify "cap" {
                (0) == 0
                (10) == 10
                (-1) rejects E.Bad { A: 1, B: 2 }
              }
            }
            """;
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline(source)).Variants,
            result => result.Variant.TargetFqn == "Probe.MutationNamedPayload.Cap"
                && result.Variant.Op == MutationOp.CheckOperandDrop
                && result.Variant.Replacement == "n >= 0").EquivalenceAssessment;

        Assert.NotNull(assessment);
        Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
        Assert.EndsWith(" rejects E.Bad { A: 1, B: 2 }", assessment.Row, StringComparison.Ordinal);
        AssertSuggestedRowKills(source, "(10) == 10", assessment.Row!, result =>
            result.Variant.TargetFqn == "Probe.MutationNamedPayload.Cap"
            && result.Variant.Op == MutationOp.CheckOperandDrop
            && result.Variant.Replacement == "n >= 0");
    }

    [Fact]
    public void Equivalence_AnAuthorVerifyLabelCannotHideAValidSuggestedRow()
    {
        const string source = """
            module Probe.Cap

            error E {
              Bad
            }

            pure Cap(n: Integer): Integer
              rejects E
              check n >= 0 && n < 11 rejects E.Bad
            {
              return n

              verify "equivalence candidate" {
                (0) == 0
                (10) == 10
                (-1) rejects E.Bad
              }
            }
            """;
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline(source)).Variants,
            result => result.Variant.TargetFqn == "Probe.Cap.Cap"
                && result.Variant.Op == MutationOp.CheckOperandDrop
                && result.Variant.Replacement == "n >= 0").EquivalenceAssessment;

        Assert.NotNull(assessment);
        Assert.Equal("(11) rejects E.Bad", assessment.Row);
        AssertSuggestedRowKills(source, "(10) == 10", assessment.Row!, result =>
            result.Variant.TargetFqn == "Probe.Cap.Cap"
            && result.Variant.Op == MutationOp.CheckOperandDrop
            && result.Variant.Replacement == "n >= 0");
    }

    [Fact]
    public void Equivalence_ACalleeRejectingThroughAnotherCheck_IsDisproved()
    {
        // `a > 4` -> `a >= 4`: both pass exactly when a > 5. At a == 4 the
        // original rejects through A and the variant through B, which a
        // caller sees.
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline("""
                module Probe.MutationOtherCheck

                error GateError {
                  A
                  B
                }

                pure Gate(x: Boolean, y: Boolean): Integer
                  rejects GateError
                  check x rejects GateError.A
                  check y rejects GateError.B
                {
                  return 0

                  verify "gate" {
                    (true, true) == 0
                    (false, true) rejects GateError.A
                    (true, false) rejects GateError.B
                  }
                }

                pure Use(a: Integer): Integer
                  rejects GateError
                {
                  return Gate(a > 4, a > 5)

                  verify "use" {
                    (9) == 0
                    (5) rejects GateError.B
                    (0) rejects GateError.A
                  }
                }
                """)).Variants,
            v => v.Variant.TargetFqn == "Probe.MutationOtherCheck.Use" && v.Variant.Original == ">"
                && v.Variant.Replacement == ">=" && v.Variant.Location.Column == 15).EquivalenceAssessment;

        Assert.Equal(
            new EquivalenceAssessment(EquivalenceVerdict.Disproved, Witness: "a = 4", Row: "(4) rejects GateError.A",
                EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput),
            assessment! with { Observation = null });
    }

    /// <summary>
    /// Checks for one member are one outcome even when a transposition changes
    /// the first failure. Payloads can widen an Integer to a Rational exactly.
    /// </summary>
    [Theory]
    [InlineData("Neg", "E.Neg", "E.Neg", "E.Neg", "E.Neg", "E.Neg")]
    [InlineData("Neg(At: Integer)", "E.Neg(0)", "E.Neg { At: 0 }", "E.Neg(0)", "E.Neg(0)", "E.Neg(0)")]
    [InlineData("Neg(At: Rational)", "E.Neg(n)", "E.Neg(n * 1.0)", "E.Neg(1.0)", "E.Neg(1.0)", "E.Neg(1.0)")]
    [InlineData("Neg(At: Rational)", "E.Neg(a + b)", "E.Neg { At: a + b }", "E.Neg(-1.0)", "E.Neg(-1.0)", "E.Neg(-2.0)")]
    public void Equivalence_TransposingOverTwoCalleeChecksThatRejectAlike_IsProved(
        string member, string first, string second, string firstRow, string secondRow, string outerRow)
    {
        var transpositions = CalleeCheckTranspositions(member, first, second, firstRow, secondRow, outerRow);

        Assert.Equal(2, transpositions.Count);
        Assert.All(transpositions, AssertProved);
    }

    [Theory]
    [InlineData("NegA\n  NegB", "E.NegA", "E.NegB", "E.NegA", "E.NegB", "E.NegA")]
    [InlineData("Neg(At: Integer)", "E.Neg(1)", "E.Neg { At: 2 }", "E.Neg(1)", "E.Neg(2)", "E.Neg(1)")]
    [InlineData("Neg(At: Rational)", "E.Neg(n)", "E.Neg(a - a + 1.0)", "E.Neg(1.0)", "E.Neg(1.0)", "E.Neg(1.0)")]
    [InlineData("Neg(At: Rational)", "E.Neg(a - b)", "E.Neg { At: a - b }", "E.Neg(-1.0)", "E.Neg(1.0)", "E.Neg(0.0)")]
    public void Equivalence_TransposingOverTwoCalleeChecksThatRejectApart_IsDisproved(
        string member, string first, string second, string firstRow, string secondRow, string outerRow)
    {
        var transpositions = CalleeCheckTranspositions(member, first, second, firstRow, secondRow, outerRow);

        Assert.Equal(2, transpositions.Count);
        Assert.All(transpositions, AssertDisprovedWithARejectsRow);
    }

    /// <summary>Two fieldless references carry the same alias rejection identity.</summary>
    [Fact]
    public void Equivalence_TwoCalleeChecksThatNameOneFieldlessAliasRejection_AreOneOutcome()
    {
        var transpositions = OuterTranspositions("""
            module Probe.CalleeChecks
            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is non-negative")
              verify "wire" {
                (0) == 0
                (-1) rejects OutOfRange
              }
            pure Inner(a: Integer, b: Integer): Integer
              rejects WireId.OutOfRange
              check a >= 0 rejects WireId.OutOfRange
              check b >= 0 rejects WireId.OutOfRange
            {
              return a + b

              verify "inner" {
                (1, 2) == 3
                (0, 0) == 0
                (-1, 0) rejects WireId.OutOfRange
                (0, -1) rejects WireId.OutOfRange
              }
            }
            pure Outer(a: Integer, b: Integer): Boolean
              rejects WireId.OutOfRange
            {
              return Inner(a, b) >= 0

              verify "outer" {
                (1, 2) == true
                (0, 0) == true
                (-1, -1) rejects WireId.OutOfRange
              }
            }
            """);

        Assert.Equal(2, transpositions.Count);
        Assert.All(transpositions, AssertProved);
    }

    [Theory]
    [InlineData("""
            pure Inner(a: Rational, b: Rational): Rational
              rejects E
              check a >= 0.0 rejects E.Neg
              check b >= 0.0 rejects E.Neg
            {
              return a * 2.0 + b

              verify "inner" {
                (1.0, 2.0) == 4.0
                (-1.0, 0.0) rejects E.Neg
                (0.0, -1.0) rejects E.Neg
              }
            }
            pure Mid(a: Rational, b: Rational): Rational
              rejects E
            {
              return Inner(a, b) + 1.0

              verify "mid" {
                (1.0, 2.0) == 5.0
                (-1.0, -1.0) rejects E.Neg
              }
            }
            pure Outer(a: Rational, b: Rational): Boolean
              rejects E
            {
              return Mid(a, b) >= 0.0

              verify "outer" {
                (1.0, 2.0) == true
                (-1.0, -1.0) rejects E.Neg
              }
            }
            """, 2)]
    [InlineData("""
            pure First(x: Rational): Rational
              rejects E
              check x >= 0.0 rejects E.Neg
            {
              return x

              verify "first" {
                (1.0) == 1.0
                (-1.0) rejects E.Neg
              }
            }
            pure Second(y: Rational): Rational
              rejects E
              check y >= 0.0 rejects E.Neg
            {
              return y

              verify "second" {
                (1.0) == 1.0
                (-1.0) rejects E.Neg
              }
            }
            pure Outer(a: Rational, b: Rational): Boolean
              rejects E
            {
              return First(a) + Second(b) >= 0.0

              verify "outer" {
                (1.0, 2.0) == true
                (-1.0, -1.0) rejects E.Neg
              }
            }
            """, 1)]
    public void Equivalence_CalleeChecksOfOneMember_AreOneOutcomeAcrossCallees(string declarations, int count)
    {
        var transpositions = OuterTranspositions("module Probe.CalleeChecks\nerror E {\n  Neg\n}\n" + declarations);

        Assert.Equal(count, transpositions.Count);
        Assert.All(transpositions, AssertProved);
    }

    [Fact]
    public void Equivalence_TheFirstFailureAcrossInterleavedMembers_IsCompared()
    {
        var transpositions = OuterTranspositions("""
            module Probe.CalleeChecks
            error E {
              Neg
              Big
            }
            pure Inner(a: Rational, b: Rational): Rational
              rejects E
              check a >= 0.0 rejects E.Neg
              check b <= 10.0 rejects E.Big
              check b >= 0.0 rejects E.Neg
            {
              return a * 2.0 + b

              verify "inner" {
                (1.0, 2.0) == 4.0
                (0.0, 0.0) == 0.0
                (-1.0, 0.0) rejects E.Neg
                (0.0, 11.0) rejects E.Big
                (0.0, -1.0) rejects E.Neg
              }
            }
            pure Outer(a: Rational, b: Rational): Boolean
              rejects E
            {
              return Inner(a, b) >= 0.0

              verify "outer" {
                (1.0, 2.0) == true
                (0.0, 0.0) == true
                (-1.0, -1.0) rejects E.Neg
                (11.0, 11.0) rejects E.Big
              }
            }
            """);

        Assert.Equal(2, transpositions.Count);
        Assert.All(transpositions, assessment =>
        {
            Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
            Assert.Null(assessment.DiagnosticCode);
            Assert.Null(assessment.Cause);
            Assert.Null(assessment.Sampling);
            Assert.NotNull(assessment.Observation);
            var originalRejected = assessment.Observation!.Original == EquivalenceOutcomeKind.Rejected
                && assessment.Observation.Variant == EquivalenceOutcomeKind.Returned
                && System.Text.RegularExpressions.Regex.IsMatch(assessment.Row ?? "", @"\) rejects E\.Big$");
            var variantRejected = assessment.Observation.Original == EquivalenceOutcomeKind.Returned
                && assessment.Observation.Variant == EquivalenceOutcomeKind.Rejected
                && assessment.Observation.VariantRejectionDisplay == "E.Big"
                && System.Text.RegularExpressions.Regex.IsMatch(assessment.Row ?? "", @"\) == true$");
            Assert.True(originalRejected || variantRejected,
                $"Expected one side to reject E.Big and the other to return true, got Row={assessment.Row}, Observation={assessment.Observation}");
        });
    }

    /// <summary>
    /// A record payload is compared by the record's declared equality, field
    /// by field, as the run compares it. Compared as one solver value, two
    /// records with equal fields could differ, and Z3 told apart a variant
    /// whose rejections the run found equal: a locked TRULIC3024.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Equivalence_ACalleeRecordPayload_IsComparedByItsFields(bool twoChecks, bool sameInputs)
    {
        var transpositions = OuterTranspositions(RecordPayloadModule(twoChecks ? "E.Neg(y)" : null, sameInputs));

        Assert.Equal(2, transpositions.Count);
        Assert.All(transpositions, AssertProved);
    }

    /// <summary>
    /// Both checks reject with Inner's first argument, so the transposed call
    /// rejects with the other record, whose Flag differs: a caller sees it.
    /// </summary>
    [Fact]
    public void Equivalence_ACalleeRecordPayloadWithAnotherField_IsDisproved()
    {
        var transpositions = OuterTranspositions(RecordPayloadModule("E.Neg(x)", sameInputs: false));

        Assert.Equal(2, transpositions.Count);
        Assert.All(transpositions, AssertDisprovedWithARejectsRow);
    }

    private static string RecordPayloadModule(string? second, bool sameInputs) => $$"""
        module Probe.CalleeChecks
        shape R {
          Flag: Boolean
        }
        error E {
          Neg(Item: R)
          Diff
        }
        pure Inner(x: R, y: R): Integer
          rejects E.Neg
          check x.Flag rejects E.Neg(x)
          {{(second is null ? "" : $"check y.Flag rejects {second}")}}
        {
          return 1;

          verify "inner" {
            (R { Flag: true }, R { Flag: true }) == 1
            (R { Flag: false }, R { Flag: true }) rejects E.Neg
            {{(second is null ? "" : "(R { Flag: true }, R { Flag: false }) rejects E.Neg")}}
          }
        }
        pure Outer(p: R, q: R): Boolean
          rejects {{(sameInputs ? "E" : "E.Neg")}}
          {{(sameInputs ? "check p == q rejects E.Diff" : "")}}
        {
          return Inner(p, q) >= 0;

          verify "outer" {
            (R { Flag: true }, R { Flag: true }) == true
            (R { Flag: false }, R { Flag: false }) rejects E.Neg
            {{(sameInputs ? "(R { Flag: true }, R { Flag: false }) rejects E.Diff" : "")}}
          }
        }
        """;

    private static void AssertProved(EquivalenceAssessment assessment)
    {
        Assert.Equal(EquivalenceVerdict.Proved, assessment.Verdict);
        Assert.Null(assessment.DiagnosticCode);
        Assert.Null(assessment.Cause);
    }

    private static void AssertDisprovedWithARejectsRow(EquivalenceAssessment assessment)
    {
        Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
        Assert.Null(assessment.DiagnosticCode);
        Assert.Null(assessment.Cause);
        Assert.Null(assessment.Sampling);
        Assert.Matches(@"\) rejects E\.\w+(\(.+\))?$", assessment.Row);
    }

    private List<EquivalenceAssessment> CalleeCheckTranspositions(
        string member, string first, string second, string firstRow, string secondRow, string outerRow) =>
        OuterTranspositions($$"""
            module Probe.CalleeChecks
            error E {
              {{member}}
            }
            pure Inner(a: Rational, b: Rational, n: Integer): Rational
              rejects E
              check a >= 0.0 rejects {{first}}
              check b >= 0.0 rejects {{second}}
            {
              return a * 2.0 + b

              verify "inner" {
                (1.0, 2.0, 1) == 4.0
                (0.0, 0.0, 1) == 0.0
                (-1.0, 0.0, 1) rejects {{firstRow}}
                (0.0, -1.0, 1) rejects {{secondRow}}
              }
            }
            pure Outer(a: Rational, b: Rational, n: Integer): Boolean
              rejects E
            {
              return Inner(a, b, n) >= 0.0

              verify "outer" {
                (1.0, 2.0, 1) == true
                (0.0, 0.0, 1) == true
                (-1.0, -1.0, 1) rejects {{outerRow}}
              }
            }
            """);

    private List<EquivalenceAssessment> OuterTranspositions(string source)
    {
        using var runner = new MutationRunner();
        return runner.Run(Baseline(source)).Variants
            .Where(v => v.Variant.TargetFqn == "Probe.CalleeChecks.Outer"
                && v.Variant.Op is MutationOp.ParameterTransposition or MutationOp.ArgumentTransposition)
            .Select(v => v.EquivalenceAssessment!)
            .ToList();
    }

    [Fact]
    public void Equivalence_ANegativeWitness_IsReadIntoTheRow()
    {
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline("""
                module Probe.MutationNegative

                error WidthError {
                  TooWide
                }

                pure Spread(w: Integer): Integer
                  rejects WidthError
                  check w >= -100 && w <= 100 rejects WidthError.TooWide
                {
                  if (w >= 0) {
                    return 10 + w
                  }
                  return 10 - w

                  verify "spread" {
                    (5) == 15
                    (-5) == 15
                    (101) rejects WidthError.TooWide
                  }
                }
                """)).Variants,
            v => v.Variant.Original == ">=" && v.Variant.Replacement == ">" && v.Variant.Location.Line == 9)
            .EquivalenceAssessment;

        Assert.Equal(
            new EquivalenceAssessment(EquivalenceVerdict.Disproved, Witness: "w = -100", Row: "(-100) == 110",
                EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput),
            assessment! with { Observation = null });
    }

    [Fact]
    public void Equivalence_ARejectionPayloadThatReadsTheInput_TakesTheWitnessValue()
    {
        // The row is a literal, so `TooWide(w)` is written with the input.
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline("""
                module Probe.MutationPayload

                error WidthError {
                  TooWide(Width: Integer)
                }

                pure Spread(w: Integer): Integer
                  rejects WidthError
                  check w < 100 rejects WidthError.TooWide(w)
                {
                  return 10 + w

                  verify "spread" {
                    (5) == 15
                    (101) rejects WidthError.TooWide(101)
                  }
                }
                """)).Variants,
            v => v.Variant.Original == "<" && v.Variant.Replacement == "<=").EquivalenceAssessment;

        Assert.Equal(
            new EquivalenceAssessment(
                EquivalenceVerdict.Disproved, Witness: "w = 100", Row: "(100) rejects WidthError.TooWide(100)",
                EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput),
            assessment! with { Observation = null });
    }

    [Fact]
    public void Equivalence_APayloadExpression_IsRenderedFromTheObservedValue()
    {
        // The whole-subject observation already evaluated the payload, so the
        // row uses that real field value instead of rewriting its expression.
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline("""
                module Probe.MutationPayloadIf

                error WidthError {
                  TooWide(Width: Integer)
                }

                pure Spread(w: Integer): Integer
                  rejects WidthError
                  check w < 100 rejects WidthError.TooWide(w > 200 ? 2 : 1)
                {
                  return 10 + w

                  verify "spread" {
                    (5) == 15
                    (101) rejects WidthError.TooWide(1)
                  }
                }
                """)).Variants,
            v => v.Variant.Original == "<" && v.Variant.Replacement == "<=").EquivalenceAssessment;

        Assert.Equal(
            new EquivalenceAssessment(
                EquivalenceVerdict.Disproved,
                Witness: "w = 100",
                Row: "(100) rejects WidthError.TooWide(1)",
                EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput),
            assessment! with { Observation = null });
    }

    [Fact]
    public void Equivalence_AConstructedPayload_IsRenderedFromTheObservedValue()
    {
        // The outcome identity is independent of the source payload form; the
        // observed field value renders as the positional constructor row.
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline("""
                module Probe.MutationPayloadBraces

                error WidthError {
                  TooWide(Width: Integer)
                }

                pure Spread(w: Integer): Integer
                  rejects WidthError
                  check w < 100 rejects WidthError.TooWide { Width: w > 200 ? 2 : 1 }
                {
                  return 10 + w

                  verify "spread" {
                    (5) == 15
                    (101) rejects WidthError.TooWide { Width: 1 }
                  }
                }
                """)).Variants,
            v => v.Variant.Original == "<" && v.Variant.Replacement == "<=").EquivalenceAssessment;

        Assert.Equal(
            new EquivalenceAssessment(
                EquivalenceVerdict.Disproved,
                Witness: "w = 100",
                Row: "(100) rejects WidthError.TooWide(1)",
                EvidenceKind: EquivalenceEvidenceKind.DistinguishedAtInput),
            assessment! with { Observation = null });
    }

    [Fact]
    public void EquivalenceProver_RefusesABodyThatRejects_AndAChangedRejection()
    {
        var baseline = Baseline("""
            module Probe.MutationRejecting

            error PickError {
              TooSmall
              TooBig
            }

            pure Pick(n: Integer): Integer
              rejects PickError.TooSmall
              check n >= 0 rejects PickError.TooSmall
            {
              return 1

              verify "pick" {
                (5) == 1
                (-1) rejects PickError.TooSmall
              }
            }

            pure Cap(n: Integer): Integer
              rejects PickError.TooBig
            {
              if (n > 10) {
                reject PickError.TooBig
              }
              return n

              verify "cap" {
                (5) == 5
                (11) rejects PickError.TooBig
              }
            }
            """);
        var module = baseline.Modules[0];
        var prover = new SmtEquivalenceProver();
        var pick = module.Declarations.OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>().Single(f => f.Name == "Pick");
        var cap = module.Declarations.OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>().Single(f => f.Name == "Cap");

        // The same condition, another error: whether the check passes is
        // unchanged, which error it names is not.
        var swapped = Trulic.Compiler.Syntax.TrulicParser.Parse(
            module.SyntaxTree.Text.Replace(
                "check n >= 0 rejects PickError.TooSmall",
                "check n >= 0 rejects PickError.TooBig",
                StringComparison.Ordinal));
        var rejection = prover.Check(module, baseline.Modules, Variant(swapped, pick), default);
        // A body with a `reject` statement is a partiality the encoder does
        // not model.
        var body = prover.Check(module, baseline.Modules, Variant(module, cap), default);

        Assert.Equal(
            EquivalenceAssessment.Refused(
                "TRULIC3006",
                "the variant changes the error a check rejects with; the equivalence check decides where a check passes, not which error it names"),
            rejection);
        Assert.Equal(
            EquivalenceAssessment.Refused(
                "TRULIC3006",
                "the target function's body rejects; the equivalence check models its `check` preconditions, not a body's rejections"),
            body);
    }

    private static MutationVariant Variant(
        Trulic.Compiler.Syntax.ParsedModule mutatedModule,
        Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax original) =>
        new(
            mutatedModule,
            mutatedModule.Name + "." + original.Name,
            MutationOp.RejectionKindSwap,
            original.Location,
            null,
            "before",
            "after",
            MutationSubjectKind.Function);

    [Fact]
    public void EquivalenceProver_RefusesNonFunctionAndConstrainedSubjects()
    {
        // Direct prover-contract pins: a subject outside the attempted
        // fragment refuses positively rather than guessing.
        var baseline = Baseline("""
            module Probe.MutationProverScope

            pure Id(n: Integer): Integer
            {
              return n

              verify "id" {
                (4) == 4
              }
            }
            """);
        var module = baseline.Modules[0];
        var prover = new SmtEquivalenceProver();

        // A target that is not a function in the module refuses.
        var phantom = new MutationVariant(
            module, "Probe.MutationProverScope.Phantom",
            MutationOp.RelationalSwap, new Trulic.Compiler.Syntax.SourceLocation(1, 1), null, "<", "<=");
        var refusal = prover.Check(module, baseline.Modules, phantom, default);
        Assert.Equal(EquivalenceVerdict.Refused, refusal.Verdict);
        Assert.Equal(
            "no function `Phantom` is declared in the original module",
            refusal.Cause);
    }

    [Fact]
    public void Equivalence_DoesNotBorrowASameNamedFunctionForAnAliasSubject()
    {
        var baseline = Baseline("""
            module Probe.MutationKindCollision

            type Pick: Integer
              check value > 0 rejects BadPick

            pure Pick(n: Integer): Integer
            {
              return n

              verify "Identity" {
                (1) == 1
              }
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        var variant = Assert.Single(report.Variants, result => result.Variant.Op == MutationOp.RelationalSwap);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, variant.Outcome);
        Assert.Equal(0, variant.OracleRowCount);
        Assert.Equal(0, variant.DisqualifiedRowCount);
        Assert.Equal(0, variant.ExecutedRowCount);
        Assert.False(variant.SiteReached);
        Assert.Equal(EquivalenceVerdict.Disproved, variant.EquivalenceAssessment?.Verdict);
        Assert.Equal("value = 0", variant.EquivalenceAssessment?.Witness);
        Assert.Equal("(0) rejects BadPick", variant.EquivalenceAssessment?.Row);
        Assert.Equal(2, report.DenominatorSize);
        Assert.Equal(2, report.IndistinguishableCount);
    }

    [Theory]
    [InlineData("value == value rounded Floor by 0.01", "value == value rounded Ceiling by 0.01", "Proved")]
    [InlineData("value >= 0.0", "value > 0.0", "Disproved")]
    [InlineData("3.0 * value == 1.0", "3.0 * value == 2.0", "Disproved")]
    [InlineData("value * value == 2.0", "value * value == 3.0", "Refused")]
    [InlineData("value >= -10.0", "value >= -11.0", "Proved")]
    public void AliasCheckEquivalence_UsesBaseDomainAndExactEvidence(
        string condition, string replacement, string expected)
    {
        var source = $$"""
            module Probe.AliasEquivalence
            type Amount: Rational
              check value >= -10.0 && value <= 10.0 rejects Range
              check {{condition}} rejects Invalid
            """;
        var baseline = Baseline(source);
        var changed = Baseline(source.Replace("check " + condition + " rejects Invalid",
            "check " + replacement + " rejects Invalid", StringComparison.Ordinal));
        var variant = new MutationVariant(changed.Modules[0], "Probe.AliasEquivalence.Amount",
            MutationOp.RelationalSwap, new Trulic.Compiler.Syntax.SourceLocation(4, 9), null,
            condition, replacement, MutationSubjectKind.TypeAlias);
        var assessment = new SmtEquivalenceProver().Check(baseline.Modules[0], baseline.Modules, variant, default);
        Assert.Equal(expected, assessment.Verdict.ToString());
        if (expected == "Disproved")
        {
            assessment = new EquivalenceChecker().Check(baseline.Modules[0], baseline.Modules, variant, default);
            Assert.NotNull(assessment.Witness);
            Assert.Equal(condition == "3.0 * value == 1.0"
                ? "((2.0 / 3.0)) rejects Invalid"
                : "(0.0) == 0.0", assessment.Row);
        }
        else
        {
            Assert.Null(assessment.Row);
        }
    }

    [Fact]
    public void CheckOperandDrop_DerivedAliasRepeatingItsBaseBounds_IsEquivalent()
    {
        var baseline = Baseline(DeadCodeAllowed, """
            module Probe.AliasOperandDrop

            type Rate: Decimal
              check value >= 0.0 && value <= 1.0 rejects InvalidRate
              verify "rate" {
                (0.0) == 0.0
                (1.0) == 1.0
              }

            type Discount: Rate
              check value >= 0.0 && value <= 1.0 rejects InvalidDiscount
            """);

        using var runner = new MutationRunner();
        var variants = runner.Run(baseline).Variants.Where(variant =>
            variant.Variant.TargetFqn == "Probe.AliasOperandDrop.Discount"
            && variant.Variant.Op == MutationOp.CheckOperandDrop).ToArray();

        Assert.Equal(2, variants.Length);
        Assert.All(variants, variant => Assert.Equal(MutationVariantOutcome.EquivalentProved, variant.Outcome));
    }

    [Fact]
    public void CheckOperandDrop_ReadableAliasWitnessStaysInsideTheBaseDomain()
    {
        const string source = """
            module Probe.AliasOperandWitnessDomain

            type AtLeastOne: Decimal
              check value >= 1.0 rejects BelowOne

            type Child: AtLeastOne
              check (value <= 0.0 || value >= 2.0) && value <= 3.0 rejects InvalidChild
            """;
        var baseline = Baseline(DeadCodeAllowed, source);
        var changed = Trulic.Compiler.Syntax.TrulicParser.Parse(
            source.Replace("(value <= 0.0 || value >= 2.0) && value <= 3.0", "value <= 3.0", StringComparison.Ordinal));
        var variant = new MutationVariant(changed, "Probe.AliasOperandWitnessDomain.Child",
            MutationOp.CheckOperandDrop, new Trulic.Compiler.Syntax.SourceLocation(7, 9), null,
            "(value <= 0.0 || value >= 2.0) && value <= 3.0", "value <= 3.0",
            MutationSubjectKind.TypeAlias);

        var assessment = new EquivalenceChecker().Check(baseline.Modules[0], baseline.Modules, variant, default);

        Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
        Assert.Equal("value = 1.9", assessment.Witness);
        Assert.Equal("(1.9) rejects InvalidChild", assessment.Row);
    }

    [Fact]
    public void CheckOperandDrop_AliasPayload_OffersTheMemberOnlyRowThatCompilesAndKillsTheVariant()
    {
        const string source = """
            module Probe.AliasPayloadRow

            error RangeError {
              Low(Limit: Integer)
            }

            type Level: Integer
              check value >= 0 && value <= 10 rejects RangeError.Low(0)
              verify "level" {
                (0) == 0
                (10) == 10
                (-1) rejects RangeError.Low
              }
            """;
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline(source)).Variants,
            result => result.Variant.TargetFqn == "Probe.AliasPayloadRow.Level"
                && result.Variant.Op == MutationOp.CheckOperandDrop
                && result.Variant.Replacement == "value >= 0").EquivalenceAssessment;

        Assert.NotNull(assessment);
        Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
        Assert.EndsWith(" rejects RangeError.Low", assessment.Row, StringComparison.Ordinal);
        Assert.DoesNotContain("Low(", assessment.Row, StringComparison.Ordinal);
        AssertSuggestedRowKills(source, "(10) == 10", assessment.Row!, result =>
            result.Variant.TargetFqn == "Probe.AliasPayloadRow.Level"
            && result.Variant.Op == MutationOp.CheckOperandDrop
            && result.Variant.Replacement == "value >= 0");
    }

    [Fact]
    public void CheckOperandDrop_AnAliasVerifyLabelCannotHideAValidSuggestedRow()
    {
        const string source = """
            module Probe.AliasLabel

            error RangeError {
              High
            }

            type Level: Integer
              check value >= 0 && value < 11 rejects RangeError.High
              verify "equivalence candidate 1" {
                (0) == 0
                (10) == 10
                (-1) rejects RangeError.High
              }
            """;
        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline(source)).Variants,
            result => result.Variant.TargetFqn == "Probe.AliasLabel.Level"
                && result.Variant.Op == MutationOp.CheckOperandDrop
                && result.Variant.Replacement == "value >= 0").EquivalenceAssessment;

        Assert.NotNull(assessment);
        Assert.Equal("(11) rejects RangeError.High", assessment.Row);
        AssertSuggestedRowKills(source, "(10) == 10", assessment.Row!, result =>
            result.Variant.TargetFqn == "Probe.AliasLabel.Level"
            && result.Variant.Op == MutationOp.CheckOperandDrop
            && result.Variant.Replacement == "value >= 0");
    }

    [Fact]
    public void CheckOperandDrop_AliasRejectionLookupStartsAtItsDeclaringModule()
    {
        const string unrelated = """
            module Probe.Unrelated

            error OtherError { Bad }

            type Level: Integer
              check value >= 0 rejects OtherError.Bad
            """;
        const string subject = """
            module Probe.Subject

            error SubjectError { TooHigh }

            type Level: Integer
              check value >= 0 && value < 11 rejects SubjectError.TooHigh
              verify "level" {
                (-1) rejects SubjectError.TooHigh
                (0) == 0
                (10) == 10
              }
            """;

        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline(unrelated, subject)).Variants,
            result => result.Variant.TargetFqn == "Probe.Subject.Level"
                && result.Variant.Op == MutationOp.CheckOperandDrop
                && result.Variant.Replacement == "value >= 0").EquivalenceAssessment;

        Assert.NotNull(assessment);
        Assert.Equal("(11) rejects SubjectError.TooHigh", assessment.Row);
    }

    [Theory]
    [InlineData("CheckOperandDrop", "value > 0", "true", null)]
    [InlineData("RelationalSwap", ">", ">=", "(0) rejects InvalidLevel")]
    public void AliasChecksThatShareARejectionName_OfferRowsThatCompileAndKill(
        string op, string original, string replacement, string? expectedRow)
    {
        const string source = """
            module Probe.SharedAliasRejection

            type Level: Integer
              check value > 0 rejects InvalidLevel
              check value <= 10 rejects InvalidLevel
              verify "level" {
                (1) == 1
                (10) == 10
                (11) rejects InvalidLevel
              }
            """;

        using var runner = new MutationRunner();
        var operation = Enum.Parse<MutationOp>(op);
        var assessment = Assert.Single(
            runner.Run(Baseline(source)).Variants,
            result => result.Variant.TargetFqn == "Probe.SharedAliasRejection.Level"
                && result.Variant.Op == operation
                && result.Variant.Original == original
                && result.Variant.Replacement == replacement).EquivalenceAssessment;

        Assert.NotNull(assessment);
        Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
        if (expectedRow is null)
            Assert.EndsWith(" rejects InvalidLevel", assessment.Row, StringComparison.Ordinal);
        else
            Assert.Equal(expectedRow, assessment.Row);
        AssertSuggestedRowKills(source, "(10) == 10", assessment.Row!, result =>
            result.Variant.TargetFqn == "Probe.SharedAliasRejection.Level"
            && result.Variant.Op == operation
            && result.Variant.Original == original
            && result.Variant.Replacement == replacement);
    }

    [Theory]
    [InlineData("Email", "value.contains(\"@\")", "true", "(\"\") rejects InvalidEmail")]
    [InlineData("Handle", "value.contains(\"@\") || value == \"anonymous\"", "value == \"anonymous\"", "(\"@\") == \"@\"")]
    public void CheckOperandDrop_StringAliasMembersProduceAConcreteKillingRow(
        string alias, string original, string replacement, string expectedRow)
    {
        const string source = """
            module Probe.StringAliases

            type Email: String
              check value.contains("@") rejects InvalidEmail
              verify "email" {
                ("a@b") == "a@b"
              }

            type Handle: String
              check value.contains("@") || value == "anonymous" rejects InvalidHandle
              verify "handle" {
                ("nobody") rejects InvalidHandle
              }
            """;

        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline(source)).Variants,
            result => result.Variant.TargetFqn == "Probe.StringAliases." + alias
                && result.Variant.Op == MutationOp.CheckOperandDrop
                && result.Variant.Original == original
                && result.Variant.Replacement == replacement).EquivalenceAssessment;

        Assert.NotNull(assessment);
        Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
        Assert.Equal(expectedRow, assessment.Row);
    }

    [Fact]
    public void CheckOperandDrop_StringLengthUsesCodePointsForAliasEquivalence()
    {
        const string source = """
            module Probe.GlyphAlias

            type Glyph: String
              check value.Length <= 1 || value == "😀" rejects InvalidGlyph
              verify "glyph" {
                ("a") == "a"
                ("ab") rejects InvalidGlyph
              }
            """;

        using var runner = new MutationRunner();
        var assessment = Assert.Single(
            runner.Run(Baseline(source)).Variants,
            result => result.Variant.TargetFqn == "Probe.GlyphAlias.Glyph"
                && result.Variant.Op == MutationOp.CheckOperandDrop
                && result.Variant.Replacement == "value.Length <= 1").EquivalenceAssessment;

        Assert.NotNull(assessment);
        Assert.Equal(EquivalenceVerdict.Refused, assessment.Verdict);
        Assert.Null(assessment.Row);
    }

    [Fact]
    public void CheckOperandDrop_StringLengthUsesCodePointsForFunctionEquivalence()
    {
        const string source = """
            module Probe.GlyphFunction

            error NameError { Invalid }

            pure Use(name: String): String
              rejects NameError
              check name.Length == 1 rejects NameError.Invalid
            {
              return "👍"

              verify "glyph" {
                ("a") == "👍"
                ("") rejects NameError.Invalid
              }
            }
            """;

        var module = TrulicParser.Parse(source);
        var candidate = TrulicParser.Parse(source.Replace(
            "check name.Length == 1 rejects NameError.Invalid",
            "check true rejects NameError.Invalid", StringComparison.Ordinal));
        var variant = new MutationVariant(candidate, "Probe.GlyphFunction.Use", MutationOp.CheckOperandDrop,
            new SourceLocation(7, 9), null, "name.Length == 1", "true", MutationSubjectKind.Function,
            RemovedOperand: "name.Length == 1");
        var assessment = new EquivalenceChecker().Check(module, [module], variant, default);

        Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
        Assert.Equal("(\"\") rejects NameError.Invalid", assessment.Row);
    }

    [Theory]
    [InlineData("import Probe.Lib { E, Point }", "", "Point")]
    [InlineData("import Probe.Lib as Lib { E, Point }", "shape Point { X: Integer }", "Lib.Point")]
    public void CheckOperandDrop_ValidatesAndRunsAPayloadRowInItsOwnerScope(
        string import, string localShape, string pointSpelling)
    {
        var library = TrulicParser.Parse("""
            module Probe.Lib
            shape Point { X: Integer }
            error E { Bad(Place: Point) }
            """);
        var source = $$"""
            module Probe.Use
            {{import}}
            {{localShape}}
            pure F(n: Integer): Integer
              rejects E
              check n >= 0 && n <= 100 rejects E.Bad({{pointSpelling}} { X: 200 })
            {
              return n

              verify "f" {
                (-1) rejects E.Bad({{pointSpelling}} { X: 200 })
                (0) == 0
                (100) == 100
              }
            }
            """;
        var module = TrulicParser.Parse(source);
        var candidate = TrulicParser.Parse(source.Replace(
            "check n >= 0 && n <= 100", "check n >= 0", StringComparison.Ordinal));
        var variant = new MutationVariant(candidate, "Probe.Use.F", MutationOp.CheckOperandDrop,
            new SourceLocation(6, 9), null, "n >= 0 && n <= 100", "n >= 0", MutationSubjectKind.Function,
            RemovedOperand: "n <= 100", RemovedConnective: "&&");

        var assessment = new EquivalenceChecker().Check(module, [library, module], variant, default);

        Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
        var match = System.Text.RegularExpressions.Regex.Match(
            assessment.Row ?? "",
            $@"^\((-?\d+)\) rejects E\.Bad\({System.Text.RegularExpressions.Regex.Escape(pointSpelling)} \{{ X: 200 \}}\)$");
        Assert.True(match.Success, $"Unexpected suggested row: {assessment.Row}");
        Assert.True(
            long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 100,
            $"Expected witness > 100 (violating dropped `n <= 100`), got {assessment.Row}");
    }

    private void AssertSuggestedRowKills(
        string source, string rowAnchor, string row, Predicate<MutationVariantResult> select)
    {
        var withRow = source.Replace(rowAnchor, rowAnchor + Environment.NewLine + "    " + row,
            StringComparison.Ordinal);
        Assert.NotEqual(source, withRow);
        using var runner = new MutationRunner();
        var variant = Assert.Single(runner.Run(Baseline(withRow)).Variants, select);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, variant.Outcome);
    }

    [Theory]
    [InlineData("value <= 1", "true", "(2) rejects InvalidAmount")]
    [InlineData("value >= 0 || value == -1", "value >= 0", "(-1) == -1")]
    public void AliasCheckEquivalence_DisproofNamesAConstructorRow(
        string condition, string replacement, string expectedRow)
    {
        var source = $$"""
            module Probe.AliasOperandWitness

            type Amount: Integer
              check {{condition}} rejects InvalidAmount
            """;
        var baseline = Baseline(source);
        var changed = Trulic.Compiler.Syntax.TrulicParser.Parse(
            source.Replace(condition, replacement, StringComparison.Ordinal));
        var variant = new MutationVariant(changed, "Probe.AliasOperandWitness.Amount",
            MutationOp.RelationalSwap, new Trulic.Compiler.Syntax.SourceLocation(4, 9), null,
            condition, replacement, MutationSubjectKind.TypeAlias);

        var assessment = new EquivalenceChecker().Check(
            baseline.Modules[0], baseline.Modules, variant, default);

        Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
        Assert.Equal(expectedRow, assessment.Row);
    }

    [Theory]
    [InlineData("Ceiling", "Proved")]
    [InlineData("positive boundary", "Disproved")]
    public void CheckEquivalence_DoesNotRequireAnUnchangedBodyToBeTotal(string replacement, string expected)
    {
        const string source = """
            module Probe.PartialCheckEquivalence
            error Problem {
              OffGrid
              Empty
            }
            pure Allocate(n: Rational): Rational
              rejects Problem
              check n == n rounded Floor by 0.01 rejects Problem.OffGrid
            {
              if (n == 0.0) { reject Problem.Empty }
              return n

              verify "whole" {
                (1.0) == 1.0
                (0.0) rejects Problem.Empty
                (0.0001) rejects Problem.OffGrid
              }
            }
            """;
        var actualSource = replacement == "positive boundary"
            ? source.Replace("n == n rounded Floor by 0.01", "n >= 0.0", StringComparison.Ordinal)
                .Replace("(0.0001)", "(-1.0)", StringComparison.Ordinal)
            : source;
        var baseline = Baseline(actualSource);
        var changedSource = replacement == "positive boundary"
            ? actualSource.Replace("n >= 0.0", "n > 0.0", StringComparison.Ordinal)
            : actualSource.Replace("Floor by 0.01", "Ceiling by 0.01", StringComparison.Ordinal);
        var changed = Trulic.Compiler.Syntax.TrulicParser.Parse(changedSource);
        var variant = new MutationVariant(changed, "Probe.PartialCheckEquivalence.Allocate",
            MutationOp.RelationalSwap, new Trulic.Compiler.Syntax.SourceLocation(5, 9), null,
            "Floor", replacement, MutationSubjectKind.Function);
        var result = new SmtEquivalenceProver().Check(baseline.Modules[0], baseline.Modules, variant, default);
        Assert.True(expected == result.Verdict.ToString(), $"Expected {expected}, got {result.Verdict}: {result.Cause}");
    }

    public static IEnumerable<object[]> AliasNumericDomains() =>
        from type in Trulic.Compiler.Analysis.SymbolTable.BuiltInTypeNames.Order(StringComparer.Ordinal)
        where Trulic.Compiler.Analysis.ConversionLatticePolicy.ConversionLatticePolicyFunctions.RankOf(type) > 0
        from depth in Enumerable.Range(0, 3)
        select new object[] { type, depth };

    [Theory]
    [MemberData(nameof(AliasNumericDomains))]
    public void AliasCheckEquivalence_PreservesParentDomains(string type, int depth)
    {
        string BaseType(int level) => level == 0 ? type : FormattableString.Invariant($"Parent{level - 1}");

        var parents = string.Join("\n", Enumerable.Range(0, depth).Select(index =>
            FormattableString.Invariant($"""
                type Parent{index}: {BaseType(index)}
                  check value >= {index - 2} rejects BadParent
                """)));
        var source = $"module Probe.ParentEquivalence\n{parents}\n"
            + $"type Amount: {BaseType(depth)}\n"
            + "  check value >= 1 rejects BadAmount\n";
        var baseline = Baseline(source);
        var changed = Trulic.Compiler.Syntax.TrulicParser.Parse(
            source.Replace("value >= 1", "value > 1", StringComparison.Ordinal));
        var variant = new MutationVariant(changed, "Probe.ParentEquivalence.Amount", MutationOp.RelationalSwap,
            new Trulic.Compiler.Syntax.SourceLocation(2, 1), null, ">=", ">", MutationSubjectKind.TypeAlias);
        var assessment = new EquivalenceChecker().Check(baseline.Modules[0], baseline.Modules, variant, default);
        Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
        Assert.Equal("value = 1", assessment.Witness);
        Assert.Equal(type == "Integer" ? "(1) == 1" : "(1.0) == 1.0", assessment.Row);
        Assert.Equal(9, AliasNumericDomains().Count());
    }

    [Theory]
    [InlineData(false, false, "Proved")]
    [InlineData(true, false, "Proved")]
    [InlineData(false, true, "Refused")]
    public void CheckEquivalence_UnusedInputsPermitProofButNeverPartialWitnesses(
        bool readsList, bool boundaryChange, string expected)
    {
        var condition = boundaryChange ? "n >= 0.0" : "n == n rounded Floor by 0.01";
        var source = $$"""
            module Probe.CheckProjection
            error Bad { Invalid }
            pure Allocate(n: Rational, weights: List<Rational>): Rational
              rejects Bad
              {{(readsList ? "check weights.Length > 0 rejects Bad.Invalid" : "")}}
              check {{condition}} rejects Bad.Invalid
            { return n }
            """;
        var original = Trulic.Compiler.Syntax.TrulicParser.Parse(source);
        var changed = Trulic.Compiler.Syntax.TrulicParser.Parse(boundaryChange
            ? source.Replace("n >= 0.0", "n > 0.0", StringComparison.Ordinal)
            : source.Replace("Floor", "Ceiling", StringComparison.Ordinal));
        var variant = new MutationVariant(changed, "Probe.CheckProjection.Allocate", MutationOp.RelationalSwap,
            new Trulic.Compiler.Syntax.SourceLocation(6, 9), null, condition, "changed", MutationSubjectKind.Function);
        var assessment = new SmtEquivalenceProver().Check(original, [original], variant, default);
        Assert.True(expected == assessment.Verdict.ToString(), assessment.Cause);
        Assert.Null(assessment.Witness);
        Assert.Null(assessment.Row);
    }

    [Fact]
    public void SameNamedFunctionIsExcludedButARealAliasCallerRemainsAnOracle()
    {
        var baseline = Baseline("""
            module Probe.MutationKindCollisionIndirect

            type Pick: Integer
              check value >= 0 rejects BadPick

            pure Pick(n: Integer): Integer
            {
              return n

              verify "Identity" {
                (1) == 1
              }
            }

            pure Use(p: Pick): Integer
            {
              return p

              verify "Zero enters the alias boundary" {
                (0) == 0
              }
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        // The row lands the constant 0 at the mutated `Pick`, which fails
        // `value > 0` on every path: the variant's build rejects it
        // (TRULIC2173, #751) before the row runs. The row still counts as
        // the variant's oracle.
        var variant = Assert.Single(report.Variants, result => result.Variant.Op == MutationOp.RelationalSwap);
        Assert.Equal(MutationVariantOutcome.DistinguishedByAnalysis, variant.Outcome);
        Assert.Equal(1, variant.OracleRowCount);
        Assert.Equal(0, variant.DisqualifiedRowCount);
        Assert.Equal(0, variant.ExecutedRowCount);
        Assert.False(variant.SiteReached);
        Assert.Null(variant.EquivalenceAssessment);
    }

    [Fact]
    public void SameNamedFunctionThatConsumesTheAlias_RemainsARealOracle()
    {
        var baseline = Baseline("""
            module Probe.MutationKindCollisionDirectReference

            type Pick: Integer
              check value >= 0 rejects BadPick

            pure Pick(p: Pick): Integer
            {
              return p

              verify "Zero enters the alias boundary" {
                (0) == 0
              }
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        // The row lands the constant 0 at the mutated `Pick`, which fails
        // `value > 0` on every path: the variant's build rejects it
        // (TRULIC2173, #751) before the row runs. The row still counts as
        // the variant's oracle.
        var variant = Assert.Single(report.Variants, result => result.Variant.Op == MutationOp.RelationalSwap);
        Assert.Equal(MutationVariantOutcome.DistinguishedByAnalysis, variant.Outcome);
        Assert.Equal(1, variant.OracleRowCount);
        Assert.Equal(0, variant.DisqualifiedRowCount);
        Assert.Equal(0, variant.ExecutedRowCount);
        Assert.False(variant.SiteReached);
        Assert.Null(variant.EquivalenceAssessment);
    }

    [Fact]
    public void SameNamedFunctionWithALocalAliasReference_RemainsARealOracle()
    {
        var baseline = Baseline("""
            module Probe.MutationKindCollisionLocalReference

            type Pick: Integer
              check value >= 0 rejects BadPick

            pure Pick(n: Integer): Integer
              rejects Pick.BadPick
            {
              let p: Pick = n
              return p

              verify "Zero enters the alias boundary" {
                (0) == 0
                (-1) rejects Pick.BadPick
              }
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        // The function declares the alias's rejection (#751), so the mutated
        // `value > 0` rejects 0 as `Pick.BadPick` and the row that expects 0
        // fails. The rejection row names `Pick`, so it is no judge of it.
        var variant = Assert.Single(report.Variants, result => result.Variant.Op == MutationOp.RelationalSwap);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, variant.Outcome);
        Assert.Equal(1, variant.OracleRowCount);
        Assert.Equal(1, variant.DisqualifiedRowCount);
        Assert.Equal(1, variant.ExecutedRowCount);
        Assert.True(variant.SiteReached);
        Assert.Null(variant.EquivalenceAssessment);
        Assert.Equal(2, report.DenominatorSize);
        Assert.Equal(1, report.DistinguishedCount);
    }

    [Theory]
    [InlineData("value != None && value > 3 ? value : 0", "value: Option<Integer>", "Some(4)", 4, "&&")]
    [InlineData("(-5000000000000000000) - (-5000000000000000000)", "", "", 0, "-")]
    public void InvalidBodyEditsNeverReachTheRows(string expression, string parameters, string input, int expected, string original)
    {
        var baseline = Baseline($$"""
            module Test.Probe
            pure Read({{parameters}}): Integer {
              return {{expression}}
              verify "result" { ({{input}}) == {{expected}} }
            }
            """);
        using var runner = new MutationRunner();
        var edit = Assert.Single(runner.Run(baseline).Variants, v => v.Variant.Original == original && v.Variant.Op is MutationOp.BooleanConnectiveSwap or MutationOp.ArithmeticSwap);
        Assert.Equal(MutationVariantOutcome.DistinguishedByAnalysis, edit.Outcome);
        Assert.False(edit.CountsInDenominator);
        Assert.Equal(0, edit.ExecutedRowCount);
    }

    [Fact]
    public void ChangedGuardAndArithmeticMustStillProveTheReturnLanding()
    {
        var baseline = Baseline("""
            module Test.Probe

            type NonNegative: Integer
              check value >= 0 rejects Negative
              verify "limits" {
                (-1) rejects Negative
                (0) == 0
              }

            pure Adjust(i: Integer): NonNegative {
              if (i >= 0 && i < 10) {
                return i + 1
              }
              return 0

              verify "rows" {
                (2) == 3
                (0) == 1
                (10) == 0
                (-1) == 0
              }
            }
            """);
        using var runner = new MutationRunner();
        var report = runner.Run(baseline);
        var edits = report.Variants.Where(v => v.Variant.Op is MutationOp.BooleanConnectiveSwap or MutationOp.ArithmeticSwap);
        Assert.Equal(2, edits.Count());
        Assert.All(edits, edit =>
        {
            Assert.Equal(MutationVariantOutcome.DistinguishedByAnalysis, edit.Outcome);
            Assert.Equal(0, edit.ExecutedRowCount);
        });
    }

    [Theory]
    [InlineData("12 / (a + b)", "Rational")]
    [InlineData("12.mod(a + b)", "Integer")]
    [InlineData("12.rem(a + b)", "Integer")]
    public void ArithmeticEditsMustPreserveTheDivisorGuard(string expression, string result)
    {
        var baseline = Baseline($$"""
            module Test.Probe
            pure Divide(a: Integer, b: Integer): {{result}} {
              if (a + b != 0) { return {{expression}} }
              return 0
              verify "zero" { (0, 0) == 0 }
            }
            """);
        using var runner = new MutationRunner();
        var report = runner.Run(baseline);
        var edit = Assert.Single(report.Variants, v => v.Variant.Op == MutationOp.ArithmeticSwap && v.Variant.Original == "+");
        Assert.Equal(MutationVariantOutcome.DistinguishedByAnalysis, edit.Outcome);
    }

    [Fact]
    public void AVariantWhoseLandingNoLongerProves_IsDistinguishedByAnalysis()
    {
        // The landing gate judges each variant (#751, R2.5). The guard proves
        // that `i` is a valid WireId. The mutated check `value > 0` makes the
        // guarded `i = 0` fail it, so that variant does not build, though no
        // row lands 0. The mutated guard `i > 0` still proves its landing, so
        // its rows run.
        var baseline = Baseline("""
            module Probe.MutationLandingGate

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Make(i: Integer): Integer
            {
              if (i >= 0) {
                let w: WireId = i
                return w.Value
              }
              return 0

              verify "rows" {
                (5) == 5
                (-5) == 0
              }
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        var check = Assert.Single(report.Variants, v => v.Variant.SubjectKind == MutationSubjectKind.TypeAlias
            && v.Variant.Op == MutationOp.RelationalSwap);
        Assert.Equal(">", check.Variant.Replacement);
        Assert.Equal(MutationVariantOutcome.DistinguishedByAnalysis, check.Outcome);
        Assert.Equal(0, check.ExecutedRowCount);
        var guard = Assert.Single(report.Variants,
            v => v.Variant.SubjectKind == MutationSubjectKind.Function && v.Variant.Op == MutationOp.RelationalSwap);
        Assert.Equal(">", guard.Variant.Replacement);
        Assert.Equal(2, guard.ExecutedRowCount);
        Assert.NotEqual(MutationVariantOutcome.DistinguishedByAnalysis, guard.Outcome);
    }

    [Fact]
    public void AnAliasVariant_IsJudgedByTheLandingsOfTheModulesThatImportIt()
    {
        // The alias lives in one module and its only landing in another. The
        // mutated check `value > 0` makes the guarded `i = 0` fail it there,
        // so that variant does not build either (#751): every module that
        // can land a value of the alias reads its checks.
        var baseline = Baseline("""
            module Probe.MutationLandingLib

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")
            """, """
            module Probe.MutationLandingApp

            import Probe.MutationLandingLib

            pure Make(i: Integer): Integer
            {
              if (i >= 0) {
                let w: WireId = i
                return w.Value
              }
              return 0

              verify "rows" {
                (5) == 5
                (-5) == 0
              }
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        var check = Assert.Single(report.Variants, v => v.Variant.SubjectKind == MutationSubjectKind.TypeAlias
            && v.Variant.Op == MutationOp.RelationalSwap);
        Assert.Equal(">", check.Variant.Replacement);
        Assert.Equal(MutationVariantOutcome.DistinguishedByAnalysis, check.Outcome);
        Assert.Equal(0, check.ExecutedRowCount);
    }

    [Fact]
    public void ARecordCheckVariant_IsJudgedByTheRecordsLandings()
    {
        // A record is a landing too (#751, S6a). The guard proves that
        // `Account { Balance: i }` passes `Balance >= 0`. The mutated check
        // `Balance > 0` makes the guarded `i = 0` fail it, so that variant
        // does not build, though no row lands 0. The landing is the
        // function's; the variant is the shape's, so the shape's landings
        // across the module judge it.
        var baseline = Baseline("""
            module Probe.MutationRecordGate

            shape Account {
              Balance: Integer

              check Balance >= 0 rejects Negative("a balance is not negative")
            }

            pure Make(i: Integer): Integer
            {
              if (i >= 0) {
                let a = Account { Balance: i }
                return a.Balance
              }
              return 0

              verify "rows" {
                (5) == 5
                (-5) == 0
              }
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        var check = Assert.Single(report.Variants,
            v => v.Variant.SubjectKind == MutationSubjectKind.Shape && v.Variant.Replacement == ">");
        Assert.Equal(MutationVariantOutcome.DistinguishedByAnalysis, check.Outcome);
        Assert.Equal(0, check.ExecutedRowCount);
    }

    [Fact]
    public void AnArrowVariantWhoseRecordNoLongerProves_IsDistinguishedByAnalysis()
    {
        // An arrow's update owes its record's checks (#751, S6b). The guard
        // `when amount >= 0` proves `Balance + amount >= 0`; the mutated
        // `Balance - amount` breaks it, so that variant does not build.
        var baseline = Baseline("""
            module Probe.MutationArrowGate

            union Status {
              Open
            }

            shape Wallet {
              Balance: Integer
              Status: Status

              check Balance >= 0 rejects Negative("a wallet is never overdrawn")

              transitions on Status {
                Deposit(amount: Integer) {
                  Open => Open when amount >= 0 && amount <= 1000 && Balance <= 1000000
                    with { Balance: Balance + amount }
                  Open => Open
                }

                verify "w" {
                  Deposit(Wallet { Balance: 1, Status: Status.Open }, 2) is { Balance: 3, Status: Status.Open }
                  Deposit(Wallet { Balance: 1, Status: Status.Open }, -1) is { Balance: 1, Status: Status.Open }
                }
              }
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        var minus = Assert.Single(report.Variants,
            v => v.Variant.Op == MutationOp.ArithmeticSwap && v.Variant.Replacement == "-"
                && v.Variant.SubjectKind == MutationSubjectKind.Shape);
        Assert.Equal(MutationVariantOutcome.DistinguishedByAnalysis, minus.Outcome);
        Assert.Equal(0, minus.ExecutedRowCount);
    }

    [Fact]
    public void EverySubjectKind_HasAPinnedBranchTableOutcome()
    {
        var baseline = Baseline("""
            module Probe.MutationBranchKindCollision

            pure Pick(n: Integer): Integer
            {
              if (n > 0) { return 1 }
              return 0

              verify "positive" {
                (1) == 1
                (0) == 0
              }
            }
            """);
        var site = Assert.Single(baseline.BranchTables["Probe.MutationBranchKindCollision.Pick"]);
        var location = site.Outcomes[0].Location;
        var module = baseline.Modules[0];
        var functionVariant = new MutationVariant(
            module, "Probe.MutationBranchKindCollision.Pick", MutationOp.RelationalSwap,
            location, null, ">", ">=", MutationSubjectKind.Function);
        var oracle = new MutationOracleIndex(baseline);

        var outcomes = Enum.GetValues<MutationSubjectKind>()
            .ToDictionary(
                subjectKind => subjectKind,
                subjectKind => oracle.RequiredSteps(functionVariant with { SubjectKind = subjectKind }).Count);

        Assert.Equal(6, outcomes.Count);
        Assert.Equal(1, outcomes[MutationSubjectKind.Function]);
        Assert.Equal(0, outcomes[MutationSubjectKind.Unknown]);
        Assert.Equal(0, outcomes[MutationSubjectKind.TypeAlias]);
        Assert.Equal(0, outcomes[MutationSubjectKind.Shape]);
        Assert.Equal(0, outcomes[MutationSubjectKind.Entity]);
        Assert.Equal(0, outcomes[MutationSubjectKind.Union]);
    }

    [Theory]
    [InlineData("value > 0", "(0) rejects BoundaryError.Invalid\n    (1) == 1", ">", ">=", "DistinguishedByRowFailure")]
    [InlineData("value >= 0", "(0) == 0\n    (-1) rejects BoundaryError.Invalid", ">=", ">", "DistinguishedByDefect")]
    [InlineData("value > 0 && value < 10", "(0) rejects BoundaryError.Invalid\n    (5) == 5", "&&", "||", "DistinguishedByRowFailure")]
    public void TypeAliasMutation_IsJudgedByItsOwnDirectRows(
        string condition, string rows, string original, string replacement,
        string expectedOutcome)
    {
        var baseline = Baseline($$"""
            module Probe.AliasMutationOracle

            error BoundaryError { Invalid }
            type Positive: Integer
              check {{condition}} rejects BoundaryError.Invalid
              verify "boundary" {
                {{rows}}
              }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        var variant = Assert.Single(
            report.Variants,
            v => v.Variant.Original == original && v.Variant.Replacement == replacement);
        Assert.Equal(MutationSubjectKind.TypeAlias, variant.Variant.SubjectKind);
        Assert.Equal(expectedOutcome, variant.Outcome.ToString());
        Assert.Equal(2, variant.OracleRowCount);
        Assert.Equal(0, variant.DisqualifiedRowCount);
        Assert.Equal(2, variant.ExecutedRowCount);
        Assert.True(variant.SiteReached);
    }

    [Fact]
    public void EquivalenceProver_ExternTaintCarriesTRULIC3013()
    {
        var library = Trulic.Compiler.Syntax.TrulicParser.Parse("""
            extern module Lib.Math impl "Math.impl.cs"
            public extern Magic(n: Integer): Integer
            """);
        var original = Trulic.Compiler.Syntax.TrulicParser.Parse("""
            module Probe.ExternEquivalence
            import Lib.Math

            pure Adjust(n: Integer): Integer {
              if (n > 0) { return Magic(n) }
              return 0
            }
            """);
        var mutated = Trulic.Compiler.Syntax.TrulicParser.Parse("""
            module Probe.ExternEquivalence
            import Lib.Math

            pure Adjust(n: Integer): Integer {
              if (n >= 0) { return Magic(n) }
              return 0
            }
            """);
        var variant = new MutationVariant(
            mutated, "Probe.ExternEquivalence.Adjust", MutationOp.RelationalSwap,
            new Trulic.Compiler.Syntax.SourceLocation(5, 9), null, ">", ">=",
            MutationSubjectKind.Function);

        var assessment = new SmtEquivalenceProver().Check(
            original, [library, original], variant, default);

        Assert.Equal(EquivalenceVerdict.Refused, assessment.Verdict);
        Assert.Equal("TRULIC3013", assessment.DiagnosticCode);
        Assert.Contains("Magic", assessment.Cause, StringComparison.Ordinal);
    }

    [Fact]
    public void EquivalenceProver_InternalFailureCarriesTRULIC8001()
    {
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse("""
            module Probe.InternalEquivalence
            pure Id(n: Integer): Integer
            {
              return n

              verify "identity" {
                (1) == 1
              }
            }
            """);
        AssertAnalysisClean(module);
        var malformed = new MutationVariant(
            null!, "Probe.InternalEquivalence.Id", MutationOp.RelationalSwap,
            new Trulic.Compiler.Syntax.SourceLocation(2, 1), null, ">", ">=",
            MutationSubjectKind.Function);

        var assessment = new SmtEquivalenceProver().Check(
            module, [module], malformed, default);

        Assert.Equal(EquivalenceVerdict.Refused, assessment.Verdict);
        Assert.Equal("TRULIC8001", assessment.DiagnosticCode);
        Assert.Contains("internal error", assessment.Cause, StringComparison.Ordinal);
    }

    [Fact]
    public void Equivalence_ClassifyBoundaryVariants_AreProvedEquivalent()
    {
        var baseline = Baseline("""
            module Probe.MrrClassification

            error MrrError { Negative }

            type MrrAmount: Decimal
              check value >= 0.0 rejects MrrError.Negative

            shape MrrMovement {
              NewMrr: Rational
              ExpansionMrr: Rational
              ContractionMrr: Rational
              ChurnedMrr: Rational

              example NoMovement {
                NewMrr: 0.0
                ExpansionMrr: 0.0
                ContractionMrr: 0.0
                ChurnedMrr: 0.0
              }
            }

            pure Classify(startMrr: MrrAmount, endMrr: MrrAmount): MrrMovement
            {
              if (startMrr <= 0.0) {
                if (endMrr <= 0.0) { return MrrMovement { NewMrr: 0.0, ExpansionMrr: 0.0, ContractionMrr: 0.0, ChurnedMrr: 0.0 } }
                return MrrMovement { NewMrr: endMrr, ExpansionMrr: 0.0, ContractionMrr: 0.0, ChurnedMrr: 0.0 }
              }
              let delta = endMrr - startMrr
              if (delta > 0.0) {
                return MrrMovement { NewMrr: 0.0, ExpansionMrr: delta, ContractionMrr: 0.0, ChurnedMrr: 0.0 }
              }
              return MrrMovement { NewMrr: 0.0, ExpansionMrr: 0.0, ContractionMrr: 0.0 - delta, ChurnedMrr: 0.0 }

              verify "movement" {
                (0.0, 0.0) == MrrMovement.NoMovement
                (0.0, 5.0) == MrrMovement { NewMrr: 5.0, ExpansionMrr: 0.0, ContractionMrr: 0.0, ChurnedMrr: 0.0 }
                (5.0, 8.0) == MrrMovement { NewMrr: 0.0, ExpansionMrr: 3.0, ContractionMrr: 0.0, ChurnedMrr: 0.0 }
                (5.0, 5.0) == MrrMovement.NoMovement
              }
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);
        var boundaryVariants = report.Variants
            .Where(v => v.Variant.TargetFqn.EndsWith(".Classify", StringComparison.Ordinal)
                && v.Variant.Op == MutationOp.RelationalSwap
                && (v.Variant.Original == "<=" || v.Variant.Original == ">")
                && v.EquivalenceAssessment is not null)
            .ToList();

        Assert.Equal(2, boundaryVariants.Count);
        Assert.All(boundaryVariants, variant =>
        {
            Assert.Equal(EquivalenceVerdict.Proved, variant.EquivalenceAssessment!.Verdict);
            Assert.Equal(MutationVariantOutcome.EquivalentProved, variant.Outcome);
        });
    }
}
