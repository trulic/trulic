namespace Trulic.Lsp.Handlers;

using Trulic.Lsp.Refactoring;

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
            // The symbol table resolves only types and functions. Module names
            // (import paths and a module's own header) are indexed in the
            // workspace symbol graph instead — consult it so F12 jumps to module
            // declarations as getting-started.md promises (#507).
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

    /// <summary>
    /// Resolves symbols the symbol table doesn't carry — chiefly module names —
    /// against the workspace symbol graph, which indexes every module
    /// definition and its import references with exact spans.
    /// </summary>
    private static DefinitionResult? ResolveViaSymbolGraph(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        var graph = workspace.GetSymbolGraph();
        var key = graph.FindSymbolAt(uri, line, column);
        // A variant, an alias's own rejection among them (#751), and a field
        // (a payload field a fact's head or a source writes among them, Codex
        // 4399744373) are indexed in the graph with the span of their name.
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
