using System.Diagnostics.CodeAnalysis;
using System.Text;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Trulic.Lsp.Handlers;

/// <summary>One signature: its label, the offsets of each parameter in the label, and the parameter the argument at
/// the cursor fills.</summary>
internal sealed record SignatureHelpResult(
    string Label, IReadOnlyList<(int Start, int End)> Parameters, int? ActiveParameter, string? Documentation);

internal static class SignatureHelpProvider
{
    /// <summary>The signature of the call or the verify row at the cursor, read from the client's latest text; null
    /// outside one. A row and an <c>it(…)</c> call list the capabilities the subject declares after its
    /// parameters, because only they can state one.</summary>
    public static SignatureHelpResult? GetSignatureHelp(
        TrulicWorkspace workspace, string uri, int line, int column, CancellationToken token) =>
        EditorDraft.Read(workspace, uri, line, column,
            draft => Signature(draft, new SourceLocation(line, column)), writtenFirst: true, token);

    private static SignatureHelpResult? Signature(EditorDraft? draft, SourceLocation cursor)
    {
        if (draft is null || ActiveCall.At(draft.Snapshot, draft.Hole ?? cursor) is not { } call)
            return null;
        var label = new StringBuilder(call.Name).Append('(');
        var offsets = new List<(int, int)>();
        foreach (var parameter in call.Parameters)
        {
            if (offsets.Count > 0)
                label.Append(", ");
            var start = label.Length;
            label.Append(parameter.Name).Append(": ").Append(parameter.Type);
            offsets.Add((start, label.Length));
        }
        label.Append("): ").Append(call.ReturnType);
        return new SignatureHelpResult(label.ToString(), offsets, call.Active, call.Doc);
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; SignatureHelpProvider is tested directly.")]
internal sealed class TrulicSignatureHelpHandler : SignatureHelpHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicSignatureHelpHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override SignatureHelpRegistrationOptions CreateRegistrationOptions(
        SignatureHelpCapability capability, ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            TriggerCharacters = new Container<string>("(", ","),
            RetriggerCharacters = new Container<string>(":"),
        };

    public override Task<SignatureHelp?> Handle(SignatureHelpParams request, CancellationToken cancellationToken)
    {
        var (line, column) = LspPositionConverter.ToTrulic((int)request.Position.Line, (int)request.Position.Character);
        if (SignatureHelpProvider.GetSignatureHelp(
                _workspace, request.TextDocument.Uri.ToString(), line, column, cancellationToken) is not { } help)
            return Task.FromResult<SignatureHelp?>(null);
        return Task.FromResult<SignatureHelp?>(new SignatureHelp
        {
            Signatures = new Container<SignatureInformation>(new SignatureInformation
            {
                Label = help.Label,
                Documentation = help.Documentation is { } doc ? new StringOrMarkupContent(doc) : null,
                Parameters = new Container<ParameterInformation>(help.Parameters.Select(range => new ParameterInformation
                {
                    Label = new ParameterInformationLabel((range.Start, range.End)),
                })),
                ActiveParameter = help.ActiveParameter ?? help.Parameters.Count,
            }),
            ActiveSignature = 0,
            // An index past the last parameter marks none, where an omitted one would mark the first.
            ActiveParameter = help.ActiveParameter ?? help.Parameters.Count,
        });
    }
}
