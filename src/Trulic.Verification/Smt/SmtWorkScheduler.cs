using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace Trulic.Verification.Smt;

/// <summary>
/// Slot-ordered bounded parallel loop used by
/// <see cref="ProofConjectureDispatcher"/> and
/// <see cref="ModuleVcGenerator"/> to discharge independent SMT work.
/// Degree 1 stays a sequential <c>for</c> so cancellation is observed
/// between items exactly as the pre-parallel dispatcher did.
/// See SmtWorkSchedulerTests.
/// </summary>
internal static class SmtWorkScheduler
{
    internal static void For(
        int count,
        int maxParallelSmt,
        Action<int> body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxParallelSmt, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (count == 0) return;
        cancellationToken.ThrowIfCancellationRequested();

        if (maxParallelSmt == 1 || count == 1)
        {
            for (var i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                body(i);
            }
            return;
        }

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxParallelSmt,
            CancellationToken = cancellationToken,
        };
        try
        {
            Parallel.For(0, count, options, body);
        }
        catch (AggregateException ex) when (ex.InnerExceptions.Count == 1)
        {
            ExceptionDispatchInfo.Capture(ex.InnerExceptions[0]).Throw();
        }
    }
}
