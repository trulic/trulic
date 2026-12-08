using System;
using System.Collections.Generic;
using System.Threading;
using Trulic.Compiler.Ast;
using Trulic.Runtime;

namespace Trulic.Verification.Mutation;

internal sealed record WarmMutationBaseline(
    Result<MutationBaseline, MutationBaselineRejection> Baseline,
    IReadOnlyList<ModuleDecl> DriverModules,
    IReadOnlyDictionary<string, string> HostStamps,
    int BaselineLoadCount,
    bool DidCompileBaseline,
    IReadOnlyList<string> BaselineCompiledModules);

internal interface IMutationBaselineLease : IDisposable
{
    WarmMutationBaseline Execute(CancellationToken cancellationToken = default);
}

internal interface IMutationBaselineSource
{
    int BaselineLoadCount { get; }

    IMutationBaselineLease? TryAcquireWarmMutationBaselineLease(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken = default);

    IMutationBaselineLease AcquireMutationBaselineLease(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken = default);

    WarmMutationBaseline CaptureMutationBaseline(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken = default);
}
