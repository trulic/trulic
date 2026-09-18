using System;

namespace Trulic.Verification.Smt;

/// <summary>
/// SMT worker-pool sizing for batch verification through <see cref="VerifyRunner"/>.
/// <see cref="Trulic.Compiler.Config.VerifyConfig.MaxParallelSmt"/> overrides
/// the default. See SmtWorkSchedulerTests.
/// </summary>
public static class SmtParallelism
{
    /// <summary>
    /// Uses the processors available to this process; see SmtWorkSchedulerTests.
    /// </summary>
    public static int DefaultWorkerCount =>
        Environment.ProcessorCount;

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
