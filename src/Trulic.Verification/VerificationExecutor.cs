using System;
using System.Collections.Generic;
using System.Threading;
using Trulic.Runtime.Verification;
using Trulic.Verification.Internal;

namespace Trulic.Verification;

/// <summary>
/// The unified verification runtime's in-process executor (ADR-0002).
/// Walks a list of <see cref="VerifyEntry"/> instances (sourced from a
/// loaded module's <c>__TrulicVerificationManifest.VerifyEntries</c>),
/// invokes each entry's <c>Run</c> delegate against a capturing
/// <see cref="IVerificationRunContext"/>, and produces one
/// <see cref="VerificationResult"/> per entry.
/// <para>
/// The Roslyn host loader that compiles emitted domain code and
/// discovers the manifest is wired in <see cref="ManifestLoader"/>;
/// this class is the execution surface that consumes the loaded
/// entries.
/// </para>
/// </summary>
public static class VerificationExecutor
{
    /// <summary>
    /// Runs every entry sequentially and collects results. The
    /// parallelism model (ADR-0002 open question) will decide whether
    /// this loop becomes parallel; results are ordered by entry sequence
    /// for diagnostic stability.
    /// </summary>
    public static IReadOnlyList<VerificationResult> Run(
        IReadOnlyList<VerifyEntry> entries,
        CancellationToken cancellationToken = default)
    {
        var results = new List<VerificationResult>(entries.Count);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(RunSingle(entry, cancellationToken));
        }
        return results;
    }

    /// <summary>
    /// Runs one entry. Exposed for direct tests of the runtime contract
    /// (the executor is the single point where a <c>VerifyEntry</c>'s
    /// <c>Run</c> delegate meets a <c>CapturingRunContext</c>).
    /// </summary>
    public static VerificationResult RunSingle(
        VerifyEntry entry, CancellationToken cancellationToken = default)
    {
        var ctx = new CapturingRunContext(
            now: CapabilityDefaults.Moment,
            causeId: CapabilityDefaults.CauseId,
            seed: CapabilityDefaults.Seed,
            cancellationToken: cancellationToken);

        string? exceptionMessage = null;
        try
        {
            entry.Run(ctx);
        }
        catch (Exception ex)
        {
            // Last-line-of-defense: emitted Run delegates have their own
            // try/catch but extension or external Run sources may not.
            // Capture the full ToString() (type + message + stack + inners)
            // so Unverified results carry actionable debugging detail —
            // dropping the type and stack made it impossible to diagnose
            // generator regressions from CI logs.
            exceptionMessage = ex.ToString();
        }

        return ctx.ToResult(entry, exceptionMessage);
    }
}
