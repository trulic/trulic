using System.Diagnostics.CodeAnalysis;
using MediatR;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Server.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Window;
using Trulic.Lsp.Verification;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;

namespace Trulic.Lsp;

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; pure logic in DefinitionResolver / HoverProvider / etc. is tested directly, the wrappers are exercised by the VS Code extension smoke test.")]
internal sealed class TextDocumentSyncHandler : TextDocumentSyncHandlerBase, IDisposable
{
    private const int DebounceDelayMs = 150;

    private readonly TrulicWorkspace _workspace;
    private readonly ILanguageServerFacade _server;
    private readonly DebouncedPerKeyScheduler _scheduler;
    private readonly Func<LiveVerificationCoordinator?> _coordinator;
    private readonly Func<LiveMutationCoordinator?> _liveMutation;
    private readonly LspCapabilityState _capabilities;

    public TextDocumentSyncHandler(
        TrulicWorkspace workspace,
        ILanguageServerFacade server,
        Func<LiveVerificationCoordinator?> coordinator,
        Func<LiveMutationCoordinator?> liveMutation,
        LspCapabilityState capabilities)
    {
        _workspace = workspace;
        _server = server;
        _coordinator = coordinator;
        _liveMutation = liveMutation;
        _capabilities = capabilities;
        _scheduler = new DebouncedPerKeyScheduler(
            DebounceDelayMs,
            ex => _server.Window.LogError($"Trulic LSP debounced update failed: {ex}"));
    }

    public void Dispose() => _scheduler.Dispose();

    public override TextDocumentAttributes GetTextDocumentAttributes(DocumentUri uri) =>
        new(uri, "trulic");

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override TextDocumentSyncRegistrationOptions CreateRegistrationOptions(
        TextSynchronizationCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            Change = TextDocumentSyncKind.Full,
        };

    public override Task<Unit> Handle(DidOpenTextDocumentParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        _workspace.OpenDocument(uri, request.TextDocument.Text, request.TextDocument.Version);
        _liveMutation()?.OnWorkspaceChanged(_workspace, uri);
        PublishDiagnostics(uri);
        var module = _workspace.GetDocumentSource(uri);
        var coordinator = _coordinator();
        if (coordinator is not null)
        {
            if (module is not null)
                LogFaults(coordinator.OnDocumentChangedAsync(uri, module, token), "initial verification");
            else
                LogFaults(coordinator.InvalidateFileAsync(uri), "invalidate-on-open");
        }
        return Unit.Task;
    }

    private void LogFaults(Task task, string what) =>
        _ = task.ContinueWith(
            t => _server.Window.LogError(
                $"Trulic LSP {what} failed: {t.Exception!.InnerException ?? t.Exception}"),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    public override Task<Unit> Handle(DidChangeTextDocumentParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var changes = request.ContentChanges.ToList();
        if (changes.Count == 0)
            return Unit.Task;
        var text = changes[^1].Text;
        var version = request.TextDocument.Version;
        _workspace.ReceiveText(uri, text, version);

        _scheduler.Schedule(uri, async scheduledToken =>
        {
            if (scheduledToken.IsCancellationRequested)
                return;
            _workspace.UpdateDocument(uri, text, version);
            _liveMutation()?.OnWorkspaceChanged(_workspace, uri);
            PublishDiagnostics(uri);
            var module = _workspace.GetDocumentSource(uri);
            var coordinator = _coordinator();
            if (coordinator is null)
                return;
            if (module is not null)
                await coordinator.OnDocumentChangedAsync(uri, module, scheduledToken).ConfigureAwait(false);
            else
                await coordinator.InvalidateFileAsync(uri).ConfigureAwait(false);
        });

        return Unit.Task;
    }

    public override async Task<Unit> Handle(DidCloseTextDocumentParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        _scheduler.Cancel(uri);
        _workspace.CloseDocument(uri);
        _liveMutation()?.OnWorkspaceChanged(_workspace, uri);
        var coordinator = _coordinator();
        if (coordinator is not null)
            await coordinator.OnDocumentClosedAsync(uri).ConfigureAwait(false);
        _server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
        {
            Uri = request.TextDocument.Uri,
            Diagnostics = new Container<LspDiagnostic>(),
        });
        PublishOthers(uri);
        return Unit.Value;
    }

    public override Task<Unit> Handle(DidSaveTextDocumentParams request, CancellationToken token)
    {
        _workspace.MarkDocumentSaved(request.TextDocument.Uri.ToString());
        return Unit.Task;
    }

    private void PublishDiagnostics(string uri)
    {
        TrulicLanguageServer.PublishMergedDiagnostics(
            _server, _workspace, _coordinator(), uri, _capabilities.CodeLensRefreshSupported);
        PublishOthers(uri);
    }

    // An edit can change another file's findings, such as a reference that no longer analyzes clean.
    private void PublishOthers(string uri) =>
        TrulicLanguageServer.PublishChangedDiagnostics(
            _server, _workspace, _coordinator(), except: uri, _capabilities.CodeLensRefreshSupported);
}
