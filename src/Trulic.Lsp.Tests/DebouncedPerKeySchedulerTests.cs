namespace Trulic.Lsp.Tests;

public class DebouncedPerKeySchedulerTests
{
    private const int ShortDelayMs = 20;
    // Generous wait; individual tests still fail fast if the scheduler misbehaves.
    private const int WaitMs = 200;

    [Fact]
    public async Task Scheduled_callback_fires_after_delay()
    {
        using var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);
        var tcs = new TaskCompletionSource();

        scheduler.Schedule("a", _ =>
        {
            tcs.TrySetResult();
            return Task.CompletedTask;
        });

        var completed = await Task.WhenAny(tcs.Task, Task.Delay(WaitMs));
        Assert.Same(tcs.Task, completed);
    }

    [Fact]
    public async Task Second_schedule_for_same_key_cancels_first()
    {
        using var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);
        var firstFired = false;
        var secondFired = new TaskCompletionSource();

        scheduler.Schedule("a", _ =>
        {
            firstFired = true;
            return Task.CompletedTask;
        });

        // Supersede immediately, before the first delay elapses.
        scheduler.Schedule("a", _ =>
        {
            secondFired.TrySetResult();
            return Task.CompletedTask;
        });

        await Task.WhenAny(secondFired.Task, Task.Delay(WaitMs));
        Assert.True(secondFired.Task.IsCompletedSuccessfully);
        Assert.False(firstFired);
    }

    [Fact]
    public async Task Cancel_prevents_callback_from_firing()
    {
        using var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);
        var fired = false;

        scheduler.Schedule("a", _ =>
        {
            fired = true;
            return Task.CompletedTask;
        });

        var cancelled = scheduler.Cancel("a");
        await Task.Delay(WaitMs);

        Assert.True(cancelled);
        Assert.False(fired);
    }

    [Fact]
    public void Cancel_unknown_key_returns_false()
    {
        using var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);
        Assert.False(scheduler.Cancel("missing"));
    }

    [Fact]
    public async Task Different_keys_do_not_cancel_each_other()
    {
        using var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);
        var aFired = new TaskCompletionSource();
        var bFired = new TaskCompletionSource();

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

        await Task.WhenAll(
            Task.WhenAny(aFired.Task, Task.Delay(WaitMs)),
            Task.WhenAny(bFired.Task, Task.Delay(WaitMs)));

        Assert.True(aFired.Task.IsCompletedSuccessfully);
        Assert.True(bFired.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Dispose_cancels_pending_callbacks()
    {
        var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);
        var fired = false;
        scheduler.Schedule("a", _ =>
        {
            fired = true;
            return Task.CompletedTask;
        });

        scheduler.Dispose();
        await Task.Delay(WaitMs);

        Assert.False(fired);
    }

    [Fact]
    public void Schedule_after_dispose_is_noop()
    {
        var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);
        scheduler.Dispose();

        // Should not throw.
        scheduler.Schedule("a", _ => Task.CompletedTask);
    }

    [Fact]
    public void Negative_delay_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DebouncedPerKeyScheduler(-1));
    }

    [Fact]
    public void Schedule_null_key_throws()
    {
        using var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);
        Assert.Throws<ArgumentNullException>(() => scheduler.Schedule(null!, _ => Task.CompletedTask));
    }

    [Fact]
    public void Schedule_null_callback_throws()
    {
        using var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);
        Assert.Throws<ArgumentNullException>(() => scheduler.Schedule("a", null!));
    }

    [Fact]
    public void Cancel_null_key_throws()
    {
        using var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);
        Assert.Throws<ArgumentNullException>(() => scheduler.Cancel(null!));
    }

    [Fact]
    public async Task Callback_cancellation_token_is_triggered_on_cancel_after_delay()
    {
        // If the callback is still running when cancel is called, the CT passed
        // to the callback should be cancelled.
        using var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);
        var entered = new TaskCompletionSource();
        var observedCancellation = new TaskCompletionSource<bool>();

        scheduler.Schedule("a", async ct =>
        {
            entered.TrySetResult();
            try
            {
                await Task.Delay(WaitMs, ct);
                observedCancellation.TrySetResult(false);
            }
            catch (TaskCanceledException)
            {
                observedCancellation.TrySetResult(true);
            }
        });

        await entered.Task;
        scheduler.Cancel("a");

        var result = await observedCancellation.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.True(result);
    }

    [Fact]
    public async Task Callback_exception_is_routed_to_error_sink()
    {
        Exception? observed = null;
        var errorSeen = new TaskCompletionSource();
        using var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs, ex =>
        {
            observed = ex;
            errorSeen.TrySetResult();
        });

        scheduler.Schedule("a", _ => throw new InvalidOperationException("boom"));

        await errorSeen.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.IsType<InvalidOperationException>(observed);
        Assert.Equal("boom", observed!.Message);
    }

    [Fact]
    public async Task Scheduler_survives_callback_exception()
    {
        // After a callback throws, subsequent schedules must still fire.
        using var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs, _ => { });
        scheduler.Schedule("a", _ => throw new InvalidOperationException("boom"));
        await Task.Delay(WaitMs);

        var fired = new TaskCompletionSource();
        scheduler.Schedule("b", _ =>
        {
            fired.TrySetResult();
            return Task.CompletedTask;
        });
        await fired.Task.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Error_sink_exception_does_not_propagate()
    {
        // If the onError handler itself throws, the scheduler must stay healthy.
        using var scheduler = new DebouncedPerKeyScheduler(
            ShortDelayMs,
            _ => throw new InvalidOperationException("sink failure"));

        scheduler.Schedule("a", _ => throw new InvalidOperationException("callback failure"));
        await Task.Delay(WaitMs);

        var fired = new TaskCompletionSource();
        scheduler.Schedule("b", _ =>
        {
            fired.TrySetResult();
            return Task.CompletedTask;
        });
        await fired.Task.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Cancel_does_not_dispose_token_while_callback_is_running()
    {
        // Regression guard: Cancel previously disposed the CTS synchronously,
        // which could throw ObjectDisposedException inside the callback that
        // still held the token.
        using var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);
        var entered = new TaskCompletionSource();
        var canObserveToken = new TaskCompletionSource<bool>();

        scheduler.Schedule("a", async ct =>
        {
            entered.TrySetResult();
            // Intentionally NOT forwarding ct: we want the delay to complete
            // so we can inspect the token after Cancel has been called.
            await Task.Delay(50, CancellationToken.None);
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

        await entered.Task;
        scheduler.Cancel("a");

        var observed = await canObserveToken.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.True(observed);
    }

    [Fact]
    public async Task Concurrent_schedules_for_same_key_coalesce_to_one_fire()
    {
        // Hammer Schedule from many threads; exactly one of the scheduled
        // callbacks should fire (the one that ends up installed last).
        using var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);
        var fireCount = 0;

        const int ScheduleCount = 200;
        Parallel.For(0, ScheduleCount, _ =>
        {
            scheduler.Schedule("a", ct =>
            {
                if (!ct.IsCancellationRequested)
                    Interlocked.Increment(ref fireCount);
                return Task.CompletedTask;
            });
        });

        // Give the last-installed callback time to fire.
        await Task.Delay(WaitMs);

        Assert.Equal(1, fireCount);
    }

    [Fact]
    public async Task Schedule_racing_dispose_does_not_leak_entries()
    {
        // Interleave Schedule calls with Dispose from another thread; all
        // scheduled callbacks should be either cancelled or never fire.
        var fireCount = 0;
        var scheduler = new DebouncedPerKeyScheduler(ShortDelayMs);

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

        // Any callbacks that had begun running before Dispose may have
        // already incremented; we only require that no MORE fire after.
        var after = fireCount;
        await Task.Delay(WaitMs);
        Assert.Equal(after, fireCount);
    }
}
