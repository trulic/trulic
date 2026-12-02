using System;
using System.Collections.Generic;
using System.Threading;
using Trulic.Compiler.Ast;
using Trulic.Runtime;

namespace Trulic.Verification.Mutation;

/// <summary>
/// A mutation baseline captured from a warm <see cref="IncrementalDriver"/>
/// without a second baseline emit or Roslyn compile when the driver is already
/// loaded.
/// </summary>
internal sealed record WarmMutationBaseline(
    Result<MutationBaseline, MutationBaselineRejection> Baseline,
    IReadOnlyList<ModuleDecl> DriverModules,
    IReadOnlyDictionary<string, string> HostStamps,
    int BaselineLoadCount,
    bool DidCompileBaseline,
    IReadOnlyList<string> BaselineCompiledModules);

/// <summary>
/// A lease over a warm <see cref="IncrementalDriver"/>'s loaded execution
/// stage. Acquired briefly under the driver lock (zero row execution while the
/// lock is held) and executed outside the lock so baseline row execution never
/// blocks the instant edit lane. Disposing releases the stage retention.
/// </summary>
internal interface IMutationBaselineLease : IDisposable
{
    WarmMutationBaseline Execute(CancellationToken cancellationToken = default);
}

/// <summary>
/// Companion seam on <see cref="IncrementalDriver"/> that lets the live
/// mutation pipeline reuse the warm instrumented assembly and emission-time
/// branch tables without adding internal types to the public
/// <see cref="IIncrementalDriver"/> interface.
/// </summary>
internal interface IMutationBaselineSource
{
    int BaselineLoadCount { get; }

    /// <summary>
    /// Retain a lease over an already-loaded, up-to-date warm stage without
    /// running analysis or compilation under the driver lock. Returns null
    /// when the stage is missing, stale, or has error diagnostics so the
    /// caller can fall back off-lock.
    /// </summary>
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
