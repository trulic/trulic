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
/// combination, every exit-code branch, and every outcome × visibility cell
/// of the contract-diagnostic surface.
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
    [InlineData(true, 0, 2)]
    [InlineData(true, 5, 2)]
    [InlineData(false, 0, 0)]
    [InlineData(false, 1, 3)]
    public void MutateExitCode_SeparatesRefusalFromGateFailure(
        bool baselineRefused, int findings, int expected)
    {
        Assert.Equal(expected, MutationOutcomePolicy.MutateExitCode(baselineRefused, findings));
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
