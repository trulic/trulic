using System.Diagnostics.CodeAnalysis;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Window;

namespace Trulic.Lsp;

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; RenameEngine is tested directly.")]
internal sealed class TrulicRenameHandler : RenameHandlerBase
{
    private readonly TrulicWorkspace _workspace;
    private readonly LspCapabilityState _capabilities;
    private readonly ILanguageServerFacade _server;

    public TrulicRenameHandler(
        TrulicWorkspace workspace, LspCapabilityState capabilities, ILanguageServerFacade server)
    {
        _workspace = workspace;
        _capabilities = capabilities;
        _server = server;
    }

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override RenameRegistrationOptions CreateRegistrationOptions(
        RenameCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            PrepareProvider = true,
        };

    public override Task<WorkspaceEdit?> Handle(RenameParams request, CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri.ToString();
        var (line, col) = LspPositionConverter.ToTrulic((int)request.Position.Line, (int)request.Position.Character);

        var outcome = Refactoring.RenameEngine.Rename(_workspace, uri, line, col, request.NewName);

        if (outcome.Refusal is { } refusal)
            throw new InvalidOperationException($"[{refusal.Code}] {refusal.Message}");

        if (outcome.Edits is null || outcome.Edits.Count == 0)
            return Task.FromResult<WorkspaceEdit?>(new WorkspaceEdit());

        var documentChanges = outcome.Edits
            .GroupBy(e => e.Uri)
            .Select(group =>
            {
                var edits = group.Select(e =>
                {
                    var (startLine, startChar) = LspPositionConverter.ToLsp(e.Line, e.Column);
                    return new TextEdit
                    {
                        Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                            new Position(startLine, startChar),
                            new Position(startLine, startChar + e.Length)),
                        NewText = e.NewText,
                    };
                }).ToList();

                return new WorkspaceEditDocumentChange(new TextDocumentEdit
                {
                    TextDocument = new OptionalVersionedTextDocumentIdentifier
                    {
                        Uri = DocumentUri.From(group.Key),
                        Version = outcome.DocumentVersions.TryGetValue(group.Key, out var version) ? version : null,
                    },
                    Edits = new TextEditContainer(edits),
                });
            })
            .ToList();

        if (outcome.FileRenames.Count > 0)
        {
            if (_capabilities.FileRenameSupported)
            {
                foreach (var fileRename in outcome.FileRenames)
                {
                    documentChanges.Add(new WorkspaceEditDocumentChange(new RenameFile
                    {
                        OldUri = DocumentUri.From(fileRename.OldUri),
                        NewUri = DocumentUri.From(fileRename.NewUri),
                    }));
                }
            }
            else
            {
                _server.Window.LogWarning(
                    $"[{Trulic.Compiler.Diagnostics.DiagnosticCodes.RefactorRequiresFileOperations}] " +
                    "File not renamed: the client does not support workspace file operations. " +
                    $"Rename the file manually to match the new module name: {outcome.FileRenames[0].NewUri}");
            }
        }

        Refactoring.RenameManifestWriter.Append(_workspace.RootPath, outcome);

        return Task.FromResult<WorkspaceEdit?>(new WorkspaceEdit
        {
            DocumentChanges = new Container<WorkspaceEditDocumentChange>(documentChanges),
        });
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; RenameEngine is tested directly.")]
internal sealed class TrulicPrepareRenameHandler : PrepareRenameHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicPrepareRenameHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override RenameRegistrationOptions CreateRegistrationOptions(
        RenameCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            PrepareProvider = true,
        };

    public override Task<RangeOrPlaceholderRange?> Handle(
        PrepareRenameParams request, CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri.ToString();
        var (line, col) = LspPositionConverter.ToTrulic((int)request.Position.Line, (int)request.Position.Character);

        var outcome = Refactoring.RenameEngine.PrepareRename(_workspace, uri, line, col);

        if (outcome.Refusal is { } refusal)
            throw new InvalidOperationException($"[{refusal.Code}] {refusal.Message}");

        if (outcome.Range is null)
            return Task.FromResult<RangeOrPlaceholderRange?>(null);

        var (startLine, startChar) = LspPositionConverter.ToLsp(outcome.Range.Line, outcome.Range.Column);
        return Task.FromResult<RangeOrPlaceholderRange?>(new RangeOrPlaceholderRange(
            new PlaceholderRange
            {
                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                    new Position(startLine, startChar),
                    new Position(startLine, startChar + outcome.Range.Length)),
                Placeholder = outcome.Range.Placeholder,
            }));
    }
}
