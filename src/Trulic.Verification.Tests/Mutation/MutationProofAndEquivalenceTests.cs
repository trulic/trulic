using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// The two SMT tiers (ADR-0019): the opt-in proof tier — re-discharging the
/// baseline-Verified proofs of the mutated declaration and upgrading an
/// otherwise-indistinguishable variant on a Verified→Failed/Refused flip —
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

    private MutationBaseline Baseline(params string[] sources)
    {
        var paths = sources.Select(source =>
        {
            var path = Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".trulic");
            File.WriteAllText(path, source);
            return path;
        }).ToList();
        var result = MutationBaseline.Run(paths);
        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");
        return result.Value;
    }

    private static void AssertAnalysisClean(params Trulic.Compiler.Ast.ModuleDecl[] modules)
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
          verify "sign" {
            (5) == 1
          }
          verify "zero stays zero" forall (n) where n == 0 {
            (n) == 0
          }
        {
          if (n > 0) {
            return 1;
          } else {
            return 0;
          }
        }
        """;

    [Fact]
    public void ProofTier_OffByDefault_LeavesTheVariantIndistinguishable()
    {
        var baseline = Baseline(ProofTierSource);
        Assert.Contains(baseline.Results, r =>
            r.EntryName.StartsWith("forall_", StringComparison.Ordinal)
            && r.State == VerificationState.Verified);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        var variant = Assert.Single(report.Variants);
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

    /// <summary>
    /// A rounded division the forall tier sees two ways (#922). Z3 proves the
    /// whole-number `Floor` and refuses `Ceiling`, so the same claim is proven
    /// over one mode and sampled over the other. The rows sit where both modes
    /// agree, so the rounding flip is row-indistinguishable.
    /// </summary>
    private static string RoundingTierSource(string mode, string claim) => $$"""
        module Probe.MutationForallTier

        pure Third(n: Integer): Integer
          verify "thirds that both modes agree on" {
            (9) == 3
            (0) == 0
          }
          verify "the claim" forall (n) where n >= 1 && n <= 1000 {
            {{claim}}
          }
        {
          return n / 3 rounded {{mode}} to 0;
        }
        """;

    private static MutationVariantResult RoundingFlip(MutationRunReport report) =>
        Assert.Single(report.Variants, v => v.Variant.Op == MutationOp.RoundingModeFlip);

    [Fact]
    public void ForallTier_ASampledClaim_JudgesTheVariant()
    {
        // `Ceiling` is sampled at baseline, and every third rounds up to at
        // least one. Flipped to `Floor`, a third of one is zero: the sampler
        // finds it, and the variant is distinguished.
        var baseline = Baseline(RoundingTierSource("Ceiling", "(n) >= 1"));
        var claim = Assert.Single(baseline.Results, r => r.EntryName == "forall_Third_the_claim");
        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.NotNull(claim.SampledCases);

        using var runner = new MutationRunner();
        var withTier = RoundingFlip(runner.Run(baseline, new MutationRunOptions { IncludeProofTier = true }));
        Assert.Equal(MutationVariantOutcome.DistinguishedByProof, withTier.Outcome);

        var withoutTier = RoundingFlip(runner.Run(baseline, new MutationRunOptions { CheckEquivalence = false }));
        Assert.Equal(MutationVariantOutcome.Indistinguishable, withoutTier.Outcome);
    }

    /// <summary>
    /// The forall tier re-samples a variant under the BASELINE's seed
    /// (ADR-0019: the seed is pinned to the original program), so the variant
    /// is judged on the case set the baseline held on. Rerun against the
    /// unmutated modules, the sampled claim reproduces the baseline row
    /// exactly — its message names the seed and the case count. A seed
    /// derived from anything else would draw other cases.
    /// </summary>
    [Fact]
    public void ForallTier_ReSamplesUnderTheBaselineSeed()
    {
        var baseline = Baseline(RoundingTierSource("Ceiling", "(n) >= 1"));
        var claim = Assert.Single(baseline.Results, r => r.EntryName == "forall_Third_the_claim");
        Assert.NotNull(claim.SampledCases);
        Assert.Contains("seed 0x", claim.Message, StringComparison.Ordinal);

        var rerun = MutationRunner.RerunForallClaims(
            baseline, baseline.Modules, moduleIndex: 0, "Third", System.Threading.CancellationToken.None);

        var again = Assert.Single(rerun.Results, r => r.EntryName == "forall_Third_the_claim");
        Assert.Equal(claim.State, again.State);
        Assert.Equal(claim.SampledCases, again.SampledCases);
        Assert.Equal(claim.Message, again.Message);
    }

    [Fact]
    public void ForallTier_AProvenClaimThatZ3NoLongerProves_JudgesTheVariant()
    {
        // `Floor` is proven at baseline. Flipped to `Ceiling`, Z3 refuses, and
        // the sampler would hold the claim. A proven claim is judged by Z3, so
        // the refusal is the flip, as it was before sampling took refusals.
        var baseline = Baseline(RoundingTierSource("Floor", "(n) >= 0"));
        var claim = Assert.Single(baseline.Results, r => r.EntryName == "forall_Third_the_claim");
        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.Null(claim.SampledCases);

        using var runner = new MutationRunner();
        var variant = RoundingFlip(runner.Run(baseline, new MutationRunOptions { IncludeProofTier = true }));
        Assert.Equal(MutationVariantOutcome.DistinguishedByProof, variant.Outcome);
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
              verify "positive passes through" {
                (5) == 5
                (0) == 0
                (0 - 3) == 0
              }
            {
              if (n > 0) {
                return n;
              }
              return 0;
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline, new MutationRunOptions { CheckEquivalence = true });

        var variant = Assert.Single(report.Variants);
        Assert.Equal(MutationVariantOutcome.EquivalentProved, variant.Outcome);
        Assert.Equal(EquivalenceVerdict.Proved, variant.EquivalenceAssessment?.Verdict);
        Assert.False(variant.CountsInDenominator);
        Assert.Equal(0, report.DenominatorSize);
    }

    [Fact]
    public void Equivalence_OptedIn_ProvesAnEquivalentVariant_AndExcludesItFromTheDenominator()
    {
        // `a && a` ≡ `a || a`: the connective swap is a genuinely equivalent
        // variant, provable inside the Boolean fragment.
        var baseline = Baseline("""
            module Probe.MutationEquivalent

            pure Both(a: Boolean): Boolean
              verify "both" {
                (true) == true
                (false) == false
              }
            {
              return a && a;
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
              verify "graded" {
                (5) == 0
                (20) == 1
              }
            {
              if (n < 10) {
                return 0;
              } else {
                return 1;
              }
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline, new MutationRunOptions { CheckEquivalence = true });

        var variant = Assert.Single(report.Variants);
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
              verify "zero" {
                (0) == 0
              }
            {
              if (n > 0) {
                return n + 0;
              }
              return 0;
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

    [Fact]
    public void Equivalence_Refusal_CarriesTheCause_NeverEquivalent()
    {
        // The subject carries a `check`/`rejects` contract, which the v1
        // fragment refuses positively (the synthetic proof does not model the
        // constrained domain): both indistinguishable variants stay standing
        // with the precise refusal code and cause.
        var baseline = Baseline("""
            module Probe.MutationEquivRefused

            error PickError {
              TooSmall
            }

            pure Pick(n: Integer): Integer
              rejects PickError
              check n >= 0 rejects PickError.TooSmall
              verify "pick" {
                (5) == 0
                (20) == 1
                (-1) rejects PickError.TooSmall
              }
            {
              if (n < 10) {
                return 0;
              }
              return 1;
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline, new MutationRunOptions { CheckEquivalence = true });

        var indistinguishable = report.Variants
            .Where(v => v.Outcome == MutationVariantOutcome.Indistinguishable)
            .ToList();
        Assert.Equal(2, indistinguishable.Count);
        Assert.All(indistinguishable, v =>
        {
            Assert.Equal(EquivalenceVerdict.Refused, v.EquivalenceAssessment?.Verdict);
            Assert.Equal("TRULIC3006", v.EquivalenceAssessment?.DiagnosticCode);
            Assert.Contains("check clause", v.EquivalenceAssessment?.Cause, StringComparison.Ordinal);
        });
        Assert.DoesNotContain(report.Variants, v => v.Outcome == MutationVariantOutcome.EquivalentProved);
    }

    [Fact]
    public void EquivalenceProver_RefusesNonFunctionAndConstrainedSubjects()
    {
        // Direct prover-contract pins: a subject outside the attempted
        // fragment refuses positively rather than guessing.
        var baseline = Baseline("""
            module Probe.MutationProverScope

            pure Id(n: Integer): Integer
              verify "id" {
                (4) == 4
              }
            {
              return n;
            }
            """);
        var module = baseline.Modules[0];
        var prover = new SmtEquivalenceProver();

        // A target that is not a function in the module refuses.
        var phantom = new MutationVariant(
            module, "Probe.MutationProverScope.Phantom",
            MutationOp.RelationalSwap, new Trulic.Compiler.Ast.SourceLocation(1, 1), null, "<", "<=");
        Assert.Equal(
            EquivalenceVerdict.Refused,
            prover.Check(module, baseline.Modules, phantom, default).Verdict);
    }

    [Fact]
    public void Equivalence_DoesNotBorrowASameNamedFunctionForAnAliasSubject()
    {
        var baseline = Baseline("""
            module Probe.MutationKindCollision

            type Pick: Integer
              check value > 0 rejects BadPick

            pure Pick(n: Integer): Integer
              verify "Identity" {
                (1) == 1
              }
            {
              return n;
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        var variant = Assert.Single(report.Variants);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, variant.Outcome);
        Assert.Equal(0, variant.OracleRowCount);
        Assert.Equal(0, variant.DisqualifiedRowCount);
        Assert.Equal(0, variant.ExecutedRowCount);
        Assert.False(variant.SiteReached);
        Assert.Equal(EquivalenceVerdict.Refused, variant.EquivalenceAssessment?.Verdict);
        Assert.Equal("TRULIC3006", variant.EquivalenceAssessment?.DiagnosticCode);
        Assert.Equal(
            "the target does not resolve to a function in both the original and variant modules",
            variant.EquivalenceAssessment?.Cause);
        Assert.Equal(1, report.DenominatorSize);
        Assert.Equal(1, report.IndistinguishableCount);
    }

    [Fact]
    public void SameNamedFunctionIsExcludedButARealAliasCallerRemainsAnOracle()
    {
        var baseline = Baseline("""
            module Probe.MutationKindCollisionIndirect

            type Pick: Integer
              check value >= 0 rejects BadPick

            pure Pick(n: Integer): Integer
              verify "Identity" {
                (1) == 1
              }
            {
              return n;
            }

            pure Use(p: Pick): Integer
              verify "Zero enters the alias boundary" {
                (0) == 0
              }
            {
              return p;
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        var variant = Assert.Single(report.Variants);
        Assert.Equal(MutationVariantOutcome.DistinguishedByDefect, variant.Outcome);
        Assert.Equal(1, variant.OracleRowCount);
        Assert.Equal(0, variant.DisqualifiedRowCount);
        Assert.Equal(1, variant.ExecutedRowCount);
        Assert.True(variant.SiteReached);
        Assert.Null(variant.EquivalenceAssessment);
        Assert.Equal(1, report.DenominatorSize);
        Assert.Equal(1, report.DistinguishedCount);
    }

    [Fact]
    public void SameNamedFunctionThatConsumesTheAlias_RemainsARealOracle()
    {
        var baseline = Baseline("""
            module Probe.MutationKindCollisionDirectReference

            type Pick: Integer
              check value >= 0 rejects BadPick

            pure Pick(p: Pick): Integer
              verify "Zero enters the alias boundary" {
                (0) == 0
              }
            {
              return p;
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        var variant = Assert.Single(report.Variants);
        Assert.Equal(MutationVariantOutcome.DistinguishedByDefect, variant.Outcome);
        Assert.Equal(1, variant.OracleRowCount);
        Assert.Equal(0, variant.DisqualifiedRowCount);
        Assert.Equal(1, variant.ExecutedRowCount);
        Assert.True(variant.SiteReached);
        Assert.Null(variant.EquivalenceAssessment);
        Assert.Equal(1, report.DenominatorSize);
        Assert.Equal(1, report.DistinguishedCount);
    }

    [Fact]
    public void SameNamedFunctionWithALocalAliasReference_RemainsARealOracle()
    {
        var baseline = Baseline("""
            module Probe.MutationKindCollisionLocalReference

            type Pick: Integer
              check value >= 0 rejects BadPick

            pure Pick(n: Integer): Integer
              verify "Zero enters the alias boundary" {
                (0) == 0
              }
            {
              let p: Pick = n;
              return p;
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        var variant = Assert.Single(report.Variants);
        Assert.Equal(MutationVariantOutcome.DistinguishedByDefect, variant.Outcome);
        Assert.Equal(1, variant.OracleRowCount);
        Assert.Equal(0, variant.DisqualifiedRowCount);
        Assert.Equal(1, variant.ExecutedRowCount);
        Assert.True(variant.SiteReached);
        Assert.Null(variant.EquivalenceAssessment);
        Assert.Equal(1, report.DenominatorSize);
        Assert.Equal(1, report.DistinguishedCount);
    }

    [Fact]
    public void EverySubjectKind_HasAPinnedBranchTableOutcome()
    {
        var baseline = Baseline("""
            module Probe.MutationBranchKindCollision

            pure Pick(n: Integer): Integer
              verify "positive" {
                (1) == 1
              }
            {
              if (n > 0) { return 1; }
              return 0;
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
        Assert.Equal(0, outcomes[MutationSubjectKind.Projection]);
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
              if (n > 0) { return Magic(n); }
              return 0;
            }
            """);
        var mutated = Trulic.Compiler.Syntax.TrulicParser.Parse("""
            module Probe.ExternEquivalence
            import Lib.Math

            pure Adjust(n: Integer): Integer {
              if (n >= 0) { return Magic(n); }
              return 0;
            }
            """);
        var variant = new MutationVariant(
            mutated, "Probe.ExternEquivalence.Adjust", MutationOp.RelationalSwap,
            new Trulic.Compiler.Ast.SourceLocation(5, 9), null, ">", ">=",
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
              verify "identity" {
                (1) == 1
              }
            {
              return n;
            }
            """);
        AssertAnalysisClean(module);
        var malformed = new MutationVariant(
            null!, "Probe.InternalEquivalence.Id", MutationOp.RelationalSwap,
            new Trulic.Compiler.Ast.SourceLocation(2, 1), null, ">", ">=",
            MutationSubjectKind.Function);

        var assessment = new SmtEquivalenceProver().Check(
            module, [module], malformed, default);

        Assert.Equal(EquivalenceVerdict.Refused, assessment.Verdict);
        Assert.Equal("TRULIC8001", assessment.DiagnosticCode);
        Assert.Contains("internal error", assessment.Cause, StringComparison.Ordinal);
    }

    [Fact]
    public void Equivalence_ClassifyBoundaryVariants_CarryThePreciseUnsupportedQualifiedExampleRefusal()
    {
        var baseline = Baseline("""
            module Probe.MrrClassification

            error MrrError { Negative }

            type MrrAmount: Decimal
              check value >= 0.0 rejects MrrError.Negative

            shape MrrMovement {
              NewMrr: Decimal
              ExpansionMrr: Decimal
              ContractionMrr: Decimal
              ChurnedMrr: Decimal

              example NoMovement {
                NewMrr: 0.0
                ExpansionMrr: 0.0
                ContractionMrr: 0.0
                ChurnedMrr: 0.0
              }
            }

            pure Classify(startMrr: MrrAmount, endMrr: MrrAmount): MrrMovement
              verify "movement" {
                (0.0, 0.0) == MrrMovement.NoMovement
                (0.0, 5.0) == MrrMovement { NewMrr: 5.0, ExpansionMrr: 0.0, ContractionMrr: 0.0, ChurnedMrr: 0.0 }
                (5.0, 8.0) == MrrMovement { NewMrr: 0.0, ExpansionMrr: 3.0, ContractionMrr: 0.0, ChurnedMrr: 0.0 }
                (5.0, 5.0) == MrrMovement.NoMovement
              }
            {
              if (startMrr <= 0.0) {
                if (endMrr <= 0.0) { return MrrMovement.NoMovement; }
                return MrrMovement { NewMrr: endMrr, ExpansionMrr: 0.0, ContractionMrr: 0.0, ChurnedMrr: 0.0 };
              }
              let delta = endMrr - startMrr;
              if (delta > 0.0) {
                return MrrMovement { NewMrr: 0.0, ExpansionMrr: delta, ContractionMrr: 0.0, ChurnedMrr: 0.0 };
              }
              return MrrMovement { NewMrr: 0.0, ExpansionMrr: 0.0, ContractionMrr: 0.0 - delta, ChurnedMrr: 0.0 };
            }
            """);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);
        var boundaryVariants = report.Variants
            .Where(v => v.Variant.TargetFqn.EndsWith(".Classify", StringComparison.Ordinal)
                && v.Variant.Op == MutationOp.RelationalSwap
                && (v.Outcome is MutationVariantOutcome.Indistinguishable
                    or MutationVariantOutcome.EquivalentProved)
                && (v.Variant.Original == "<=" || v.Variant.Original == ">"))
            .ToList();

        Assert.Equal(2, boundaryVariants.Count);
        Assert.All(boundaryVariants, variant =>
        {
            Assert.NotNull(variant.EquivalenceAssessment);
            Assert.Equal(EquivalenceVerdict.Refused, variant.EquivalenceAssessment.Verdict);
            Assert.Equal("TRULIC3007", variant.EquivalenceAssessment.DiagnosticCode);
            Assert.Equal(
                "encoder could not translate construct: qualified name `MrrMovement.NoMovement` is not a bound value projection",
                variant.EquivalenceAssessment.Cause);
            Assert.Equal(MutationVariantOutcome.Indistinguishable, variant.Outcome);
        });
    }
}
