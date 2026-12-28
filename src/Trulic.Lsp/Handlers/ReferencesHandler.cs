using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Handlers;

public sealed record ReferenceLocation(string Uri, int Line, int Column, int Length, UsageKind Usage);

public sealed record TrulicReferencesResult(
    string Name,
    SymbolKind Kind,
    string Module,
    string Container,
    ReferenceLocation? Definition,
    IReadOnlyList<ReferenceLocation> References);

public static class ReferencesResolver
{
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
            key.FullName, key.Kind, key.DefiningModule, key.Container, definition, references);
    }
}
