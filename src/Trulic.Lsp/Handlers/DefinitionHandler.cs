namespace Trulic.Lsp.Handlers;

/// <summary>Result of a go-to-definition request.</summary>
public record DefinitionResult(string Uri, int Line, int Column);

/// <summary>
/// Resolves go-to-definition by finding the symbol at a position
/// and returning its declaration location.
/// </summary>
public static class DefinitionResolver
{
    public static DefinitionResult? Resolve(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        var result = SymbolFinder.FindSymbolAtPosition(workspace, uri, line, column);
        if (result is null)
            return null;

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

    private static string? FindDeclarationUri(TrulicWorkspace workspace, SymbolEntry symbol)
    {
        // If the symbol came from a different module, find its URI
        return workspace.GetUriForModule(symbol.ModuleName);
    }
}
