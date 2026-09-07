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
    [InlineData(true, false, 0, 2)]
    [InlineData(true, false, 5, 2)]
    [InlineData(true, true, 0, 2)]
    [InlineData(false, true, 0, 4)]
    // A finding outranks a loss: the run did measure something, and the
    // finding is the actionable half.
    [InlineData(false, true, 2, 3)]
    [InlineData(false, false, 0, 0)]
    [InlineData(false, false, 1, 3)]
    public void MutateExitCode_SeparatesRefusalFromLossAndFromGateFailure(
        bool baselineRefused, bool measurementLost, int findings, int expected)
    {
        Assert.Equal(expected, MutationOutcomePolicy.MutateExitCode(
            baselineRefused, measurementLost, findings));
    }

    [Theory]
    // One outcome mix per row: (unassessed, no-oracle, variants).
    // A run that assessed its variants and lost none.
    [InlineData(0, 0, 1, true, false)]
    // One variant lost to the harness. The CLI cannot reach either loss on
    // demand — the first needs a codegen or host regression, the second needs
    // a self-referential verify row the recursion analyzer refuses today
    // (probe 979-verify-row-edge-closes-a-cycle) — so the policy seam is
    // where both are pinned.
    [InlineData(1, 0, 2, true, true)]
    // Every variant reports no independent oracle: entanglement emptied the
    // whole run, so the gate assessed nothing.
    [InlineData(0, 2, 2, true, true)]
    // A mix: one variant has no oracle, the other was assessed. The run holds
    // evidence, so it is not a loss.
    [InlineData(0, 1, 2, true, false)]
    // Analysis-rejected and proved-equivalent variants empty the denominator
    // with evidence, so a run made only of them reports no loss.
    [InlineData(0, 0, 3, true, false)]
    // No variant derived: the catalog's reach, not a loss.
    [InlineData(0, 0, 0, true, false)]
    // Without a selected gate the run is informational and reports no loss.
    [InlineData(1, 0, 1, false, false)]
    [InlineData(0, 1, 1, false, false)]
    public void MutateMeasurementLost_ReportsALostVariantAndAnAssessedNothingRun(
        int unassessed, int noIndependentOracle, int variants, bool gateSelected, bool expected)
    {
        Assert.Equal(expected, MutationOutcomePolicy.MutateMeasurementLost(
            unassessed, noIndependentOracle, variants, gateSelected));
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
