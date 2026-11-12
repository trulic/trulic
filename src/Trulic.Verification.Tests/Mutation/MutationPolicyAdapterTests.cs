using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Docs;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Xunit;
using Policy = Trulic.Verification.MutationPolicy;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// Full-mapping pins for the <c>MutationPolicy.trulic</c> fold and its C#
/// adapter (<see cref="MutationOutcomePolicy"/>), per the N→M mapping rule:
/// every input state × reason to its outcome, with exact counts, so no state
/// can silently mis-bucket on the way into or out of the policy module. The
/// policy module itself additionally verifies through the runtime it governs
/// (<c>VerificationPolicyCorpusTests</c> sweeps every dogfooded module, where
/// an outcome no row takes is a TRULIC3005 error).
/// </summary>
public class MutationPolicyAdapterTests
{
    [Fact]
    public void GuidanceForComparison_CrossesEveryOutcomePair_WithExactCounts()
    {
        Assert.Equal(4, Enum.GetValues<DocComparisonEvidence>().Length);
        Assert.Equal(4, Enum.GetValues<DocMutationOutcomeKind>().Length);
        var expectedByDecisionInputs = new Dictionary<(DocComparisonEvidence, DocMutationOutcomeKind, bool), SurvivorGuidance>
        {
            [(DocComparisonEvidence.DistinguishedAtInput, DocMutationOutcomeKind.Returned, false)] = SurvivorGuidance.OfferRowNeutral,
            [(DocComparisonEvidence.DistinguishedAtInput, DocMutationOutcomeKind.Rejected, false)] = SurvivorGuidance.OfferRowNeutral,
            [(DocComparisonEvidence.DistinguishedAtInput, DocMutationOutcomeKind.Faulted, false)] = SurvivorGuidance.OfferRowNeutral,
            [(DocComparisonEvidence.DistinguishedAtInput, DocMutationOutcomeKind.Unknown, false)] = SurvivorGuidance.OfferRowNeutral,
            [(DocComparisonEvidence.DistinguishedAtInput, DocMutationOutcomeKind.Returned, true)] = SurvivorGuidance.OfferRowCandidateAccepted,
            [(DocComparisonEvidence.DistinguishedAtInput, DocMutationOutcomeKind.Rejected, true)] = SurvivorGuidance.OfferRowCandidateRejected,
            [(DocComparisonEvidence.DistinguishedAtInput, DocMutationOutcomeKind.Faulted, true)] = SurvivorGuidance.OfferRowNeutral,
            [(DocComparisonEvidence.DistinguishedAtInput, DocMutationOutcomeKind.Unknown, true)] = SurvivorGuidance.OfferRowNeutral,
            [(DocComparisonEvidence.SampledEquivalent, DocMutationOutcomeKind.Returned, false)] = SurvivorGuidance.AdviseDeletion,
            [(DocComparisonEvidence.SampledEquivalent, DocMutationOutcomeKind.Rejected, false)] = SurvivorGuidance.AdviseDeletion,
            [(DocComparisonEvidence.SampledEquivalent, DocMutationOutcomeKind.Faulted, false)] = SurvivorGuidance.AdviseDeletion,
            [(DocComparisonEvidence.SampledEquivalent, DocMutationOutcomeKind.Unknown, false)] = SurvivorGuidance.AdviseDeletion,
            [(DocComparisonEvidence.SampledEquivalent, DocMutationOutcomeKind.Returned, true)] = SurvivorGuidance.AdviseDeletion,
            [(DocComparisonEvidence.SampledEquivalent, DocMutationOutcomeKind.Rejected, true)] = SurvivorGuidance.AdviseDeletion,
            [(DocComparisonEvidence.SampledEquivalent, DocMutationOutcomeKind.Faulted, true)] = SurvivorGuidance.AdviseDeletion,
            [(DocComparisonEvidence.SampledEquivalent, DocMutationOutcomeKind.Unknown, true)] = SurvivorGuidance.AdviseDeletion,
            [(DocComparisonEvidence.Inconclusive, DocMutationOutcomeKind.Returned, false)] = SurvivorGuidance.ExplainInconclusive,
            [(DocComparisonEvidence.Inconclusive, DocMutationOutcomeKind.Rejected, false)] = SurvivorGuidance.ExplainInconclusive,
            [(DocComparisonEvidence.Inconclusive, DocMutationOutcomeKind.Faulted, false)] = SurvivorGuidance.ExplainInconclusive,
            [(DocComparisonEvidence.Inconclusive, DocMutationOutcomeKind.Unknown, false)] = SurvivorGuidance.ExplainInconclusive,
            [(DocComparisonEvidence.Inconclusive, DocMutationOutcomeKind.Returned, true)] = SurvivorGuidance.ExplainInconclusive,
            [(DocComparisonEvidence.Inconclusive, DocMutationOutcomeKind.Rejected, true)] = SurvivorGuidance.ExplainInconclusive,
            [(DocComparisonEvidence.Inconclusive, DocMutationOutcomeKind.Faulted, true)] = SurvivorGuidance.ExplainInconclusive,
            [(DocComparisonEvidence.Inconclusive, DocMutationOutcomeKind.Unknown, true)] = SurvivorGuidance.ExplainInconclusive,
            [(DocComparisonEvidence.OperationalLoss, DocMutationOutcomeKind.Returned, false)] = SurvivorGuidance.ExplainOperationalLoss,
            [(DocComparisonEvidence.OperationalLoss, DocMutationOutcomeKind.Rejected, false)] = SurvivorGuidance.ExplainOperationalLoss,
            [(DocComparisonEvidence.OperationalLoss, DocMutationOutcomeKind.Faulted, false)] = SurvivorGuidance.ExplainOperationalLoss,
            [(DocComparisonEvidence.OperationalLoss, DocMutationOutcomeKind.Unknown, false)] = SurvivorGuidance.ExplainOperationalLoss,
            [(DocComparisonEvidence.OperationalLoss, DocMutationOutcomeKind.Returned, true)] = SurvivorGuidance.ExplainOperationalLoss,
            [(DocComparisonEvidence.OperationalLoss, DocMutationOutcomeKind.Rejected, true)] = SurvivorGuidance.ExplainOperationalLoss,
            [(DocComparisonEvidence.OperationalLoss, DocMutationOutcomeKind.Faulted, true)] = SurvivorGuidance.ExplainOperationalLoss,
            [(DocComparisonEvidence.OperationalLoss, DocMutationOutcomeKind.Unknown, true)] = SurvivorGuidance.ExplainOperationalLoss,
        };
        Assert.Equal(32, expectedByDecisionInputs.Count);
        var expected = (
            from cell in expectedByDecisionInputs
            from original in Enum.GetValues<DocMutationOutcomeKind>()
            select new
            {
                Key = (Evidence: cell.Key.Item1, Original: original, Candidate: cell.Key.Item2, RowPresent: cell.Key.Item3),
                Value = cell.Value,
            }).ToDictionary(cell => cell.Key, cell => cell.Value);
        Assert.Equal(128, expected.Count);
        Assert.Equal(SurvivorGuidance.OfferRowNeutral,
            expected[(DocComparisonEvidence.DistinguishedAtInput, DocMutationOutcomeKind.Rejected,
                DocMutationOutcomeKind.Faulted, true)]);
        Assert.Equal(SurvivorGuidance.OfferRowCandidateAccepted,
            expected[(DocComparisonEvidence.DistinguishedAtInput, DocMutationOutcomeKind.Returned,
                DocMutationOutcomeKind.Returned, true)]);
        var counts = new Dictionary<SurvivorGuidance, int>();
        foreach (var (inputs, expectedGuidance) in expected)
        {
            var guidance = MutationOutcomePolicy.GuidanceFor(inputs.Evidence, inputs.Candidate, inputs.RowPresent);
            Assert.Equal(expectedGuidance, guidance);
            counts[guidance] = counts.GetValueOrDefault(guidance) + 1;
        }
        Assert.Equal(128, counts.Values.Sum());
        Assert.Equal(4, counts[SurvivorGuidance.OfferRowCandidateAccepted]);
        Assert.Equal(4, counts[SurvivorGuidance.OfferRowCandidateRejected]);
        Assert.Equal(24, counts[SurvivorGuidance.OfferRowNeutral]);
        Assert.Equal(32, counts[SurvivorGuidance.AdviseDeletion]);
        Assert.Equal(32, counts[SurvivorGuidance.ExplainInconclusive]);
        Assert.Equal(32, counts[SurvivorGuidance.ExplainOperationalLoss]);
    }

    [Fact]
    public void ApplyEquivalence_CoversTheWholeOutcomeVerdictGrid_WithExactCounts()
    {
        Assert.Equal(new[] { "Proved", "EquivalentBySampling", "Disproved", "Refused" }, Enum.GetNames<EquivalenceVerdict>());
        Assert.Equal(new[] { "Proved", "Sampled" }, typeof(Policy.EquivalenceEvidence).GetNestedType("Variants")!
            .GetNestedTypes().Select(type => type.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(9, Enum.GetValues<MutationVariantOutcome>().Length);
        var counts = new Dictionary<MutationVariantOutcome, int>();
        foreach (var outcome in Enum.GetValues<MutationVariantOutcome>())
        foreach (var verdict in Enum.GetValues<EquivalenceVerdict>())
        {
            var expected = outcome == MutationVariantOutcome.Indistinguishable ? verdict switch
            {
                EquivalenceVerdict.Proved => MutationVariantOutcome.EquivalentProved,
                EquivalenceVerdict.EquivalentBySampling => MutationVariantOutcome.EquivalentBySampling,
                _ => outcome,
            } : outcome;
            var actual = MutationOutcomePolicy.FromPolicy(MutationOutcomePolicy.ApplyEquivalence(MutationOutcomePolicy.ToPolicy(outcome), verdict));
            Assert.Equal(expected, actual);
            counts[actual] = counts.GetValueOrDefault(actual) + 1;
        }
        Assert.Equal(36, counts.Values.Sum());
        Assert.Equal(9, counts.Count);
        foreach (var outcome in Enum.GetValues<MutationVariantOutcome>())
            Assert.Equal(outcome is MutationVariantOutcome.EquivalentProved or MutationVariantOutcome.EquivalentBySampling ? 5
                : outcome == MutationVariantOutcome.Indistinguishable ? 2 : 4, counts[outcome]);
    }

    private static readonly Policy.RowState[] AllStates =
    {
        Policy.RowState.Verified, Policy.RowState.Failed,
        Policy.RowState.Unverified, Policy.RowState.Refused,
    };

    private static readonly Policy.RowReason[] AllReasons =
    {
        Policy.RowReason.NotApplicable, Policy.RowReason.Defect, Policy.RowReason.Infrastructure,
    };

    [Fact]
    public void SignalOf_MapsEveryStateReasonPair_WithExactCounts()
    {
        var expected = new Dictionary<(Policy.RowState, Policy.RowReason), Policy.RowSignal>
        {
            [(Policy.RowState.Verified, Policy.RowReason.NotApplicable)] = Policy.RowSignal.Agrees,
            [(Policy.RowState.Verified, Policy.RowReason.Defect)] = Policy.RowSignal.Agrees,
            [(Policy.RowState.Verified, Policy.RowReason.Infrastructure)] = Policy.RowSignal.Agrees,
            [(Policy.RowState.Failed, Policy.RowReason.NotApplicable)] = Policy.RowSignal.Distinguishes(Policy.DistinguishedBy.ByRowFailure),
            [(Policy.RowState.Failed, Policy.RowReason.Defect)] = Policy.RowSignal.Distinguishes(Policy.DistinguishedBy.ByRowFailure),
            [(Policy.RowState.Failed, Policy.RowReason.Infrastructure)] = Policy.RowSignal.Distinguishes(Policy.DistinguishedBy.ByRowFailure),
            [(Policy.RowState.Unverified, Policy.RowReason.NotApplicable)] = Policy.RowSignal.NoEvidence,
            [(Policy.RowState.Unverified, Policy.RowReason.Defect)] = Policy.RowSignal.Distinguishes(Policy.DistinguishedBy.ByDefect),
            [(Policy.RowState.Unverified, Policy.RowReason.Infrastructure)] = Policy.RowSignal.NoEvidence,
            [(Policy.RowState.Refused, Policy.RowReason.NotApplicable)] = Policy.RowSignal.NoEvidence,
            [(Policy.RowState.Refused, Policy.RowReason.Defect)] = Policy.RowSignal.NoEvidence,
            [(Policy.RowState.Refused, Policy.RowReason.Infrastructure)] = Policy.RowSignal.NoEvidence,
        };

        Assert.Equal(AllStates.Length * AllReasons.Length, expected.Count);
        var byOutcome = new Dictionary<string, int>();
        foreach (var state in AllStates)
        {
            foreach (var reason in AllReasons)
            {
                var actual = Policy.MutationPolicyFunctions.SignalOf(state, reason);
                Assert.Equal(expected[(state, reason)], actual);
                var kind = actual.GetType().Name
                    + (actual is Policy.RowSignal.Variants.Distinguishes d ? ":" + d.By.GetType().Name : "");
                byOutcome[kind] = byOutcome.GetValueOrDefault(kind) + 1;
            }
        }
        Assert.Equal(3, byOutcome["Agrees"]);
        Assert.Equal(3, byOutcome["Distinguishes:ByRowFailure"]);
        Assert.Equal(1, byOutcome["Distinguishes:ByDefect"]);
        Assert.Equal(5, byOutcome["NoEvidence"]);
    }

    [Fact]
    public void CombineSignals_FullThreeByThreePrecedence()
    {
        var distinguishes = Policy.RowSignal.Distinguishes(Policy.DistinguishedBy.ByRowFailure);
        var byDefect = Policy.RowSignal.Distinguishes(Policy.DistinguishedBy.ByDefect);
        var noEvidence = Policy.RowSignal.NoEvidence;
        var agrees = Policy.RowSignal.Agrees;

        // Distinguishing evidence dominates and keeps ITS channel.
        Assert.Equal(distinguishes, Policy.MutationPolicyFunctions.CombineSignals(distinguishes, agrees));
        Assert.Equal(distinguishes, Policy.MutationPolicyFunctions.CombineSignals(distinguishes, noEvidence));
        Assert.Equal(byDefect, Policy.MutationPolicyFunctions.CombineSignals(byDefect, distinguishes));
        // Evidence loss dominates agreement, upgrades on late evidence.
        Assert.Equal(byDefect, Policy.MutationPolicyFunctions.CombineSignals(noEvidence, byDefect));
        Assert.Equal(noEvidence, Policy.MutationPolicyFunctions.CombineSignals(noEvidence, noEvidence));
        Assert.Equal(noEvidence, Policy.MutationPolicyFunctions.CombineSignals(noEvidence, agrees));
        // Agreement is the identity.
        Assert.Equal(distinguishes, Policy.MutationPolicyFunctions.CombineSignals(agrees, distinguishes));
        Assert.Equal(noEvidence, Policy.MutationPolicyFunctions.CombineSignals(agrees, noEvidence));
        Assert.Equal(agrees, Policy.MutationPolicyFunctions.CombineSignals(agrees, agrees));
    }

    [Fact]
    public void Classify_MapsEveryGateAndSignal()
    {
        var byAnalysis = Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByAnalysis);
        // Analysis rejection dominates every other input.
        Assert.Equal(byAnalysis, Policy.MutationPolicyFunctions.Classify(true, false, Policy.RowSignal.Agrees));
        Assert.Equal(byAnalysis, Policy.MutationPolicyFunctions.Classify(true, true, Policy.RowSignal.NoEvidence));
        // Emptied oracle is next.
        Assert.Equal(
            Policy.MutationOutcome.NoIndependentOracle,
            Policy.MutationPolicyFunctions.Classify(false, true, Policy.RowSignal.Agrees));
        // Otherwise the folded evidence decides, channel preserved.
        Assert.Equal(
            Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByRowFailure),
            Policy.MutationPolicyFunctions.Classify(
                false, false, Policy.RowSignal.Distinguishes(Policy.DistinguishedBy.ByRowFailure)));
        Assert.Equal(
            Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByDefect),
            Policy.MutationPolicyFunctions.Classify(
                false, false, Policy.RowSignal.Distinguishes(Policy.DistinguishedBy.ByDefect)));
        Assert.Equal(
            Policy.MutationOutcome.Unassessed,
            Policy.MutationPolicyFunctions.Classify(false, false, Policy.RowSignal.NoEvidence));
        Assert.Equal(
            Policy.MutationOutcome.Indistinguishable,
            Policy.MutationPolicyFunctions.Classify(false, false, Policy.RowSignal.Agrees));
    }

    [Fact]
    public void ProofFlipDistinguishes_MapsAllFourStates()
    {
        var flips = new Dictionary<VerificationState, bool>
        {
            [VerificationState.Verified] = false,
            [VerificationState.Failed] = true,
            [VerificationState.Refused] = true,
            [VerificationState.Unverified] = false,
        };
        Assert.Equal(Enum.GetValues<VerificationState>().Length, flips.Count);
        foreach (var (state, expected) in flips)
            Assert.Equal(expected, MutationOutcomePolicy.ProofFlipDistinguishes(state));
        Assert.Equal(2, flips.Values.Count(v => v));
    }

    [Fact]
    public void ApplyProofTier_UpgradesOnlyIndistinguishable()
    {
        var indistinguishable = Policy.MutationOutcome.Indistinguishable;
        Assert.Equal(
            Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByProof),
            MutationOutcomePolicy.ApplyProofTier(indistinguishable, proofDistinguishes: true));
        Assert.Equal(
            indistinguishable,
            MutationOutcomePolicy.ApplyProofTier(indistinguishable, proofDistinguishes: false));
        var rowFailure = Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByRowFailure);
        Assert.Equal(rowFailure, MutationOutcomePolicy.ApplyProofTier(rowFailure, proofDistinguishes: true));
        Assert.Equal(
            Policy.MutationOutcome.NoIndependentOracle,
            MutationOutcomePolicy.ApplyProofTier(Policy.MutationOutcome.NoIndependentOracle, true));
        Assert.Equal(
            Policy.MutationOutcome.Unassessed,
            MutationOutcomePolicy.ApplyProofTier(Policy.MutationOutcome.Unassessed, true));
    }

    [Fact]
    public void ApplyEquivalence_ReclassifiesOnlyProvedIndistinguishable()
    {
        var indistinguishable = Policy.MutationOutcome.Indistinguishable;
        Assert.Equal(
            Policy.MutationOutcome.Equivalent(Policy.EquivalenceEvidence.Proved),
            MutationOutcomePolicy.ApplyEquivalence(indistinguishable, EquivalenceVerdict.Proved));
        Assert.Equal(
            indistinguishable,
            MutationOutcomePolicy.ApplyEquivalence(indistinguishable, EquivalenceVerdict.Disproved));
        Assert.Equal(
            indistinguishable,
            MutationOutcomePolicy.ApplyEquivalence(indistinguishable, EquivalenceVerdict.Refused));
        var rowFailure = Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByRowFailure);
        Assert.Equal(rowFailure, MutationOutcomePolicy.ApplyEquivalence(rowFailure, EquivalenceVerdict.Proved));
    }

    [Fact]
    public void CountsInDenominator_MapsEveryOutcome_WithExactCounts()
    {
        var expected = new Dictionary<Policy.MutationOutcome, bool>
        {
            [Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByRowFailure)] = true,
            [Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByDefect)] = true,
            [Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByProof)] = true,
            [Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByAnalysis)] = false,
            [Policy.MutationOutcome.Indistinguishable] = true,
            [Policy.MutationOutcome.NoIndependentOracle] = false,
            [Policy.MutationOutcome.Unassessed] = false,
            [Policy.MutationOutcome.Equivalent(Policy.EquivalenceEvidence.Proved)] = false,
            [Policy.MutationOutcome.Equivalent(Policy.EquivalenceEvidence.Sampled)] = false,
        };
        foreach (var (outcome, inDenominator) in expected)
            Assert.Equal(inDenominator, MutationOutcomePolicy.CountsInDenominator(outcome));
        Assert.Equal(4, expected.Values.Count(v => v));
        Assert.Equal(9, expected.Count);
        Assert.Equal(5, expected.Values.Count(v => !v));
    }

    [Fact]
    public void FromPolicy_CoversEveryPolicyOutcome_AndEveryEnumValue()
    {
        var mapping = new Dictionary<Policy.MutationOutcome, MutationVariantOutcome>
        {
            [Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByRowFailure)] = MutationVariantOutcome.DistinguishedByRowFailure,
            [Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByDefect)] = MutationVariantOutcome.DistinguishedByDefect,
            [Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByAnalysis)] = MutationVariantOutcome.DistinguishedByAnalysis,
            [Policy.MutationOutcome.Distinguished(Policy.DistinguishedBy.ByProof)] = MutationVariantOutcome.DistinguishedByProof,
            [Policy.MutationOutcome.Indistinguishable] = MutationVariantOutcome.Indistinguishable,
            [Policy.MutationOutcome.NoIndependentOracle] = MutationVariantOutcome.NoIndependentOracle,
            [Policy.MutationOutcome.Unassessed] = MutationVariantOutcome.Unassessed,
            [Policy.MutationOutcome.Equivalent(Policy.EquivalenceEvidence.Proved)] = MutationVariantOutcome.EquivalentProved,
            [Policy.MutationOutcome.Equivalent(Policy.EquivalenceEvidence.Sampled)] = MutationVariantOutcome.EquivalentBySampling,
        };
        foreach (var (policy, expected) in mapping)
            Assert.Equal(expected, MutationOutcomePolicy.FromPolicy(policy));

        // One side derived from the subject: the C# enum's values, all of
        // which must be reachable from a policy outcome — an enum value the
        // policy cannot produce is dead vocabulary.
        Assert.Equal(
            Enum.GetValues<MutationVariantOutcome>().OrderBy(v => v),
            mapping.Values.Distinct().OrderBy(v => v));
    }

    [Fact]
    public void CategorizeRow_SplitsDefectFromInfrastructure_AcrossAllStates()
    {
        static VerificationResult Row(VerificationState state, string? message) =>
            new("e", "f.trulic", 1, 1, state, message);

        // Unverified splits on the executor's no-outcome sentinel — the one
        // Unverified source on a variant run that is a harness gap, not a
        // defect the variant introduced.
        Assert.Equal(
            Policy.RowReason.Infrastructure,
            MutationOutcomePolicy.CategorizeRow(
                Row(VerificationState.Unverified, CapturingRunContext.NoOutcomeMessage)));
        Assert.Equal(
            Policy.RowReason.Defect,
            MutationOutcomePolicy.CategorizeRow(
                Row(VerificationState.Unverified, "System.DivideByZeroException: ...")));
        // Every other state carries no reason.
        Assert.Equal(
            Policy.RowReason.NotApplicable,
            MutationOutcomePolicy.CategorizeRow(Row(VerificationState.Verified, null)));
        Assert.Equal(
            Policy.RowReason.NotApplicable,
            MutationOutcomePolicy.CategorizeRow(Row(VerificationState.Failed, "boom")));
        Assert.Equal(
            Policy.RowReason.NotApplicable,
            MutationOutcomePolicy.CategorizeRow(Row(VerificationState.Refused, "declined")));
    }

    [Fact]
    public void FoldRows_SeedsWithAgrees_AndFoldsInOrder()
    {
        static VerificationResult Row(VerificationState state, string? message = null) =>
            new("e", "f.trulic", 1, 1, state, message);

        Assert.Equal(Policy.RowSignal.Agrees, MutationOutcomePolicy.FoldRows(Array.Empty<VerificationResult>()));
        Assert.Equal(
            Policy.RowSignal.Distinguishes(Policy.DistinguishedBy.ByRowFailure),
            MutationOutcomePolicy.FoldRows(new[]
            {
                Row(VerificationState.Verified),
                Row(VerificationState.Failed, "off by one"),
                Row(VerificationState.Verified),
            }));
        Assert.Equal(
            Policy.RowSignal.Distinguishes(Policy.DistinguishedBy.ByDefect),
            MutationOutcomePolicy.FoldRows(new[]
            {
                Row(VerificationState.Verified),
                Row(VerificationState.Unverified, "System.OverflowException: ..."),
            }));
        Assert.Equal(
            Policy.RowSignal.NoEvidence,
            MutationOutcomePolicy.FoldRows(new[]
            {
                Row(VerificationState.Verified),
                Row(VerificationState.Unverified, CapturingRunContext.NoOutcomeMessage),
            }));
        Assert.Equal(
            Policy.RowSignal.Agrees,
            MutationOutcomePolicy.FoldRows(new[]
            {
                Row(VerificationState.Verified),
                Row(VerificationState.Verified),
            }));
    }
}
