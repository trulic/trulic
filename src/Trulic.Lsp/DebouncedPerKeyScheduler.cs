using System.Collections.Concurrent;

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
/// </remarks>
internal sealed class DebouncedPerKeyScheduler : IDisposable
{
    private readonly int _delayMs;
    private readonly Action<Exception>? _onError;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pending = new();
    private int _disposed;

    public DebouncedPerKeyScheduler(int delayMs, Action<Exception>? onError = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(delayMs);
        _delayMs = delayMs;
        _onError = onError;
    }

    public void Schedule(string key, Func<CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(callback);
        if (Volatile.Read(ref _disposed) != 0)
            return;

        var cts = new CancellationTokenSource();

        // Atomic cancel-and-replace: if two threads race here, exactly one
        // CTS ends up installed; the other is cancelled inside the factory.
        _pending.AddOrUpdate(
            key,
            static (_, c) => c,
            static (_, existing, c) =>
            {
                existing.Cancel();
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
                cts.Cancel();
                cts.Dispose();
            }
            return;
        }

        _ = RunAsync(key, callback, cts);
    }

    public bool Cancel(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_pending.TryRemove(key, out var existing))
        {
            existing.Cancel();
            return true;
        }
        return false;
    }

    private async Task RunAsync(string key, Func<CancellationToken, Task> callback, CancellationTokenSource cts)
    {
        try
        {
            try
            {
                await Task.Delay(_delayMs, cts.Token).ConfigureAwait(false);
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
            kvp.Value.Cancel();
        // Each in-flight RunAsync disposes its own CTS in its finally block.
        _pending.Clear();
    }
}
