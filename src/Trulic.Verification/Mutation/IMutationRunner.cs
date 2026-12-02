using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis.Mutation;

namespace Trulic.Verification.Mutation;

/// <summary>
/// Options for one mutation run.
/// </summary>
internal sealed record MutationRunOptions
{
    /// <summary>Upper bound on concurrently-executing variants. Result
    /// ordering is deterministic regardless of the value.</summary>
    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    /// <summary>
    /// Opt-in forall tier (ADR-0019, off by default): per otherwise-
    /// indistinguishable variant, re-discharge the baseline-Verified
    /// <c>verify … forall</c> claims whose target is the mutated declaration
    /// (full SMT cost, no proof cache). Proven and sampled claims both
    /// participate (#922). A Verified→Failed/Refused flip is
    /// Distinguished(ByProof).
    /// </summary>
    public bool IncludeProofTier { get; init; }

    /// <summary>
    /// Lazy equivalence slot (ADR-0019, on by default): submit
    /// indistinguishable candidates to the SMT equivalence check. A refusal
    /// leaves the variant Indistinguishable and records its code and cause —
    /// never silently Equivalent.
    /// </summary>
    public bool CheckEquivalence { get; init; } = true;

    /// <summary>
    /// The defensive wall clock per variant execution (ADR-0019). Trulic
    /// functions are total by the recursion ban, but a verify row can enter
    /// an extern HOST implementation, which the purity gate constrains and
    /// does not termination-check — a variant driving such a row into a
    /// non-returning body must cost that variant its assessment
    /// (infrastructure loss → Unassessed), never hang the run. On expiry the
    /// stage call is abandoned; the leaked thread is the documented cost of
    /// the pathological path. The default is orders of magnitude above the
    /// measured warm per-variant cost (~0.6 s).
    /// </summary>
    public TimeSpan VariantWallClock { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Scope the run to one declaration: only variants whose
    /// <see cref="Trulic.Compiler.Analysis.Mutation.MutationVariant.TargetFqn"/>
    /// equals this module-qualified name are assessed. Null (the default)
    /// assesses every declaration.
    /// </summary>
    public string? TargetFqn { get; init; }

    /// <summary>
    /// Scope the run to the declarations this predicate accepts, by
    /// module-qualified name. Null (the default) accepts every declaration.
    /// </summary>
    public Func<string, bool>? TargetFilter { get; init; }

    /// <summary>
    /// The root of the variant outcome cache (ADR-0037): entries live under
    /// <c>&lt;root&gt;/.trulic/mutation-cache/</c>. Null (the default) reads
    /// and writes no cache.
    /// </summary>
    public string? CacheRoot { get; init; }

    /// <summary>Where the run reports its plan, phases and results while it
    /// works. Null (the default) reports nothing.</summary>
    public IMutationProgress? Progress { get; init; }

    /// <summary>
    /// Include method-scoped host C# call edges in <see cref="MutationOracleIndex"/>
    /// so verify rows passing through an <c>extern</c> host C# implementation into
    /// a Trulic declaration can judge its variants. Off by default so
    /// <c>trulic compile</c> keeps its ratchet contract unchanged; enabled for
    /// live editor mutation checks (#1463, ADR-0046).
    /// </summary>
    public bool IncludeHostCallEdges { get; init; }
}

/// <summary>
/// One variant's assessed result: the variant itself plus its native
/// outcome and the honesty counters the report renders.
/// </summary>
/// <param name="Variant">The assessed variant.</param>
/// <param name="Outcome">The policy-classified outcome.</param>
/// <param name="OracleRowCount">Rows entitled to judge this variant after
/// closure filtering (its oracle).</param>
/// <param name="DisqualifiedRowCount">Relevant rows disqualified by
/// entanglement with the mutated declaration.</param>
/// <param name="ExecutedRowCount">Oracle rows actually executed against the
/// variant (after the coverage pre-filter selection).</param>
/// <param name="SiteReached">Whether the coverage pre-filter found at least
/// one oracle row whose baseline execution reaches the edited site. False
/// classifies without compiling the variant.</param>
/// <param name="CountsInDenominator">Whether this outcome enters the
/// distinguishing-power denominator (policy-decided: analysis-rejected,
/// no-oracle, unassessed, and proved-equivalent variants do not).</param>
/// <param name="EquivalenceAssessment">The equivalence check's answer, or
/// null when the check did not run. A refusal carries its diagnostic code and
/// cause; the variant stays Indistinguishable, never silently Equivalent.</param>
internal sealed record MutationVariantResult(
    MutationVariant Variant,
    MutationVariantOutcome Outcome,
    int OracleRowCount,
    int DisqualifiedRowCount,
    int ExecutedRowCount,
    bool SiteReached,
    bool CountsInDenominator,
    EquivalenceAssessment? EquivalenceAssessment);

/// <summary>
/// Aggregate result of one mutation run, in deterministic order (module
/// order, then site location, then generation order). The effective-oracle
/// size and refused-row count travel with the results: a claim against a
/// partial oracle is a different claim and must say so (ADR-0019).
/// </summary>
internal sealed record MutationRunReport(
    IReadOnlyList<MutationVariantResult> Variants,
    int EffectiveOracleSize,
    int RefusedVerifyRowCount)
{
    /// <summary>Distinct module names actually compiled during variant
    /// execution in this run (sorted ordinally; empty on full cache hits or
    /// when every variant was rejected by analysis).</summary>
    public IReadOnlyList<string> CompiledModules { get; init; } = [];

    /// <summary>Distinct verify rows (<c>TargetFunction::EntryName</c>) actually
    /// executed against variants in this run (sorted ordinally).</summary>
    public IReadOnlyList<string> ExecutedRows { get; init; } = [];
    /// <summary>Variants in the distinguishing-power denominator.</summary>
    public int DenominatorSize => Variants.Count(v => v.CountsInDenominator);

    /// <summary>Distinguished variants inside the denominator (ByAnalysis is
    /// excluded by the policy — it is evidence about the type system).</summary>
    public int DistinguishedCount => Variants.Count(v => v.CountsInDenominator
        && v.Outcome is MutationVariantOutcome.DistinguishedByRowFailure
            or MutationVariantOutcome.DistinguishedByDefect
            or MutationVariantOutcome.DistinguishedByProof);

    /// <summary>Indistinguishable variants — the finding the diagnostic
    /// surface (item 5) renders per declaration.</summary>
    public int IndistinguishableCount =>
        Variants.Count(v => v.Outcome == MutationVariantOutcome.Indistinguishable);
}

/// <summary>
/// The mutation orchestration seam (ADR-0019 §Layout): assess every variant
/// of a green baseline and classify each with the dogfooded
/// <c>MutationPolicy.trulic</c> outcomes. An interface per the concurrency
/// test-seam rule — the lifecycle contract (cancel-mid-run propagates,
/// dispose drains in-flight variants, no stall) is pinned against a gated
/// fake stage.
/// </summary>
internal interface IMutationRunner : IDisposable
{
    /// <summary>
    /// Generate, execute, and classify every variant of the baseline's
    /// modules. Throws <see cref="OperationCanceledException"/> when
    /// cancelled mid-run — a partial run is discarded, never reported.
    /// </summary>
    MutationRunReport Run(
        MutationBaseline baseline,
        MutationRunOptions? options = null,
        CancellationToken cancellationToken = default);
}
