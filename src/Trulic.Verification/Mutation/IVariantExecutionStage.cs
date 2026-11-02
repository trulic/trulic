using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Ast;
using Trulic.Runtime.Verification;
using Trulic.Verification.Internal;

namespace Trulic.Verification.Mutation;

/// <summary>
/// The per-variant execution seam of <see cref="MutationRunner"/> — one
/// substituted module set in, one <see cref="ExecutionStage.RunFragment"/>
/// out. Extracted as an interface per the concurrency test-seam rule
/// (<see cref="IIncrementalDriver"/> precedent): a gated fake can hold a
/// variant run mid-flight, so cancel-mid-run, dispose-drains, and no-stall
/// are assertable deterministically without Roslyn in the loop — and an
/// invocation counter can pin that an analysis-rejected or unreached
/// variant is never compiled.
/// </summary>
internal interface IVariantExecutionStage
{
    /// <summary>One-shot emit → compile → load → execute over the variant's
    /// substituted module set, running only the entries the filter selects.</summary>
    ExecutionStage.RunFragment Run(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        Func<VerifyEntry, bool>? entryFilter,
        CancellationToken cancellationToken);
}

/// <summary>
/// The batch seam beside <see cref="IVariantExecutionStage"/> (ADR-0037): one
/// load serves many variants. A stage that does not implement it runs every
/// variant through <see cref="IVariantExecutionStage.Run"/>, so a test fake
/// keeps its per-variant contract.
/// </summary>
internal interface IVariantBatchStage
{
    /// <summary>Load one batch for <paramref name="requests"/>, whose variants
    /// all belong to <paramref name="scope"/>. A request the batch does not
    /// contain runs through the per-variant path.</summary>
    IVariantBatch Prepare(
        MutationScope scope,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        IReadOnlyList<VariantBatchRequest> requests,
        System.Threading.Tasks.ParallelOptions parallelOptions,
        CancellationToken cancellationToken);
}

/// <summary>One variant a batch can serve: its id (positive), its analyzed
/// module set, and the manifest entries its oracle selects.</summary>
internal sealed record VariantBatchRequest(
    int Id,
    IReadOnlyList<ModuleDecl> AnalyzedModules,
    IReadOnlySet<(string TargetFunction, string EntryName)> Selected);

/// <summary>A loaded batch. <see cref="Run"/> is safe to call in parallel;
/// <see cref="IDisposable.Dispose"/> unloads the assembly.</summary>
internal interface IVariantBatch : IDisposable
{
    bool Contains(int id);

    ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken);
}

/// <summary>
/// Production stage: a variant runs through <see cref="ExecutionStage.Run"/>,
/// the shared emit/compile/load/execute orchestration (ADR-0019 §Layout — the
/// mutation runner is its third caller, not a third hand-rolled pipeline), and
/// a batch through <see cref="MutationSchemaStage.Prepare"/>, which loads
/// through the same orchestration.
/// The stage never touches the proof cache by construction
/// (<c>cacheRoot: null</c> is structural: the stage has no cache parameter).
/// </summary>
internal sealed class ExecutionStageAdapter : IVariantExecutionStage, IVariantBatchStage
{
    public IVariantBatch Prepare(
        MutationScope scope,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        IReadOnlyList<VariantBatchRequest> requests,
        System.Threading.Tasks.ParallelOptions parallelOptions,
        CancellationToken cancellationToken) =>
        MutationSchemaStage.Prepare(scope, config, references, requests, parallelOptions, cancellationToken);

    public ExecutionStage.RunFragment Run(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        Func<VerifyEntry, bool>? entryFilter,
        CancellationToken cancellationToken) =>
        // A variant's rows are scored, and their call records have no
        // reader: they record none (#1281).
        ExecutionStage.Run(modules, modulePaths, config, references, entryFilter, cancellationToken, recordCalls: false);
}

/// <summary>
/// The variant-enumeration seam: which <see cref="Trulic.Compiler.Analysis.Mutation.MutationVariant"/>s
/// a module yields. Production is the pure generator; tests substitute a
/// source to pin runner behaviour on hand-built variants (an
/// analysis-rejected module, a controlled variant count for the
/// concurrency contract) that the type-aware generator declines to produce
/// on legal code.
/// </summary>
internal interface IMutationVariantSource
{
    IReadOnlyList<Trulic.Compiler.Analysis.Mutation.MutationVariant> VariantsOf(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules);
}

/// <summary>Production variant source: <see cref="Trulic.Compiler.Analysis.Mutation.MutationVariantGenerator"/>.</summary>
internal sealed class GeneratorVariantSource : IMutationVariantSource
{
    public IReadOnlyList<Trulic.Compiler.Analysis.Mutation.MutationVariant> VariantsOf(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules) =>
        Trulic.Compiler.Analysis.Mutation.MutationVariantGenerator.Generate(module, allModules);
}
