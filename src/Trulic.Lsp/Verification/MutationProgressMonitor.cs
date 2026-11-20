using Trulic.Verification.Mutation;

namespace Trulic.Lsp.Verification;

/// <summary>
/// What a running <c>trulic compile</c> measures, read from
/// <see cref="MutationProgressFile"/> under the root. A snapshot counts only
/// while <c>LspPolicy.MutationProgressIsLive</c> says its build still runs.
/// </summary>
internal static class MutationProgressStatus
{
    /// <summary>The live snapshot under <paramref name="root"/>, or null when
    /// no build is measuring there.</summary>
    public static MutationProgressFile? Live(
        string root, DateTimeOffset now, Func<MutationProgressFile, bool>? processRunning = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (MutationProgressFile.Read(root) is not { } snapshot) return null;
        var age = Math.Clamp((now - snapshot.Updated).TotalSeconds, 0, int.MaxValue);
        return LspPolicy.LspPolicyFunctions.MutationProgressIsLive(
            (processRunning ?? (file => file.ProcessRunning()))(snapshot), (int)age)
            ? snapshot
            : null;
    }

    /// <summary>Whether a running build is measuring
    /// <paramref name="moduleName"/>.<paramref name="declarationName"/>.</summary>
    public static bool MeasuringNow(TrulicWorkspace workspace, string moduleName, string declarationName)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        return workspace.RootPath is { } root
            && Live(root, DateTimeOffset.UtcNow) is { } snapshot
            && snapshot.Targets.Contains(moduleName + "." + declarationName, StringComparer.Ordinal);
    }

    /// <summary>The progress message the editor shows for a snapshot.</summary>
    public static string Message(MutationProgressFile snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return $"{snapshot.Phase} {snapshot.Done}/{snapshot.Items}"
            + (snapshot.Survived > 0 ? $", {snapshot.Survived} survived" : "");
    }
}

/// <summary>Where <see cref="MutationProgressMonitor"/> shows a build's
/// progress: the client's work-done progress, or a test's recorder.</summary>
internal interface IMutationProgressSink
{
    void Begin(string message);

    void Report(string message);

    void End();
}

/// <summary>
/// Shows a running build's mutation progress in the editor. It reads the
/// snapshot when the file watcher reports a change, and every
/// <see cref="Recheck"/> while a progress is shown, so a build that crashed
/// and left its snapshot behind ends the progress.
/// </summary>
internal sealed class MutationProgressMonitor : IDisposable
{
    internal static readonly TimeSpan Recheck = TimeSpan.FromSeconds(10);

    private readonly Func<string?> _root;
    private readonly IMutationProgressSink _sink;
    private readonly TimeProvider _time;
    private readonly Func<MutationProgressFile, bool>? _processRunning;
    private readonly object _gate = new();
    private ITimer? _timer;
    private string? _shown;
    private bool _disposed;

    /// <param name="root">The system root, read at each refresh: a reload of
    /// <c>trulic.json</c> can move it.</param>
    public MutationProgressMonitor(
        Func<string?> root, IMutationProgressSink sink, TimeProvider time, Func<MutationProgressFile, bool>? processRunning = null)
    {
        _root = root;
        _sink = sink;
        _time = time;
        _processRunning = processRunning;
    }

    /// <summary>Reads the snapshot again and begins, reports or ends the progress.</summary>
    public void Refresh()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var snapshot = _root() is { Length: > 0 } root ? MutationProgressStatus.Live(root, _time.GetUtcNow(), _processRunning) : null;
            if (snapshot is null)
            {
                if (_shown is null) return;
                _sink.End();
                _shown = null;
                _timer?.Dispose();
                _timer = null;
                return;
            }
            var message = MutationProgressStatus.Message(snapshot);
            if (_shown is null)
            {
                _sink.Begin(message);
                _timer = _time.CreateTimer(_ => Refresh(), null, Recheck, Recheck);
            }
            else if (!string.Equals(message, _shown, StringComparison.Ordinal))
            {
                _sink.Report(message);
            }
            _shown = message;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            if (_shown is not null) _sink.End();
            _shown = null;
        }
    }
}
