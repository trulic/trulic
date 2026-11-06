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
        => Run(entries, recordCalls: true, cancellationToken);

    /// <summary>
    /// <see cref="Run(IReadOnlyList{VerifyEntry}, CancellationToken)"/>, with
    /// each row's call records (#1281) only when <paramref name="recordCalls"/>:
    /// a caller that reads no record (a mutation variant's run) passes false,
    /// and its rows record and render none.
    /// </summary>
    internal static IReadOnlyList<VerificationResult> Run(
        IReadOnlyList<VerifyEntry> entries,
        bool recordCalls,
        CancellationToken cancellationToken)
    {
        var results = new List<VerificationResult>(entries.Count);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = RunCore(entry, captureBindings: false, recordCalls, cancellationToken);

            // #344: on failure, re-run this single entry with binding capture
            // enabled to attach a value-level execution trace (branch path +
            // binding values). The hot path above stays capture-free; the cost
            // is paid only on failures. Deterministic because verified
            // functions are pure (ADR-0005) and verify inputs are fixed, so the
            // re-run reproduces the same failure with the same values.
            // The trace is best-effort enrichment of an already-authoritative
            // result, so skip the extra run if cancellation arrived meanwhile.
            if (result.State == VerificationState.Failed && !cancellationToken.IsCancellationRequested)
            {
                // Only the trace is taken from the re-run, so it records no calls.
                var captured = RunCore(entry, captureBindings: true, recordCalls: false, cancellationToken);
                if (captured.Trace is { IsEmpty: false } trace)
                    result = result with { Trace = trace };
            }

            results.Add(result);
        }
        return results;
    }

    /// <summary>
    /// Runs one entry without trace capture. Exposed for direct tests of the
    /// runtime contract (the executor is the single point where a
    /// <c>VerifyEntry</c>'s <c>Run</c> delegate meets a <c>CapturingRunContext</c>).
    /// </summary>
    public static VerificationResult RunSingle(
        VerifyEntry entry, CancellationToken cancellationToken = default)
        => RunCore(entry, captureBindings: false, recordCalls: true, cancellationToken);

    /// <summary>
    /// Runs one entry against a fresh capturing context, optionally enabling
    /// the value-level binding/branch capture (#344).
    /// </summary>
    private static VerificationResult RunCore(
        VerifyEntry entry, bool captureBindings, bool recordCalls, CancellationToken cancellationToken)
    {
        var ctx = new CapturingRunContext(
            now: CapabilityDefaults.Moment,
            causeId: CapabilityDefaults.CauseId,
            collation: CapabilityDefaults.Collation,
            seed: CapabilityDefaults.Seed,
            cancellationToken: cancellationToken,
            captureBindings: captureBindings,
            recordCalls: recordCalls);

        string? exceptionMessage = null;
        VerificationFailureReason? exceptionReason = null;
        try
        {
            entry.Run(ctx);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // In-flight cancellation is neither a refused nor an unattempted
            // claim — it is aborted work. Recording it as an `Unverified` row
            // (carrying the OCE stack trace) mislabels a cancelled discharge as
            // a real outcome, which on the LSP path could be published as one
            // (#482). Propagate instead: a cancelled entry produces no result
            // row, and the caller (scheduler / driver) discards the partial run,
            // which is the honest representation of "not completed". The guard
            // scopes this to OUR cancellation — an unrelated OperationCanceled
            // (e.g. one raised by user code with a foreign token) still falls
            // through to the last-line-of-defense catch below.
            throw;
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
            if (VerificationContext.IsOperationalFailure(ex))
                exceptionReason = VerificationFailureReason.OperationalResourceFailure;
        }

        return ctx.ToResult(entry, exceptionMessage, exceptionReason);
    }
}
