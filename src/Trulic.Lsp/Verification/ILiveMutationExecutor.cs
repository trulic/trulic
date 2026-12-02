using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Verification.Mutation;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Per-stage durations (in milliseconds) for one live mutation check, used by
/// tests and <c>LiveEditorMutationBenchmarks</c> to attribute latency across
/// every stage of the live pipeline.
/// </summary>
internal sealed record LiveMutationStageTimings(
    double PlanMs,
    double BaselineRowsMs,
    double PrepareMs,
    double CacheLookupMs,
    double CompileMs,
    double ExecuteMs,
    double AssessMs,
    double PublishMs);

/// <summary>
/// Input to one batch execution of <see cref="ILiveMutationExecutor"/>: one
/// priority-ordered group of declarations sharing a scope.
/// </summary>
internal sealed record LiveMutationBatchRequest(
    long SnapshotVersion,
    string? RootPath,
    TrulicProjectConfig? Config,
    IReadOnlyList<ModuleDecl> AllModules,
    IReadOnlyList<string> AllModulePaths,
    IReadOnlyList<LiveMutationTarget> Targets,
    IReadOnlySet<string> RunModuleNames,
    IReadOnlyList<string> BoundImplFiles,
    IReadOnlyDictionary<string, string> InitialHostStamps,
    int MaxVariantParallelism);

/// <summary>
/// Result of one <see cref="ILiveMutationExecutor.ExecuteAsync"/> batch.
/// </summary>
internal sealed record LiveMutationBatchOutput(
    bool BaselineUnavailable,
    IReadOnlyDictionary<string, DocMutationCounts> CountsByTarget,
    IReadOnlyDictionary<string, (string Logic, string Rows)> MeasuredHashes,
    IReadOnlySet<string> SkippedDeclarations,
    IReadOnlyDictionary<string, string> BaselineHostStamps,
    int BaselineLoadCount,
    bool UsedWarmDriver,
    IReadOnlyList<string> CompiledModules,
    IReadOnlyList<string> ExecutedRows,
    int VariantExecutedRowCount,
    LiveMutationStageTimings Timings);

/// <summary>
/// Completed batch telemetry for tests and benchmarks.
/// </summary>
internal sealed record LiveMutationRunRecord(
    long SnapshotVersion,
    IReadOnlyList<string> Targets,
    IReadOnlyList<string> CompiledModules,
    IReadOnlyList<string> ExecutedRows,
    int VariantExecutedRowCount,
    int BaselineLoadCount,
    bool UsedWarmDriver,
    bool Published,
    LiveMutationStageTimings Timings);

/// <summary>
/// Execution seam for live editor mutation checks. Production uses
/// <see cref="LiveMutationExecutor"/> (warm driver baseline + rows-only
/// <see cref="MutationRunner"/>); concurrency tests inject a gated fake to
/// assert cancel-on-edit, bounded concurrency, freshness rejection, and
/// shutdown drain deterministically without Roslyn compilation.
/// </summary>
internal interface ILiveMutationExecutor : IDisposable
{
    Task<LiveMutationBatchOutput> ExecuteAsync(
        LiveMutationBatchRequest request,
        CancellationToken cancellationToken);
}
