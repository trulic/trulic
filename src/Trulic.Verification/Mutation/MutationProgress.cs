using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis.Mutation;

namespace Trulic.Verification.Mutation;

/// <summary>A stage of one mutation run, in the order the run enters them.</summary>
internal enum MutationPhase
{
    /// <summary>Derive and analyze each variant. A variant that no row
    /// reaches gets its result here.</summary>
    Prepare,

    /// <summary>Look each prepared variant up in the outcome cache, which
    /// hashes its module set.</summary>
    Lookup,

    /// <summary>Compile one batch per scope for the variants the outcome
    /// cache does not hold.</summary>
    Compile,

    /// <summary>Run the oracle rows against each variant the outcome cache
    /// does not hold.</summary>
    Execute,

    /// <summary>Classify each executed or cached variant, with the
    /// equivalence check.</summary>
    Assess,
}

/// <summary>
/// What a mutation run reports while it works
/// (<see cref="MutationRunOptions.Progress"/>). The runner calls it from its
/// worker threads, so an implementation is thread-safe, returns at once and
/// does not throw. A cancelled run stops calling it and throws, as
/// <see cref="IMutationRunner.Run"/> says.
/// </summary>
internal interface IMutationProgress
{
    /// <summary>The variants the run measures, before any work starts.</summary>
    void Planned(IReadOnlyList<MutationVariant> variants);

    /// <summary>The run enters <paramref name="phase"/>, which has
    /// <paramref name="items"/> items. For <see cref="MutationPhase.Execute"/>,
    /// <paramref name="cached"/> counts the variants the outcome cache
    /// answered, which the phase does not run; it is 0 for every other phase.</summary>
    void PhaseStarted(MutationPhase phase, int items, int cached);

    /// <summary>One item of <paramref name="phase"/> finished.</summary>
    void Advanced(MutationPhase phase);

    /// <summary>A variant's final result, once per variant, with the time
    /// the run's workers spent on it outside the shared batch compile.</summary>
    void Assessed(MutationVariantResult result, TimeSpan spent);
}
