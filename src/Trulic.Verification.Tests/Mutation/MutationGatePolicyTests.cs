using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Verification.Mutation;
using Xunit;
using Policy = Trulic.Verification.MutationPolicy;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// The mutation step's loss and diagnostic decisions, exercised through the
/// C# adapter onto the dogfooded <c>MutationPolicy.trulic</c> functions —
/// full mappings, per the N-state → M-state rule: every measurement-loss
/// branch and every outcome × visibility cell of the contract-diagnostic
/// surface.
/// </summary>
public sealed class MutationGatePolicyTests
{
    private static Policy.MutationLoss LossNamed(string name) => name switch
    {
        "NoLoss" => Policy.MutationLoss.NoLoss,
        "VariantsLost" => Policy.MutationLoss.VariantsLost,
        "NothingAssessed" => Policy.MutationLoss.NothingAssessed,
        "NothingDerived" => Policy.MutationLoss.NothingDerived,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "unmapped loss shape"),
    };

    [Fact]
    public void MutationLossPopulation_IsBoundedByTheUnion()
    {
        // The population the one fold covers. A fifth shape fails here before
        // it can be absorbed by a consumer's default arm — the same guard
        // SurfacesContractDiagnostic_FullOutcomeByVisibilityGrid keeps over
        // the outcome vocabulary below.
        var shapes = typeof(Policy.MutationLoss.Variants).GetNestedTypes();
        Assert.Equal(4, shapes.Length);

        // And the fold answers for every one of them, by name.
        foreach (var (loss, name) in new[]
        {
            (Policy.MutationLoss.NoLoss, "NoLoss"),
            (Policy.MutationLoss.VariantsLost, "VariantsLost"),
            (Policy.MutationLoss.NothingAssessed, "NothingAssessed"),
            (Policy.MutationLoss.NothingDerived, "NothingDerived"),
        })
        {
            Assert.Equal(name, MutationOutcomePolicy.FoldLoss(
                loss, "NoLoss", "VariantsLost", "NothingAssessed", "NothingDerived"));
        }
    }

    [Theory]
    // One outcome mix per row: (unassessed, no-oracle, assessed denominator,
    // derived). The run's own facts — no gate appears here, because what a
    // run lost does not depend on what the caller asked to gate on.
    [InlineData(0, 0, 0, 0, "NothingDerived")]
    [InlineData(0, 0, 1, 1, "NoLoss")]
    // A variant the harness dropped. The CLI cannot reach this shape on
    // demand — it needs a codegen or host regression — so the policy seam is
    // where it is pinned; EveryChangedVariantWithoutAnOracle_FailsAsAssessedNothing
    // reaches the next shape from the command (#979).
    [InlineData(1, 0, 0, 1, "VariantsLost")]
    [InlineData(0, 1, 0, 1, "NothingAssessed")]
    // A no-oracle variant beside an assessed one: the run holds evidence.
    [InlineData(0, 1, 1, 2, "NoLoss")]
    // Both shapes at once: the dropped variant is the one named, because it
    // is the more specific claim.
    [InlineData(1, 1, 0, 2, "VariantsLost")]
    // An empty denominator with no no-oracle variant — every variant left it
    // by a door that carries evidence (analysis rejection, proved
    // equivalence).
    [InlineData(0, 0, 0, 1, "NoLoss")]
    public void MutateMeasurementLoss_NamesTheShapeTheRunLost(
        int unassessed, int noIndependentOracle, int denominator, int derived, string expected)
    {
        Assert.Equal(
            LossNamed(expected),
            MutationOutcomePolicy.MutateMeasurementLoss(
                unassessed, noIndependentOracle, denominator, derived));
    }

    [Fact]
    public void SurfacesContractDiagnostic_FullOutcomeByVisibilityGrid()
    {
        // Derived axes (every C# outcome value, every visibility), expectation
        // from the subject: ONLY Indistinguishable surfaces TRULIC3017, on a
        // public or a private declaration (a private function's callers' rows
        // are its oracle, #1278), never on a library-internal extern.
        var outcomes = Enum.GetValues<MutationVariantOutcome>();
        var visibilities = Enum.GetValues<Visibility>();
        var surfaced = new List<(MutationVariantOutcome, Visibility)>();
        foreach (var outcome in outcomes)
        {
            foreach (var visibility in visibilities)
            {
                if (MutationOutcomePolicy.SurfacesContractDiagnostic(outcome, visibility))
                    surfaced.Add((outcome, visibility));
            }
        }

        Assert.Equal(
            [(MutationVariantOutcome.Indistinguishable, Visibility.Public),
             (MutationVariantOutcome.Indistinguishable, Visibility.Private)],
            surfaced);
        // Exact grid size: 8 outcomes × 3 visibilities were assessed. A new
        // value on either axis fails here until the policy mapping (and these
        // counts) is extended deliberately.
        Assert.Equal(8, outcomes.Length);
        Assert.Equal(3, visibilities.Length);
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
