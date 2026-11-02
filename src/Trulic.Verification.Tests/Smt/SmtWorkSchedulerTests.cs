using System;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The slot-ordered SMT worker loop (#1014): degree 1 stays sequential,
/// a positive bound greater than 1 overlaps independent work, a non-positive
/// bound is refused, and cancellation is observed before any item runs.
/// </summary>
public sealed class SmtWorkSchedulerTests
{
    [Fact]
    public void For_RejectsNonPositiveBound()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SmtWorkScheduler.For(1, 0, _ => { }, CancellationToken.None));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SmtWorkScheduler.For(1, -1, _ => { }, CancellationToken.None));
    }

    [Fact]
    public void For_AlreadyCancelled_ThrowsWithoutInvokingBody()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var invoked = 0;
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SmtWorkScheduler.For(4, 2, _ => Interlocked.Increment(ref invoked), cts.Token));
        Assert.Equal(0, invoked);
    }

    [Fact]
    public void For_DegreeOne_NeverOverlaps()
    {
        var current = 0;
        var max = 0;
        SmtWorkScheduler.For(8, 1, _ =>
        {
            var n = Interlocked.Increment(ref current);
            int snapshot;
            do
            {
                snapshot = Volatile.Read(ref max);
            } while (n > snapshot && Interlocked.CompareExchange(ref max, n, snapshot) != snapshot);
            Thread.Sleep(15);
            Interlocked.Decrement(ref current);
        });
        Assert.Equal(1, max);
    }

    [Fact]
    public async Task For_DegreeTwo_OverlapsIndependentWork()
    {
        using var firstStarted = new ManualResetEventSlim(false);
        using var secondStarted = new ManualResetEventSlim(false);
        // Blocking the caller must not consume a pool worker needed by Parallel.For.
        await Task.Factory.StartNew(() =>
        {
            SmtWorkScheduler.For(2, 2, i =>
            {
                if (i == 0)
                {
                    firstStarted.Set();
                    Assert.True(secondStarted.Wait(TimeSpan.FromSeconds(5)),
                        "degree 2 must overlap the two items; the second never started.");
                }
                else
                {
                    secondStarted.Set();
                    Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(5)),
                        "degree 2 must overlap the two items; the first never started.");
                }
            });
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    [Fact]
    public void Resolve_Null_UsesAvailableProcessors()
    {
        Assert.Equal(Environment.ProcessorCount, SmtParallelism.DefaultWorkerCount);
        Assert.Equal(Environment.ProcessorCount, SmtParallelism.Resolve(null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(32)]
    public void Resolve_Configured_UsesTheBound(int bound)
    {
        Assert.Equal(bound, SmtParallelism.Resolve(bound));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Resolve_NonPositive_RejectsTheBound(int bound)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => SmtParallelism.Resolve(bound));
        Assert.Equal("configured", exception.ParamName);
    }
}
