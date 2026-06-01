using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Handlers;

/// <summary>One reference result: an exact source span plus how the symbol is used there.</summary>
public sealed record ReferenceLocation(string Uri, int Line, int Column, int Length, UsageKind Usage);

/// <summary>
/// Result of the custom <c>trulic/references</c> request: the resolved symbol's
/// identity, its definition (null for informational symbols like fulfills IDs),
/// and every reference with its usage kind.
/// </summary>
public sealed record TrulicReferencesResult(
    string Name,
    SymbolKind Kind,
    string Module,
    string Container,
    ReferenceLocation? Definition,
    IReadOnlyList<ReferenceLocation> References);

/// <summary>
/// Pure logic for textDocument/references and the custom trulic/references
/// request. Both query the workspace symbol graph.
/// </summary>
public static class ReferencesResolver
{
    /// <summary>
    /// Flat reference list for standard textDocument/references.
    /// All positions are 1-based (Trulic convention).
    /// </summary>
    public static IReadOnlyList<ReferenceLocation> Resolve(
        TrulicWorkspace workspace, string uri, int line, int column, bool includeDeclaration)
    {
        var graph = workspace.GetSymbolGraph();
        var key = graph.FindSymbolAt(uri, line, column);
        if (key is null)
            return [];

        var results = new List<ReferenceLocation>();

        if (includeDeclaration && graph.GetDefinition(key) is { } definition)
        {
            results.Add(new ReferenceLocation(
                definition.NameSpan.Uri, definition.NameSpan.Line, definition.NameSpan.Column,
                definition.NameSpan.Length, UsageKind.Definition));
        }

        foreach (var reference in graph.GetReferences(key))
        {
            results.Add(new ReferenceLocation(
                reference.Span.Uri, reference.Span.Line, reference.Span.Column,
                reference.Span.Length, reference.Usage));
        }

        return results;
    }

    /// <summary>
    /// Kind-grouped references for the custom trulic/references request,
    /// or null when the position is not on a symbol.
    /// </summary>
    public static TrulicReferencesResult? ResolveWithKinds(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        var graph = workspace.GetSymbolGraph();
        var key = graph.FindSymbolAt(uri, line, column);
        if (key is null)
            return null;

        ReferenceLocation? definition = null;
        if (graph.GetDefinition(key) is { } def)
        {
            definition = new ReferenceLocation(
                def.NameSpan.Uri, def.NameSpan.Line, def.NameSpan.Column,
                def.NameSpan.Length, UsageKind.Definition);
        }

        var references = graph.GetReferences(key)
            .Select(r => new ReferenceLocation(
                r.Span.Uri, r.Span.Line, r.Span.Column, r.Span.Length, r.Usage))
            .ToList();

        return new TrulicReferencesResult(
            key.Name, key.Kind, key.Module, key.Container, definition, references);
    }
}
