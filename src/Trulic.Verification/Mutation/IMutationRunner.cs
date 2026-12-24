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

    /// <summary>Whether the run reads the outcome cache under <see cref="CacheRoot"/> without writing to it. The editor
    /// sets it when its baseline came from the Core-IR evaluator: the build reads the cache as its own, and a run that
    /// no emitted C# checked must not answer for it (ADR-0049).</summary>
    public bool CacheReadOnly { get; init; }

    public IMutationProgress? Progress { get; init; }

    public bool IncludeHostCallEdges { get; init; }

    /// <summary>Whether pure scopes run their variants on the Core-IR evaluator (ADR-0049). Off, every variant runs as
    /// compiled C#.</summary>
    public bool UseEvaluator { get; init; } = true;
}

internal sealed record MutationVariantResult(
    MutationVariant Variant,
    MutationVariantOutcome Outcome,
    int OracleRowCount,
    int DisqualifiedRowCount,
    int ExecutedRowCount,
    bool SiteReached,
    bool CountsInDenominator,
    EquivalenceAssessment? EquivalenceAssessment)
{
    public IReadOnlyList<(string Target, string Entry)> FailedRows { get; init; } = [];

    /// <summary>Whether the report keeps the variant (<see cref="MutationOutcomePolicy.Measures"/>).</summary>
    public bool Measured { get; init; } = true;
}

internal readonly record struct MutationSubject(string Target, MutationSubjectKind Kind);

internal sealed record MutationRunReport(
    IReadOnlyList<MutationVariantResult> Variants,
    int EffectiveOracleSize,
    int RefusedVerifyRowCount)
{
    public IReadOnlySet<MutationSubject> SkippedSubjects { get; init; } = new HashSet<MutationSubject>();

    // A skipped variant still occupies its occurrence in the editor and guide.
    public IReadOnlyList<MutationVariant>? Catalog { get; init; }

    public IReadOnlyDictionary<MutationVariant, (string Op, string Edit, int Occurrence)> Identities() =>
        MutationRatchet.Identities(Catalog ?? Variants.Select(result => result.Variant));

    public IReadOnlyList<string> CompiledModules { get; init; } = [];

    public IReadOnlyList<string> ExecutedRows { get; init; } = [];

    /// <summary>The exchanges of two arms or checks that the run did not measure.</summary>
    public int UnmeasuredExchanges { get; init; }

    /// <summary>How the run used the Core-IR evaluator.</summary>
    public MutationEvaluatorUse Evaluator { get; init; } = MutationEvaluatorUse.None;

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
