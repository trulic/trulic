using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Trulic.Lsp.Tests;

/// <summary>Reads the text edits of a code action, which the server sends as versioned document edits.</summary>
internal static class WorkspaceEditReading
{
    /// <summary>The edits of each document of <paramref name="edit"/>. Each document's edits come as one
    /// <see cref="TextDocumentEdit"/> that names its version, never as unversioned changes.</summary>
    public static Dictionary<DocumentUri, IEnumerable<TextEdit>> DocumentEdits(this WorkspaceEdit edit)
    {
        Assert.Null(edit.Changes);
        Assert.NotNull(edit.DocumentChanges);
        return edit.DocumentChanges
            .Select(change => Assert.IsType<TextDocumentEdit>(change.TextDocumentEdit))
            .ToDictionary(document => document.TextDocument.Uri, document => (IEnumerable<TextEdit>)document.Edits.ToList());
    }

    /// <summary>The version each document's edits name.</summary>
    public static Dictionary<DocumentUri, int?> DocumentVersions(this WorkspaceEdit edit) =>
        edit.DocumentChanges!
            .Select(change => change.TextDocumentEdit!)
            .ToDictionary(document => document.TextDocument.Uri, document => document.TextDocument.Version);
}
