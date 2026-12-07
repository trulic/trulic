using Trulic.Compiler.Analysis;

namespace Trulic.Lsp.Refactoring;

public static class ValueNameFix
{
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
