using System.Collections.Concurrent;

namespace Trulic.Lsp;

/// <summary>
/// Schedules per-key callbacks with coalescing: if a schedule arrives for
/// a key whose previous schedule has not yet fired, the previous one is
/// cancelled and replaced. Used to debounce rapid text changes.
/// </summary>
internal sealed class DebouncedPerKeyScheduler : IDisposable
{
    private readonly int _delayMs;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pending = new();
    private bool _disposed;

    public DebouncedPerKeyScheduler(int delayMs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(delayMs);
        _delayMs = delayMs;
    }

    public void Schedule(string key, Func<CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(callback);
        if (_disposed)
            return;

        Cancel(key);

        var cts = new CancellationTokenSource();
        _pending[key] = cts;
        _ = RunAsync(key, callback, cts);
    }

    public bool Cancel(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_pending.TryRemove(key, out var existing))
        {
            existing.Cancel();
            existing.Dispose();
            return true;
        }
        return false;
    }

    private async Task RunAsync(string key, Func<CancellationToken, Task> callback, CancellationTokenSource cts)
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
        finally
        {
            if (_pending.TryGetValue(key, out var current) && current == cts)
            {
                _pending.TryRemove(new KeyValuePair<string, CancellationTokenSource>(key, cts));
                cts.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var kvp in _pending)
        {
            kvp.Value.Cancel();
            kvp.Value.Dispose();
        }
        _pending.Clear();
    }
}
