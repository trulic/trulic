using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis.Mutation;

namespace Trulic.Verification.Mutation;

internal sealed record MutationRunOptions
{
    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    public bool IncludeProofTier { get; init; }

    public bool CheckEquivalence { get; init; } = true;

    public TimeSpan VariantWallClock { get; init; } = TimeSpan.FromSeconds(60);

    public string? TargetFqn { get; init; }

    public Func<string, bool>? TargetFilter { get; init; }

    public string? CacheRoot { get; init; }

    public IMutationProgress? Progress { get; init; }

    public bool IncludeHostCallEdges { get; init; }
}

internal sealed record MutationVariantResult(
    MutationVariant Variant,
    MutationVariantOutcome Outcome,
    int OracleRowCount,
    int DisqualifiedRowCount,
    int ExecutedRowCount,
    bool SiteReached,
    bool CountsInDenominator,
    EquivalenceAssessment? EquivalenceAssessment);

internal sealed record MutationRunReport(
    IReadOnlyList<MutationVariantResult> Variants,
    int EffectiveOracleSize,
    int RefusedVerifyRowCount)
{
    public IReadOnlyList<string> CompiledModules { get; init; } = [];

    public IReadOnlyList<string> ExecutedRows { get; init; } = [];
    public int DenominatorSize => Variants.Count(v => v.CountsInDenominator);

    public int DistinguishedCount => Variants.Count(v => v.CountsInDenominator
        && v.Outcome is MutationVariantOutcome.DistinguishedByRowFailure
            or MutationVariantOutcome.DistinguishedByDefect
            or MutationVariantOutcome.DistinguishedByProof);

    public int IndistinguishableCount =>
        Variants.Count(v => v.Outcome == MutationVariantOutcome.Indistinguishable);
}

internal interface IMutationRunner : IDisposable
{
    MutationRunReport Run(
        MutationBaseline baseline,
        MutationRunOptions? options = null,
        CancellationToken cancellationToken = default);
}
