using System.Diagnostics.CodeAnalysis;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Window;
using Trulic.Compiler.Formatting;

namespace Trulic.Lsp.Handlers;

/// <summary>Format Document: the canonical layout of the client's current text, with the settings of the project
/// that holds the document. It applies no fix of <c>trulic compile fix</c>.</summary>
internal sealed class TrulicDocumentFormattingHandler : DocumentFormattingHandlerBase
{
    private readonly TrulicWorkspace _workspace;
    private readonly ILanguageServerFacade? _server;

    public TrulicDocumentFormattingHandler(TrulicWorkspace workspace, ILanguageServerFacade? server = null)
    {
        _workspace = workspace;
        _server = server;
    }

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override DocumentFormattingRegistrationOptions CreateRegistrationOptions(
        DocumentFormattingCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic") };

    /// <summary>One edit that replaces the whole text, or no edit. The client's tab and space options do not apply: the
    /// editor and the CLI write the same layout.</summary>
    public override Task<TextEditContainer?> Handle(DocumentFormattingParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        // A module of a referenced project is formatted by its own project (ADR-0050).
        if (_workspace.Latest(uri) is not { } latest || _workspace.IsReadOnly(uri))
            return NoEdit;
        var result = Formatter.Format(latest.Content, _workspace.ConfigFor(uri)?.Formatting);
        if (result.Output is null)
        {
            // A parse error is already a diagnostic of the document; a comment that would move is not.
            if (result.Diagnostics.FirstOrDefault(d => d.Code == DiagnosticCodes.FormatterWouldDropComment) is { } refusal)
                _server?.Window.LogWarning($"Trulic did not format {uri}: {refusal.Code} {refusal.Message}");
            return NoEdit;
        }
        // The edit replaces the text it was planned on, so a change that arrived meanwhile makes it stale.
        if (result.Output == latest.Content || _workspace.Latest(uri) != latest)
            return NoEdit;
        return Task.FromResult<TextEditContainer?>(new TextEditContainer(new TextEdit
        {
            Range = TrulicRefactorCommandHandler.WholeDocumentRange(latest.Content),
            NewText = result.Output,
        }));
    }

    private static Task<TextEditContainer?> NoEdit => Task.FromResult<TextEditContainer?>(null);
}
