using System;
using System.Collections.Generic;
using System.Threading;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Internal;

namespace Trulic.Verification;

public static class VerificationExecutor
{
    public static IReadOnlyList<VerificationResult> Run(
        IReadOnlyList<VerifyEntry> entries,
        CancellationToken cancellationToken = default)
        => Run(entries, recordCalls: true, cancellationToken);

    internal static IReadOnlyList<VerificationResult> Run(
        IReadOnlyList<VerifyEntry> entries,
        bool recordCalls,
        CancellationToken cancellationToken)
        => Run(entries, recordCalls, captureTraceOnFailure: true, cancellationToken);

    internal static IReadOnlyList<VerificationResult> Run(
        IReadOnlyList<VerifyEntry> entries,
        bool recordCalls,
        bool captureTraceOnFailure,
        CancellationToken cancellationToken, Action<VerificationResult, CapturingRunContext>? observe = null)
    {
        var results = new List<VerificationResult>(entries.Count);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = RunCore(entry, captureBindings: false, recordCalls, cancellationToken, observe);

            if (captureTraceOnFailure && result.State == VerificationState.Failed && !cancellationToken.IsCancellationRequested)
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

    public static VerificationResult RunSingle(
        VerifyEntry entry, CancellationToken cancellationToken = default)
        => RunCore(entry, captureBindings: false, recordCalls: true, cancellationToken);

    private static VerificationResult RunCore(
        VerifyEntry entry, bool captureBindings, bool recordCalls, CancellationToken cancellationToken,
        Action<VerificationResult, CapturingRunContext>? observe = null)
    {
        using var trace = captureBindings ? VerificationWork.Current.Value?.Scope("trace") : null;
        VerificationWork.Current.Value?.Count("rows");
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
        ThrownValidation? thrownValidation = null;
        try
        {
            VerificationContext.BeginVerifiedRun();
            entry.Run(ctx);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            exceptionMessage = ex.ToString();
            thrownValidation = CapturingRunContext.ExtractThrownValidation(ex);
            if (VerificationContext.IsOperationalFailure(ex))
                exceptionReason = VerificationFailureReason.OperationalResourceFailure;
        }
        finally
        {
            VerificationContext.EndVerifiedRun();
        }

        var result = ctx.ToResult(entry, exceptionMessage, exceptionReason, thrownValidation);
        observe?.Invoke(result, ctx);
        return result;
    }
}
