using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class SmtWorkerPoolTests
{
    [Fact]
    public async Task Capacity_BoundsAcquisition()
    {
        var sessions = new List<FakeSession>();
        using var waiting = new ManualResetEventSlim();
        using var pool = new SmtWorkerPool(1, Create, waiting.Set);
        using var first = pool.Rent(CancellationToken.None);
        waiting.Reset();

        var queued = Task.Factory.StartNew(
            () => pool.Rent(CancellationToken.None),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        Assert.True(waiting.Wait(TimeSpan.FromSeconds(2)));
        Assert.False(queued.IsCompleted);

        first.Dispose();
        using var second = await queued.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Same(first.Worker, second.Worker);
        Assert.Single(sessions);

        ISmtWorkerSession Create()
        {
            var session = new FakeSession(sessions.Count + 1);
            sessions.Add(session);
            return session;
        }
    }

    [Fact]
    public async Task ACanceledQueuedRequest_NeverStartsAWorker()
    {
        var created = 0;
        using var waiting = new ManualResetEventSlim();
        using var pool = new SmtWorkerPool(
            1, () => new FakeSession(++created), waiting.Set);
        using var first = pool.Rent(CancellationToken.None);
        waiting.Reset();
        using var cancellation = new CancellationTokenSource();

        var queued = Task.Factory.StartNew(
            () => pool.Rent(cancellation.Token),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        Assert.True(waiting.Wait(TimeSpan.FromSeconds(2)));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await queued);
        Assert.Equal(1, created);
    }

    [Fact]
    public void AnInvalidatedWorker_IsDrainedAndNeverReused()
    {
        var sessions = new List<FakeSession>();
        using var pool = new SmtWorkerPool(1, Create);
        var first = pool.Rent(CancellationToken.None);
        var failed = Assert.IsType<FakeSession>(first.Worker);
        first.Invalidate();
        first.Dispose();

        using var recovered = pool.Rent(CancellationToken.None);
        Assert.NotSame(failed, recovered.Worker);
        Assert.True(failed.KilledAndDrained);
        Assert.Equal(2, sessions.Count);

        ISmtWorkerSession Create()
        {
            var session = new FakeSession(sessions.Count + 1);
            sessions.Add(session);
            return session;
        }
    }

    [Fact]
    public void Dispose_KillsIdleAndLeasedWorkers_AndPreventsNewLeases()
    {
        var sessions = new List<FakeSession>();
        var pool = new SmtWorkerPool(2, Create);
        var leased = pool.Rent(CancellationToken.None);
        var idle = pool.Rent(CancellationToken.None);
        idle.Dispose();

        pool.Dispose();

        Assert.All(sessions, session => Assert.True(session.KilledAndDrained));
        Assert.Throws<ObjectDisposedException>(() => pool.Rent(CancellationToken.None));
        leased.Dispose();

        ISmtWorkerSession Create()
        {
            var session = new FakeSession(sessions.Count + 1);
            sessions.Add(session);
            return session;
        }
    }

    private sealed class FakeSession(int id) : ISmtWorkerSession
    {
        public int Id { get; } = id;
        public bool HasExited { get; private set; }
        public bool KilledAndDrained { get; private set; }

        public void Send(string requestPath, string responsePath)
        {
        }

        public Task<string?> ReadCompletionAsync() => Task.FromResult<string?>("completed");

        public void KillAndDrain()
        {
            KilledAndDrained = true;
            HasExited = true;
        }

        public void Dispose()
        {
        }
    }
}
