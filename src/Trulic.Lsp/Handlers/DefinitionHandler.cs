namespace Trulic.Lsp.Handlers;

using Trulic.Lsp.Refactoring;

public record DefinitionResult(string Uri, int Line, int Column);

public static class DefinitionResolver
{
    public static DefinitionResult? Resolve(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        var result = SymbolFinder.FindSymbolAtPosition(workspace, uri, line, column);
        if (result is null)
            return ResolveViaSymbolGraph(workspace, uri, line, column);

        var decl = result.Symbol.Declaration;

        // Built-in types have no meaningful source location
        if (decl is BuiltInMarker)
            return null;

        // Find which URI contains this symbol's declaration
        var declUri = FindDeclarationUri(workspace, result.Symbol);

        return new DefinitionResult(
            declUri ?? uri,
            decl.Location.Line,
            decl.Location.Column);
    }

    private static DefinitionResult? ResolveViaSymbolGraph(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        var graph = workspace.GetSymbolGraph();
        var key = graph.FindSymbolAt(uri, line, column);
        if (key is not { Kind: SymbolKind.Module or SymbolKind.Variant or SymbolKind.Field })
            return null;

        var definition = graph.GetDefinition(key);
        if (definition is null)
            return null;

        return new DefinitionResult(
            definition.NameSpan.Uri,
            definition.NameSpan.Line,
            definition.NameSpan.Column);
    }

    private static string? FindDeclarationUri(TrulicWorkspace workspace, SymbolEntry symbol)
    {
        // If the symbol came from a different module, find its URI
        return workspace.GetUriForModule(symbol.ModuleName);
    }
}
