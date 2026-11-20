using System.Diagnostics.CodeAnalysis;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Server.WorkDone;

namespace Trulic.Lsp.Verification;

/// <summary>
/// The client's work-done progress (<c>window/workDoneProgress</c>) as an
/// <see cref="IMutationProgressSink"/>. The steps run in order on one queue,
/// because creating the progress is a request the client answers.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "LSP framework glue; MutationProgressMonitorTests pin what the monitor sends.")]
internal sealed class WorkDoneProgressSink(ILanguageServer server) : IMutationProgressSink
{
    private const string Title = "Trulic mutation";

    private readonly object _gate = new();
    private Task _queue = Task.CompletedTask;
    private IWorkDoneObserver? _observer;

    public void Begin(string message) => Enqueue(async () =>
    {
        if (!server.WorkDoneManager.IsSupported) return;
        _observer = await server.WorkDoneManager
            .Create(new WorkDoneProgressBegin { Title = Title, Message = message, Cancellable = false })
            .ConfigureAwait(false);
    });

    public void Report(string message) => Enqueue(() =>
    {
        _observer?.OnNext(new WorkDoneProgressReport { Message = message });
        return Task.CompletedTask;
    });

    public void End() => Enqueue(() =>
    {
        // Dispose sends the one end notification (OmniSharp 0.19.9).
        _observer?.Dispose();
        _observer = null;
        return Task.CompletedTask;
    });

    private void Enqueue(Func<Task> step)
    {
        lock (_gate)
        {
            _queue = _queue.ContinueWith(
                    async _ =>
                    {
                        try { await step().ConfigureAwait(false); }
#pragma warning disable CA1031 // A client that refuses progress loses the progress, not the server.
                        catch (Exception) { _observer = null; }
#pragma warning restore CA1031
                    },
                    CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default)
                .Unwrap();
        }
    }
}
