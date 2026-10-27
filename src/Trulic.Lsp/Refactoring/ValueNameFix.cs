using Trulic.Compiler.Analysis;

namespace Trulic.Lsp.Refactoring;

/// <summary>
/// The quick fix for a PascalCase value name (TRULIC2165, #1241, D16): the
/// rename the diagnostic names, applied through <see cref="RenameEngine"/>,
/// so the editor's fix touches what a rename of that local touches and
/// refuses what it refuses (a name already in scope). The spelling is
/// <see cref="ValueNameCase.Suggest"/>'s, the one <c>trulic compile fix</c>
/// writes.
/// </summary>
public static class ValueNameFix
{
    /// <summary>The rename's title and edits for the value name at the
    /// 1-based position, or null when no rename applies there.</summary>
    public static (string Title, RenameOutcome Outcome)? At(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        var graph = workspace.GetSymbolGraph();
        if (graph.FindOccurrenceAt(uri, line, column) is not { Key.Kind: SymbolKind.Local } occurrence
            || ValueNameCase.Suggest(occurrence.Key.Name) is not { } suggestion)
            return null;
        var outcome = RenameEngine.Rename(workspace, uri, line, column, suggestion);
        return outcome.Edits is { Count: > 0 }
            ? ($"Rename '{occurrence.Key.Name}' to '{suggestion}'", outcome)
            : null;
    }
}
