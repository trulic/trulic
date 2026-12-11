using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis.Mutation;

namespace Trulic.Verification.Mutation;

internal enum MutationPhase
{
    Prepare,

    Lookup,

    /// <summary>Runs each pure scope's baseline rows on the Core-IR evaluator and compares them with the emitted C# (ADR-0049).</summary>
    Check,

    Execute,

    Assess,
}

internal interface IMutationProgress
{
    void Planned(IReadOnlyList<MutationVariant> variants);

    void PhaseStarted(MutationPhase phase, int items, int cached);

    void Advanced(MutationPhase phase);

    void Assessed(MutationVariantResult result, TimeSpan spent);

    /// <summary>Reports how the run used the Core-IR evaluator, once its variants have run.</summary>
    void EvaluatorUsed(MutationEvaluatorUse use)
    {
    }
}
