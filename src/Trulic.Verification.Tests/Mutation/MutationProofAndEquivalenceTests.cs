using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// The two opt-in SMT tiers (ADR-0019): the proof tier — re-discharging the
/// baseline-Verified proofs of the mutated declaration and upgrading an
/// otherwise-indistinguishable variant on a Verified→Failed/Refused flip —
/// and the lazy equivalence slot, whose refusals leave the variant
/// Indistinguishable and MARKED unassessed, never silently Equivalent.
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

    private MutationBaseline Baseline(string source)
    {
        var path = Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".trulic");
        File.WriteAllText(path, source);
        var result = MutationBaseline.Run(new[] { path });
        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");
        return result.Value;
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
          proof "zero stays zero" forall (n) where n == 0 {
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
            r.EntryName.StartsWith("proof_", StringComparison.Ordinal)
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

    // ---- Equivalence slot -----------------------------------------------------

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
        var withoutCheck = runner.Run(baseline);
        var candidate = Assert.Single(withoutCheck.Variants);
        Assert.Equal(MutationOp.BooleanConnectiveSwap, candidate.Variant.Op);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, candidate.Outcome);
        Assert.False(candidate.EquivalenceUnassessed);

        var withCheck = runner.Run(baseline, new MutationRunOptions { CheckEquivalence = true });
        var proved = Assert.Single(withCheck.Variants);
        Assert.Equal(MutationVariantOutcome.EquivalentProved, proved.Outcome);
        Assert.False(proved.EquivalenceUnassessed);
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
        Assert.False(variant.EquivalenceUnassessed);
        Assert.True(variant.CountsInDenominator);
    }

    [Fact]
    public void Equivalence_Refusal_MarksTheVariantUnassessed_NeverEquivalent()
    {
        // The subject carries a `check`/`rejects` contract, which the v1
        // fragment refuses positively (the synthetic proof does not model the
        // constrained domain): both indistinguishable variants stay standing,
        // marked equivalence-unassessed.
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
        Assert.All(indistinguishable, v => Assert.True(v.EquivalenceUnassessed));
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
            prover.Check(module, baseline.Modules, phantom, default));
    }
}
