using Trulic.Lsp.ProgressPolicy;
using Trulic.Runtime;
using Trulic.Verification.Mutation;

namespace Trulic.Lsp.Verification;

internal static class MutationProgressStatus
{
    public static MutationProgressFile? Live(
        string root, DateTimeOffset now, Func<MutationProgressFile, bool>? processRunning = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (MutationProgressFile.Read(root) is not { } snapshot) return null;
        // Rounded up, so a snapshot even a little older than the cutoff is stale.
        var age = Math.Clamp(Math.Ceiling((now - snapshot.Updated).TotalSeconds), 0, int.MaxValue);
        return ProgressPolicy.ProgressPolicyFunctions.MutationProgressIsLive(
            processRunning?.Invoke(snapshot) ?? snapshot.ProcessRunning(), (int)age)
            ? snapshot
            : null;
    }

    public static bool MeasuringNow(TrulicWorkspace workspace, string moduleName, string declarationName)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        return workspace.RootPath is { } root
            && Live(root, DateTimeOffset.UtcNow) is { } snapshot
            && snapshot.Targets.Contains(moduleName + "." + declarationName, StringComparer.Ordinal);
    }
}

internal interface IMutationProgressSink
{
    void Begin(string message);

    void Report(string message);

    void End();
}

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

    public MutationProgressMonitor(
        Func<string?> root, IMutationProgressSink sink, TimeProvider time, Func<MutationProgressFile, bool>? processRunning = null)
    {
        _root = root;
        _sink = sink;
        _time = time;
        _processRunning = processRunning;
    }

    public void Refresh()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var snapshot = _root() is { Length: > 0 } root ? MutationProgressStatus.Live(root, _time.GetUtcNow(), _processRunning) : null;
            var message = snapshot is null ? null : $"{snapshot.Phase} {snapshot.Done}/{snapshot.Items}"
                + (snapshot.Survived > 0 ? $", {snapshot.Survived} survived" : "");
            switch (ProgressPolicyFunctions.Refresh(
                _shown is null ? default : Option.Some(_shown), message is null ? default : Option.Some(message)))
            {
                case ProgressAction.NoOp:
                    return;
                case ProgressAction.Begin:
                    _sink.Begin(message!);
                    _timer = _time.CreateTimer(_ => Refresh(), null, Recheck, Recheck);
                    break;
                case ProgressAction.Report:
                    _sink.Report(message!);
                    break;
                case ProgressAction.End:
                    _sink.End();
                    _timer?.Dispose();
                    _timer = null;
                    break;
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
