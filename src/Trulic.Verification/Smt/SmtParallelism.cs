using System;

namespace Trulic.Verification.Smt;

public static class SmtParallelism
{
    public static int DefaultWorkerCount =>
        Environment.ProcessorCount;

    public static int Resolve(int? configured)
    {
        if (configured is null) return DefaultWorkerCount;
        if (configured.Value < 1)
            throw new ArgumentOutOfRangeException(nameof(configured), "must be positive");
        return configured.Value;
    }
}
