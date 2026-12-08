using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Trulic.Lsp;

internal sealed class DebouncedPerKeyScheduler : IDisposable
{
    private readonly TimeSpan _delay;
    private readonly TimeProvider _timeProvider;
    private readonly Action<Exception>? _onError;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pending = new();
    private int _disposed;

    public DebouncedPerKeyScheduler(int delayMs, Action<Exception>? onError = null)
        : this(delayMs, TimeProvider.System, onError)
    {
    }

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

        _pending.AddOrUpdate(
            key,
            static (_, c) => c,
            static (_, existing, c) =>
            {
                SafeCancel(existing);
                return c;
            },
            cts);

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
