using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Trulic.Lsp;

/// <summary>
/// Schedules per-key callbacks with coalescing: if a schedule arrives for
/// a key whose previous schedule has not yet fired, the previous one is
/// cancelled and replaced. Used to debounce rapid text changes.
/// </summary>
/// <remarks>
/// CancellationTokenSource lifecycle: the CTS for each scheduled run is
/// disposed exactly once, in the finally block of its own RunAsync task.
/// Cancel() and Dispose() only cancel — they never dispose in-flight CTSs,
/// which would cause ObjectDisposedException inside the callback.
///
/// Thread safety: Schedule/Cancel/Dispose are safe to call concurrently.
/// The cancel-and-replace step in Schedule runs inside ConcurrentDictionary's
/// update factory so two concurrent schedules for the same key cannot both
/// install a CTS.
///
/// Time: the debounce window is measured against an injectable TimeProvider
/// (system clock in production) so contract tests can advance time explicitly
/// instead of racing the wall clock.
/// </remarks>
internal sealed class DebouncedPerKeyScheduler : IDisposable
{
    private readonly TimeSpan _delay;
    private readonly TimeProvider _timeProvider;
    private readonly Action<Exception>? _onError;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pending = new();
    private int _disposed;

    /// <summary>
    /// Creates a scheduler that debounces on the system clock.
    /// </summary>
    public DebouncedPerKeyScheduler(int delayMs, Action<Exception>? onError = null)
        : this(delayMs, TimeProvider.System, onError)
    {
    }

    /// <summary>
    /// Creates a scheduler that debounces on the given <see cref="TimeProvider"/>.
    /// Tests inject a fake provider so debounce contracts can be asserted by
    /// advancing time explicitly instead of racing the wall clock.
    /// </summary>
    public DebouncedPerKeyScheduler(int delayMs, TimeProvider timeProvider, Action<Exception>? onError = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(delayMs);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _delay = TimeSpan.FromMilliseconds(delayMs);
        _timeProvider = timeProvider;
        _onError = onError;
    }

    [SuppressMessage("Reliability", "CA2025:Ensure tasks using IDisposable instances complete before the instances are disposed",
        Justification = "Deliberate fire-and-forget: RunAsync owns the CancellationTokenSource and disposes it exactly once in its own finally block (see class remarks).")]
    public void Schedule(string key, Func<CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(callback);
        if (Volatile.Read(ref _disposed) != 0)
            return;

        var cts = new CancellationTokenSource();

        // Atomic cancel-and-replace: if two threads race here, exactly one
        // CTS ends up installed; the other is cancelled inside the factory.
        // The update factory may be invoked more than once by the dictionary
        // under contention (internal CAS retry). A previously-observed CTS
        // may already have been disposed by its own RunAsync finally between
        // invocations, so we tolerate ObjectDisposedException as "already in
        // a terminal state, nothing to cancel".
        _pending.AddOrUpdate(
            key,
            static (_, c) => c,
            static (_, existing, c) =>
            {
                SafeCancel(existing);
                return c;
            },
            cts);

        // Race with Dispose: if disposal happened between the Volatile.Read
        // above and AddOrUpdate, our entry may survive _pending.Clear().
        // Remove it ourselves and cancel.
        if (Volatile.Read(ref _disposed) != 0)
        {
            if (_pending.TryRemove(new KeyValuePair<string, CancellationTokenSource>(key, cts)))
            {
                SafeCancel(cts);
                cts.Dispose();
            }
            return;
        }

        _ = RunAsync(key, callback, cts);
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Cancel only cancels the removed CTS; disposing it here would race the owning RunAsync task that disposes it (see class remarks).")]
    public bool Cancel(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_pending.TryRemove(key, out var existing))
        {
            SafeCancel(existing);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Cancels a CTS, tolerating ObjectDisposedException. Under contention,
    /// a superseded CTS may be disposed by its own RunAsync finally block
    /// before we get a chance to cancel it; disposal implies the terminal
    /// state we wanted anyway.
    /// </summary>
    private static void SafeCancel(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task RunAsync(string key, Func<CancellationToken, Task> callback, CancellationTokenSource cts)
    {
        try
        {
            try
            {
                await Task.Delay(_delay, _timeProvider, cts.Token).ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                return;
            }

            try
            {
                await callback(cts.Token).ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                // Callback was cancelled mid-flight; treat as cancelled.
            }
            catch (Exception ex)
            {
                // Fire-and-forget: surface via the optional error sink so
                // caller-side exceptions don't die silently as unobserved
                // task faults.
                InvokeErrorSink(ex);
            }
        }
        finally
        {
            if (_pending.TryGetValue(key, out var current) && current == cts)
                _pending.TryRemove(new KeyValuePair<string, CancellationTokenSource>(key, cts));
            cts.Dispose();
        }
    }

    private void InvokeErrorSink(Exception ex)
    {
        if (_onError is null) return;
        try
        {
            _onError(ex);
        }
        catch
        {
            // The error sink itself threw; there is nowhere left to report to.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        foreach (var kvp in _pending)
            SafeCancel(kvp.Value);
        // Each in-flight RunAsync disposes its own CTS in its finally block.
        _pending.Clear();
    }
}
