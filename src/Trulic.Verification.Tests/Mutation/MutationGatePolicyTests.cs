using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Verification.Mutation;
using Xunit;
using Policy = Trulic.Verification.MutationPolicy;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// The `compile mutate` gate and diagnostic decisions, exercised through the
/// C# adapter onto the dogfooded <c>MutationPolicy.trulic</c> functions —
/// full mappings, per the N-state → M-state rule: every (gate-selection)
/// combination, every measurement-loss branch, every exit-code branch, and
/// every outcome × visibility cell of the contract-diagnostic surface.
/// </summary>
public sealed class MutationGatePolicyTests
{
    [Theory]
    [InlineData(3, 1, false, false, 0)]
    [InlineData(3, 1, true, false, 3)]
    [InlineData(3, 1, false, true, 1)]
    // Every ratchet finding IS an indistinguishable variant, so the full
    // gate subsumes the ratchet — never a double count.
    [InlineData(3, 1, true, true, 3)]
    [InlineData(0, 0, true, true, 0)]
    public void MutateGateFindings_CountsExactlyTheSelectedGates(
        int indistinguishable, int fresh, bool failOnIndistinguishable, bool failOnNew, int expected)
    {
        Assert.Equal(expected, MutationOutcomePolicy.MutateGateFindings(
            indistinguishable, fresh, failOnIndistinguishable, failOnNew));
    }

    [Theory]
    [InlineData(true, "NoLoss", 0, 2)]
    [InlineData(true, "NoLoss", 5, 2)]
    [InlineData(true, "VariantsLost", 0, 2)]
    [InlineData(false, "VariantsLost", 0, 4)]
    [InlineData(false, "NothingAssessed", 0, 4)]
    // A finding outranks a loss: the run did measure something, and the
    // finding is the actionable half.
    [InlineData(false, "VariantsLost", 2, 3)]
    [InlineData(false, "NoLoss", 0, 0)]
    [InlineData(false, "NoLoss", 1, 3)]
    public void MutateExitCode_SeparatesRefusalFromLossAndFromGateFailure(
        bool baselineRefused, string loss, int findings, int expected)
    {
        Assert.Equal(expected, MutationOutcomePolicy.MutateExitCode(
            baselineRefused, LossNamed(loss), findings));
    }

    private static Policy.MutationLoss LossNamed(string name) => name switch
    {
        "NoLoss" => Policy.MutationLoss.NoLoss,
        "VariantsLost" => Policy.MutationLoss.VariantsLost,
        "NothingAssessed" => Policy.MutationLoss.NothingAssessed,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "unmapped loss shape"),
    };

    [Theory]
    // One outcome mix per row: (unassessed, no-oracle, assessed denominator).
    // A run that assessed a variant and lost none.
    [InlineData(0, 0, 1, true, "NoLoss")]
    // A variant the harness dropped. The CLI cannot reach this shape on
    // demand — it needs a codegen or host regression — so the policy seam is
    // where it is pinned; the other shape has four CLI tests (#979).
    [InlineData(1, 0, 1, true, "VariantsLost")]
    // Both shapes at once: the dropped variant is the one named, because it
    // is the more specific claim.
    [InlineData(1, 1, 0, true, "VariantsLost")]
    // Nothing entered the denominator and entanglement is why.
    [InlineData(0, 1, 0, true, "NothingAssessed")]
    // A no-oracle variant beside an assessed one: the run holds evidence.
    [InlineData(0, 1, 1, true, "NoLoss")]
    // An empty denominator with no no-oracle variant — every variant left it
    // by a door that carries evidence (analysis rejection, proved
    // equivalence), or the run derived none at all.
    [InlineData(0, 0, 0, true, "NoLoss")]
    // Without a selected gate the run is informational and reports no loss.
    [InlineData(1, 0, 1, false, "NoLoss")]
    [InlineData(0, 1, 0, false, "NoLoss")]
    public void MutateMeasurementLoss_NamesTheShapeTheRunLost(
        int unassessed, int noIndependentOracle, int denominator, bool gateSelected, string expected)
    {
        Assert.Equal(
            LossNamed(expected),
            MutationOutcomePolicy.MutateMeasurementLoss(
                unassessed, noIndependentOracle, denominator, gateSelected));
    }

    [Fact]
    public void SurfacesContractDiagnostic_FullOutcomeByVisibilityGrid()
    {
        // Derived axis (every C# outcome value), expectation from the subject:
        // ONLY Indistinguishable-on-public surfaces TRULIC3017.
        var outcomes = Enum.GetValues<MutationVariantOutcome>();
        var surfaced = new List<(MutationVariantOutcome, bool)>();
        foreach (var outcome in outcomes)
        {
            foreach (var isPublic in new[] { true, false })
            {
                if (MutationOutcomePolicy.SurfacesContractDiagnostic(outcome, isPublic))
                    surfaced.Add((outcome, isPublic));
            }
        }

        var only = Assert.Single(surfaced);
        Assert.Equal((MutationVariantOutcome.Indistinguishable, true), only);
        // Exact grid size: 8 outcomes × 2 visibilities were assessed. A new
        // outcome value fails here until the policy mapping (and this count)
        // is extended deliberately.
        Assert.Equal(8, outcomes.Length);
    }

    [Fact]
    public void OutcomeTranslation_RoundTripsEveryValue()
    {
        // ToPolicy is FromPolicy's inverse over the whole vocabulary; a
        // one-sided mapping would let a rendered outcome re-enter the policy
        // as a different value.
        foreach (var outcome in Enum.GetValues<MutationVariantOutcome>())
        {
            Assert.Equal(outcome,
                MutationOutcomePolicy.FromPolicy(MutationOutcomePolicy.ToPolicy(outcome)));
        }
    }
}
