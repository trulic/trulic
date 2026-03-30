using System.Collections.Concurrent;
using System.IO;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Server.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Window;
using OmniSharp.Extensions.LanguageServer.Server;
using Trulic.Lsp.Handlers;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;

namespace Trulic.Lsp;

/// <summary>
/// Bootstraps the Trulic LSP server with all handlers and capabilities.
/// </summary>
public static class TrulicLanguageServer
{
    public static async Task StartAsync(Stream input, Stream output)
    {
        var workspace = new TrulicWorkspace();

        var server = await LanguageServer.From(options =>
        {
            options
                .WithInput(input)
                .WithOutput(output)
                .WithServices(services =>
                {
                    services.AddSingleton(workspace);
                })
                .OnInitialize((server, request, token) =>
                {
                    server.Window.LogInfo("Trulic Language Server initialized");
                    return Task.CompletedTask;
                })
                .WithHandler<TextDocumentSyncHandler>()
                .WithHandler<TrulicDefinitionHandler>()
                .WithHandler<TrulicHoverHandler>()
                .WithHandler<TrulicDocumentSymbolHandler>()
                .WithHandler<TrulicCompletionHandler>()
                .WithHandler<TrulicSemanticTokensHandler>();
        }).ConfigureAwait(false);

        await server.WaitForExit.ConfigureAwait(false);
    }
}

// -----------------------------------------------------------------------
// LSP handler wrappers that delegate to the pure logic classes
// -----------------------------------------------------------------------

internal sealed class TextDocumentSyncHandler : TextDocumentSyncHandlerBase
{
    private const int DebounceDelayMs = 150;

    private readonly TrulicWorkspace _workspace;
    private readonly ILanguageServerFacade _server;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pendingUpdates = new();

    public TextDocumentSyncHandler(TrulicWorkspace workspace, ILanguageServerFacade server)
    {
        _workspace = workspace;
        _server = server;
    }

    public override TextDocumentAttributes GetTextDocumentAttributes(DocumentUri uri) =>
        new(uri, "trulic");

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
        _workspace.OpenDocument(uri, request.TextDocument.Text);
        PublishDiagnostics(uri);
        return Unit.Task;
    }

    public override Task<Unit> Handle(DidChangeTextDocumentParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var changes = request.ContentChanges.ToList();
        if (changes.Count == 0)
            return Unit.Task;
        var text = changes[^1].Text;

        // Cancel any pending debounced update for this URI
        if (_pendingUpdates.TryRemove(uri, out var existing))
        {
            _ = existing.CancelAsync();
            existing.Dispose();
        }

        var cts = new CancellationTokenSource();
        _pendingUpdates[uri] = cts;

        _ = DebounceUpdateAsync(uri, text, cts.Token);

        return Unit.Task;
    }

    private async Task DebounceUpdateAsync(string uri, string text, CancellationToken token)
    {
        try
        {
            await Task.Delay(DebounceDelayMs, token).ConfigureAwait(false);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        _workspace.UpdateDocument(uri, text);
        PublishDiagnostics(uri);

        if (_pendingUpdates.TryRemove(uri, out var cts))
            cts.Dispose();
    }

    public override Task<Unit> Handle(DidCloseTextDocumentParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();

        // Cancel any pending update for this document
        if (_pendingUpdates.TryRemove(uri, out var pending))
        {
            _ = pending.CancelAsync();
            pending.Dispose();
        }

        _workspace.CloseDocument(uri);
        _server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
        {
            Uri = request.TextDocument.Uri,
            Diagnostics = new Container<LspDiagnostic>(),
        });
        return Unit.Task;
    }

    public override Task<Unit> Handle(DidSaveTextDocumentParams request, CancellationToken token) =>
        Unit.Task;

    private void PublishDiagnostics(string uri)
    {
        var trulicDiags = _workspace.GetDiagnostics(uri);
        var lspDiags = DiagnosticsPublisher.ConvertDiagnostics(trulicDiags);

        _server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
        {
            Uri = DocumentUri.From(uri),
            Diagnostics = new Container<LspDiagnostic>(lspDiags),
        });
    }
}

internal sealed class TrulicDefinitionHandler : DefinitionHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicDefinitionHandler(TrulicWorkspace workspace) => _workspace = workspace;

    protected override DefinitionRegistrationOptions CreateRegistrationOptions(
        DefinitionCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic") };

    public override Task<LocationOrLocationLinks?> Handle(
        DefinitionParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var line = (int)request.Position.Line + 1; // LSP 0-based → Trulic 1-based
        var col = (int)request.Position.Character + 1;

        var result = DefinitionResolver.Resolve(_workspace, uri, line, col);
        if (result is null)
            return Task.FromResult<LocationOrLocationLinks?>(new LocationOrLocationLinks());

        var location = new Location
        {
            Uri = DocumentUri.From(result.Uri),
            Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                new Position(result.Line - 1, result.Column - 1),
                new Position(result.Line - 1, result.Column - 1)),
        };

        return Task.FromResult<LocationOrLocationLinks?>(new LocationOrLocationLinks(location));
    }
}

internal sealed class TrulicHoverHandler : HoverHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicHoverHandler(TrulicWorkspace workspace) => _workspace = workspace;

    protected override HoverRegistrationOptions CreateRegistrationOptions(
        HoverCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic") };

    public override Task<Hover?> Handle(HoverParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var line = (int)request.Position.Line + 1;
        var col = (int)request.Position.Character + 1;

        var result = Handlers.HoverProvider.GetHover(_workspace, uri, line, col);
        if (result is null)
            return Task.FromResult<Hover?>(null);

        return Task.FromResult<Hover?>(new Hover
        {
            Contents = new MarkedStringsOrMarkupContent(
                new MarkupContent { Kind = MarkupKind.Markdown, Value = result.Markdown }),
        });
    }
}

internal sealed class TrulicDocumentSymbolHandler : DocumentSymbolHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicDocumentSymbolHandler(TrulicWorkspace workspace) => _workspace = workspace;

    protected override DocumentSymbolRegistrationOptions CreateRegistrationOptions(
        DocumentSymbolCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic") };

    public override Task<SymbolInformationOrDocumentSymbolContainer?> Handle(
        DocumentSymbolParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var module = _workspace.GetDocumentModule(uri);

        if (module is null)
            return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(new SymbolInformationOrDocumentSymbolContainer());

        var symbols = DocumentSymbolExtractor.Extract(module);

        return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(new SymbolInformationOrDocumentSymbolContainer(
            symbols.Select(s => new SymbolInformationOrDocumentSymbol(s))));
    }
}

internal sealed class TrulicCompletionHandler : CompletionHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicCompletionHandler(TrulicWorkspace workspace) => _workspace = workspace;

    protected override CompletionRegistrationOptions CreateRegistrationOptions(
        CompletionCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            TriggerCharacters = new Container<string>(":", "."),
        };

    public override Task<CompletionList> Handle(
        CompletionParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var line = (int)request.Position.Line + 1;
        var col = (int)request.Position.Character + 1;

        var items = Handlers.CompletionProvider.GetCompletions(_workspace, uri, line, col);

        var lspItems = items.Select(i => new OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItem
        {
            Label = i.Label,
            Kind = MapKind(i.Kind),
            Detail = i.Detail,
        }).ToList();

        return Task.FromResult(new CompletionList(lspItems));
    }

    public override Task<OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItem> Handle(
        OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItem request, CancellationToken cancellationToken) =>
        Task.FromResult(request);

    private static OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind MapKind(
        Handlers.CompletionItemKind kind) => kind switch
    {
        Handlers.CompletionItemKind.Keyword => OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.Keyword,
        Handlers.CompletionItemKind.Type => OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.Class,
        Handlers.CompletionItemKind.Function => OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.Function,
        Handlers.CompletionItemKind.Field => OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.Field,
        Handlers.CompletionItemKind.Variable => OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.Variable,
        Handlers.CompletionItemKind.EnumMember => OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.EnumMember,
        _ => OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.Text,
    };
}

internal sealed class TrulicSemanticTokensHandler : SemanticTokensHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicSemanticTokensHandler(TrulicWorkspace workspace) => _workspace = workspace;

    protected override SemanticTokensRegistrationOptions CreateRegistrationOptions(
        SemanticTokensCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            Full = new SemanticTokensCapabilityRequestFull { Delta = false },
            Legend = new SemanticTokensLegend
            {
                TokenTypes = new Container<SemanticTokenType>(
                    TrulicSemanticTokenTypes.Legend.Select(t => new SemanticTokenType(t))),
                TokenModifiers = new Container<SemanticTokenModifier>(),
            },
        };

    protected override Task Tokenize(
        SemanticTokensBuilder builder,
        ITextDocumentIdentifierParams identifier,
        CancellationToken cancellationToken)
    {
        var uri = identifier.TextDocument.Uri.ToString();
        var tokens = _workspace.GetTokens(uri);
        var symbolTable = _workspace.GetSymbolTable(uri);
        var module = _workspace.GetDocumentModule(uri);
        var encoded = SemanticTokensEncoder.Encode(tokens, symbolTable, module);

        // Push raw encoded data into the builder
        for (var i = 0; i + 4 < encoded.Count; i += 5)
        {
            builder.Push(
                encoded[i],     // deltaLine
                encoded[i + 1], // deltaStartChar
                encoded[i + 2], // length
                encoded[i + 3], // tokenType
                encoded[i + 4]  // tokenModifiers
            );
        }

        return Task.CompletedTask;
    }

    protected override Task<SemanticTokensDocument> GetSemanticTokensDocument(
        ITextDocumentIdentifierParams @params, CancellationToken cancellationToken) =>
        Task.FromResult(new SemanticTokensDocument(
            new SemanticTokensLegend
            {
                TokenTypes = new Container<SemanticTokenType>(
                    TrulicSemanticTokenTypes.Legend.Select(t => new SemanticTokenType(t))),
                TokenModifiers = new Container<SemanticTokenModifier>(),
            }));
}
