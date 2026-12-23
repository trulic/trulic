using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Verification.Mutation;
using Trulic.Compiler.Syntax;

namespace Trulic.Lsp.Verification;

internal sealed record LiveMutationStageTimings(
    double PlanMs,
    double BaselineRowsMs,
    double PrepareMs,
    double CacheLookupMs,
    double CheckMs,
    double ExecuteMs,
    double AssessMs,
    double PublishMs);

internal sealed record LiveMutationBatchRequest(
    long SnapshotVersion,
    string? RootPath,
    TrulicProjectConfig? Config,
    IReadOnlyList<ParsedModule> AllModules,
    IReadOnlyList<string> AllModulePaths,
    IReadOnlyDictionary<string, SourceModule> Sources,
    IReadOnlyList<LiveMutationTarget> Targets,
    IReadOnlySet<string> RunModuleNames,
    IReadOnlyList<string> BoundImplFiles,
    IReadOnlyDictionary<string, string> InitialHostStamps,
    int MaxVariantParallelism);

internal sealed record SharedNameCounts(DocMutationCounts? Function, DocMutationCounts? Type);

internal sealed record LiveMutationBatchOutput(
    bool BaselineUnavailable,
    IReadOnlyDictionary<string, DocMutationCounts> CountsByTarget,
    IReadOnlyDictionary<string, (string Logic, string Rows)> MeasuredHashes,
    IReadOnlySet<string> SkippedDeclarations,
    IReadOnlyDictionary<string, string> BaselineHostStamps,
    int BaselineLoadCount,
    bool EvaluatedBaseline,
    IReadOnlyList<string> BaselineModules,
    string? BaselineRefusal,
    IReadOnlyList<string> CompiledModules,
    IReadOnlyList<string> ExecutedRows,
    int VariantExecutedRowCount,
    LiveMutationStageTimings Timings,
    IReadOnlyDictionary<string, SharedNameCounts>? SharedNames = null,
    IReadOnlyDictionary<string, string>? Exploration = null);

internal sealed record LiveMutationRunRecord(
    long SnapshotVersion,
    IReadOnlyList<string> Targets,
    IReadOnlyList<string> CompiledModules,
    IReadOnlyList<string> ExecutedRows,
    int VariantExecutedRowCount,
    int BaselineLoadCount,
    bool EvaluatedBaseline,
    IReadOnlyList<string> BaselineModules,
    string? BaselineRefusal,
    bool Published,
    LiveMutationStageTimings Timings);

internal interface ILiveMutationExecutor : IDisposable
{
    Task<LiveMutationBatchOutput> ExecuteAsync(
        LiveMutationBatchRequest request,
        CancellationToken cancellationToken);
}
