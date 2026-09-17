using System;

namespace Trulic.Verification.Smt;

/// <summary>
/// Shared SMT worker-pool sizing for <c>compile verify</c> and the LSP
/// scheduler. One formula, one cap: each Z3 context owns tens of megabytes,
/// so uncapped fan-out on a high-core machine thrashes GC.
/// <see cref="Trulic.Compiler.Config.VerifyConfig.MaxParallelSmt"/> overrides
/// the default. See SmtWorkSchedulerTests.
/// </summary>
public static class SmtParallelism
{
    /// <summary>
    /// Default worker-pool ceiling: <c>min(8, max(1, ProcessorCount - 1))</c>.
    /// The cap at 8 is an isolation guarantee (ADR-0004), not a throughput
    /// target.
    /// </summary>
    public static int DefaultWorkerCount =>
        Math.Min(8, Math.Max(1, Environment.ProcessorCount - 1));

    /// <summary>
    /// Resolve a configured bound, or <see cref="DefaultWorkerCount"/> when
    /// the project leaves <c>verify.maxParallelSmt</c> unset.
    /// </summary>
    public static int Resolve(int? configured)
    {
        if (configured is null) return DefaultWorkerCount;
        if (configured.Value < 1)
            throw new ArgumentOutOfRangeException(nameof(configured), "must be positive");
        return configured.Value;
    }
}
