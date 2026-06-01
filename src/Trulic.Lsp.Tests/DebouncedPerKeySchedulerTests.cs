using Microsoft.Extensions.Time.Testing;

namespace Trulic.Lsp.Tests;

/// <summary>
/// Contract tests for <see cref="DebouncedPerKeyScheduler"/>. All ordering,
/// cancellation, and coalescing contracts run on a <see cref="FakeTimeProvider"/>
/// so they cannot fail because test code was descheduled between two statements
/// (#316). One smoke test keeps the real clock to verify wall-clock wiring.
/// </summary>
public class DebouncedPerKeySchedulerTests
{
    // Fake-time tests use a delay far longer than any test timeout: if the
    // scheduler ever falls back to the real clock, these tests fail loudly
    // instead of silently passing on wall-clock timing.
    private const int FakeDelayMs = 60 * 60 * 1000;
    private static readonly TimeSpan FakeDelay = TimeSpan.FromMilliseconds(FakeDelayMs);

    // Upper bound on awaiting a callback that fake-time advancement has already
    // unblocked. Only ever reached when the scheduler misbehaves.
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);

    private static void AdvancePastDelay(FakeTimeProvider time) =>
        time.Advance(FakeDelay + TimeSpan.FromSeconds(1));

    private static TaskCompletionSource NewTcs() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Drains queued thread-pool continuations so a callback the scheduler
    // wrongly let fire becomes observable before a negative assertion. A
    // correct scheduler never fires these callbacks, so draining can never
    // make a passing test flaky — it only improves detection of misbehavior.
    private static async Task DrainContinuationsAsync()
    {
        for (var i = 0; i < 10; i++)
            await Task.Yield();
    }

    // -------------------------------------------------------------------
    // Wall-clock smoke test (the only test on the real clock)
    // -------------------------------------------------------------------

    [Fact]
    public async Task Scheduled_callback_fires_after_delay_on_real_clock()
    {
        // Smoke test: the production constructor debounces on the system
        // clock. No upper-bound assertion on timing — just "eventually fires".
        using var scheduler = new DebouncedPerKeyScheduler(delayMs: 10);
        var fired = NewTcs();

        scheduler.Schedule("a", _ =>
        {
            fired.TrySetResult();
            return Task.CompletedTask;
        });

        await fired.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    // -------------------------------------------------------------------
    // Ordering / cancellation / coalescing contracts (fake time)
    // -------------------------------------------------------------------

    [Fact]
    public async Task Callback_does_not_fire_before_delay_elapses()
    {
        var time = new FakeTimeProvider();
        using var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, time);
        var fireCount = 0;
        var fired = NewTcs();

        scheduler.Schedule("a", _ =>
        {
            Interlocked.Increment(ref fireCount);
            fired.TrySetResult();
            return Task.CompletedTask;
        });

        // Just short of the deadline: the debounce timer must not fire.
        time.Advance(FakeDelay - TimeSpan.FromMilliseconds(1));
        await DrainContinuationsAsync();
        Assert.Equal(0, Volatile.Read(ref fireCount));

        // Crossing the deadline fires exactly once.
        time.Advance(TimeSpan.FromMilliseconds(2));
        await fired.Task.WaitAsync(DrainTimeout);
        Assert.Equal(1, Volatile.Read(ref fireCount));
    }

    [Fact]
    public async Task Second_schedule_for_same_key_cancels_first()
    {
        var time = new FakeTimeProvider();
        using var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, time);
        var firstFired = false;
        var secondFired = NewTcs();

        scheduler.Schedule("a", _ =>
        {
            firstFired = true;
            return Task.CompletedTask;
        });

        // Time is frozen, so the first delay cannot have elapsed yet; this
        // supersedes it deterministically.
        scheduler.Schedule("a", _ =>
        {
            secondFired.TrySetResult();
            return Task.CompletedTask;
        });

        AdvancePastDelay(time);
        await secondFired.Task.WaitAsync(DrainTimeout);
        await DrainContinuationsAsync();
        Assert.False(firstFired);
    }

    [Fact]
    public async Task Cancel_prevents_callback_from_firing()
    {
        var time = new FakeTimeProvider();
        using var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, time);
        var fired = false;

        scheduler.Schedule("a", _ =>
        {
            fired = true;
            return Task.CompletedTask;
        });

        // Cancel before any time passes: the callback can never run.
        var cancelled = scheduler.Cancel("a");
        AdvancePastDelay(time);
        await DrainContinuationsAsync();

        Assert.True(cancelled);
        Assert.False(fired);
    }

    [Fact]
    public void Cancel_unknown_key_returns_false()
    {
        var time = new FakeTimeProvider();
        using var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, time);
        Assert.False(scheduler.Cancel("missing"));
    }

    [Fact]
    public async Task Different_keys_do_not_cancel_each_other()
    {
        var time = new FakeTimeProvider();
        using var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, time);
        var aFired = NewTcs();
        var bFired = NewTcs();

        scheduler.Schedule("a", _ =>
        {
            aFired.TrySetResult();
            return Task.CompletedTask;
        });
        scheduler.Schedule("b", _ =>
        {
            bFired.TrySetResult();
            return Task.CompletedTask;
        });

        AdvancePastDelay(time);

        await aFired.Task.WaitAsync(DrainTimeout);
        await bFired.Task.WaitAsync(DrainTimeout);
    }

    [Fact]
    public async Task Dispose_cancels_pending_callbacks()
    {
        var time = new FakeTimeProvider();
        var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, time);
        var fired = false;
        scheduler.Schedule("a", _ =>
        {
            fired = true;
            return Task.CompletedTask;
        });

        // Dispose before any time passes: the callback can never run.
        scheduler.Dispose();
        AdvancePastDelay(time);
        await DrainContinuationsAsync();

        Assert.False(fired);
    }

    [Fact]
    public async Task Callback_cancellation_token_is_triggered_on_cancel_after_delay()
    {
        // If the callback is still running when Cancel is called, the CT passed
        // to the callback should be cancelled.
        var time = new FakeTimeProvider();
        using var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, time);
        var entered = NewTcs();
        var observedCancellation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        scheduler.Schedule("a", async ct =>
        {
            entered.TrySetResult();
            try
            {
                // Completes only via cancellation, never via the clock.
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                observedCancellation.TrySetResult(false);
            }
            catch (TaskCanceledException)
            {
                observedCancellation.TrySetResult(true);
            }
        });

        AdvancePastDelay(time);
        await entered.Task.WaitAsync(DrainTimeout);
        scheduler.Cancel("a");

        var result = await observedCancellation.Task.WaitAsync(DrainTimeout);
        Assert.True(result);
    }

    [Fact]
    public async Task Cancel_does_not_dispose_token_while_callback_is_running()
    {
        // Regression guard: Cancel previously disposed the CTS synchronously,
        // which could throw ObjectDisposedException inside the callback that
        // still held the token.
        var time = new FakeTimeProvider();
        using var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, time);
        var entered = NewTcs();
        var cancelCalled = NewTcs();
        var canObserveToken = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        scheduler.Schedule("a", async ct =>
        {
            entered.TrySetResult();
            // Hold the callback open until the test has called Cancel — a
            // gate, not a sleep, so no race with the test thread.
            await cancelCalled.Task;
            try
            {
                // Would throw ObjectDisposedException if the CTS was disposed.
                _ = ct.IsCancellationRequested;
                canObserveToken.TrySetResult(true);
            }
            catch (ObjectDisposedException)
            {
                canObserveToken.TrySetResult(false);
            }
        });

        AdvancePastDelay(time);
        await entered.Task.WaitAsync(DrainTimeout);
        scheduler.Cancel("a");
        cancelCalled.TrySetResult();

        var observed = await canObserveToken.Task.WaitAsync(DrainTimeout);
        Assert.True(observed);
    }

    [Fact]
    public async Task Concurrent_schedules_for_same_key_coalesce_to_one_fire()
    {
        // Hammer Schedule from many threads; exactly one of the scheduled
        // callbacks should fire (the one that ends up installed last).
        var time = new FakeTimeProvider();
        using var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, time);
        var fireCount = 0;
        var anyFired = NewTcs();

        const int ScheduleCount = 200;
        Parallel.For(0, ScheduleCount, _ =>
        {
            scheduler.Schedule("a", ct =>
            {
                if (!ct.IsCancellationRequested)
                {
                    Interlocked.Increment(ref fireCount);
                    anyFired.TrySetResult();
                }
                return Task.CompletedTask;
            });
        });

        // Time is frozen while the schedules race each other, so no callback
        // can fire until we advance — the coalescing outcome is settled first.
        Assert.Equal(0, Volatile.Read(ref fireCount));

        AdvancePastDelay(time);
        await anyFired.Task.WaitAsync(DrainTimeout);
        // Drain so a wrongly-surviving second callback is counted before the assert.
        await DrainContinuationsAsync();
        Assert.Equal(1, Volatile.Read(ref fireCount));
    }

    [Fact]
    public async Task Schedule_racing_dispose_does_not_leak_entries()
    {
        // Interleave Schedule calls with Dispose from another thread; no
        // callback may fire afterwards, even once time advances.
        var time = new FakeTimeProvider();
        var fireCount = 0;
        var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, time);

        var scheduling = Task.Run(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                scheduler.Schedule($"k{i}", ct =>
                {
                    if (!ct.IsCancellationRequested)
                        Interlocked.Increment(ref fireCount);
                    return Task.CompletedTask;
                });
            }
        });

        // Race the disposal against the scheduling loop.
        scheduler.Dispose();
        await scheduling;

        // Time never advanced, so nothing fired before Dispose; every entry
        // must now be cancelled, so advancing must fire nothing either.
        AdvancePastDelay(time);
        await DrainContinuationsAsync();
        Assert.Equal(0, Volatile.Read(ref fireCount));
    }

    // -------------------------------------------------------------------
    // Error-path contracts (fake time)
    // -------------------------------------------------------------------

    [Fact]
    public async Task Callback_exception_is_routed_to_error_sink()
    {
        var time = new FakeTimeProvider();
        Exception? observed = null;
        var errorSeen = NewTcs();
        using var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, time, ex =>
        {
            observed = ex;
            errorSeen.TrySetResult();
        });

        scheduler.Schedule("a", _ => throw new InvalidOperationException("boom"));
        AdvancePastDelay(time);

        await errorSeen.Task.WaitAsync(DrainTimeout);
        Assert.IsType<InvalidOperationException>(observed);
        Assert.Equal("boom", observed!.Message);
    }

    [Fact]
    public async Task Scheduler_survives_callback_exception()
    {
        // After a callback throws, subsequent schedules must still fire.
        var time = new FakeTimeProvider();
        var errorSeen = NewTcs();
        using var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, time, _ => errorSeen.TrySetResult());

        scheduler.Schedule("a", _ => throw new InvalidOperationException("boom"));
        AdvancePastDelay(time);
        await errorSeen.Task.WaitAsync(DrainTimeout);

        var fired = NewTcs();
        scheduler.Schedule("b", _ =>
        {
            fired.TrySetResult();
            return Task.CompletedTask;
        });
        AdvancePastDelay(time);
        await fired.Task.WaitAsync(DrainTimeout);
    }

    [Fact]
    public async Task Error_sink_exception_does_not_propagate()
    {
        // If the onError handler itself throws, the scheduler must stay healthy.
        var time = new FakeTimeProvider();
        using var scheduler = new DebouncedPerKeyScheduler(
            FakeDelayMs,
            time,
            _ => throw new InvalidOperationException("sink failure"));

        scheduler.Schedule("a", _ => throw new InvalidOperationException("callback failure"));
        AdvancePastDelay(time);

        var fired = NewTcs();
        scheduler.Schedule("b", _ =>
        {
            fired.TrySetResult();
            return Task.CompletedTask;
        });
        AdvancePastDelay(time);
        await fired.Task.WaitAsync(DrainTimeout);
    }

    // -------------------------------------------------------------------
    // Argument validation and lifecycle edges (no clock involved)
    // -------------------------------------------------------------------

    [Fact]
    public void Schedule_after_dispose_is_noop()
    {
        var time = new FakeTimeProvider();
        var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, time);
        scheduler.Dispose();

        // Should not throw.
        scheduler.Schedule("a", _ => Task.CompletedTask);
    }

    [Fact]
    public void Negative_delay_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DebouncedPerKeyScheduler(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DebouncedPerKeyScheduler(-1, new FakeTimeProvider()));
    }

    [Fact]
    public void Null_time_provider_throws()
    {
        Assert.Throws<ArgumentNullException>(() => new DebouncedPerKeyScheduler(10, timeProvider: null!));
    }

    [Fact]
    public void Schedule_null_key_throws()
    {
        using var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, new FakeTimeProvider());
        Assert.Throws<ArgumentNullException>(() => scheduler.Schedule(null!, _ => Task.CompletedTask));
    }

    [Fact]
    public void Schedule_null_callback_throws()
    {
        using var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, new FakeTimeProvider());
        Assert.Throws<ArgumentNullException>(() => scheduler.Schedule("a", null!));
    }

    [Fact]
    public void Cancel_null_key_throws()
    {
        using var scheduler = new DebouncedPerKeyScheduler(FakeDelayMs, new FakeTimeProvider());
        Assert.Throws<ArgumentNullException>(() => scheduler.Cancel(null!));
    }
}
