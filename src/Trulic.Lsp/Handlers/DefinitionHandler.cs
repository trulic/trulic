namespace Trulic.Lsp.Handlers;

using Trulic.Compiler.Hir;
using Trulic.Lsp.Refactoring;

public record DefinitionResult(string Uri, int Line, int Column);

public static class DefinitionResolver
{
    public static DefinitionResult? Resolve(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        if (workspace.Snapshot(uri) is not { } snapshot)
            return null;

        var result = SymbolFinder.FindSymbolAtPosition(snapshot, line, column);
        if (result is null)
            return ResolveLocalParameter(snapshot, line, column)
                ?? ResolveViaSymbolGraph(workspace, uri, line, column);

        // Built-in types have no meaningful source location
        if (result.Symbol.IsBuiltIn || result.Symbol.Syntax is not { } decl)
            return null;

        // Find which URI contains this symbol's declaration
        var declUri = FindDeclarationUri(workspace, result.Symbol);

        return new DefinitionResult(
            declUri ?? uri,
            decl.Location.Line,
            decl.Location.Column);
    }

    private static DefinitionResult? ResolveLocalParameter(DocumentSnapshot snapshot, int line, int column)
    {
        if (snapshot.Hir is not { } hir)
            return null;
        var token = SymbolFinder.FindTokenAtPosition(snapshot.Tokens, line, column);
        if (token is not { Kind: TokenKind.Identifier })
            return null;

        // Match a bound parameter reference (or path headed by a parameter) in an enclosing function without rebuilding SymbolGraph.
        foreach (var decl in hir.DeclarationsOf<BoundFunctionDecl>())
        {
            if (decl.End is { } end && (line < decl.Location.Line || line > end.Line))
                continue;
            BoundParameter? match = null;
            foreach (var p in decl.Parameters)
            {
                if (string.Equals(p.Name, token.Value, StringComparison.Ordinal))
                {
                    match = p;
                    break;
                }
            }
            if (match is null)
                continue;

            var nameLoc = match.Syntax.ChildToken(TokenKind.Identifier)?.Location ?? match.Location;
            if (nameLoc.Line == token.Line && nameLoc.Column == token.Column)
                return new DefinitionResult(snapshot.Uri, nameLoc.Line, nameLoc.Column);

            foreach (var node in HirWalk.DescendantsAndSelf(decl))
            {
                if (node.Location.Line != token.Line || node.Location.Column != token.Column)
                    continue;
                if (node is BoundParameterReference paramRef && string.Equals(paramRef.Name, token.Value, StringComparison.Ordinal))
                    return new DefinitionResult(snapshot.Uri, nameLoc.Line, nameLoc.Column);
                if (node is BoundPath { Head: BoundParameterSymbol head } && string.Equals(head.Name, token.Value, StringComparison.Ordinal))
                    return new DefinitionResult(snapshot.Uri, nameLoc.Line, nameLoc.Column);
            }
        }
        return null;
    }

    private static DefinitionResult? ResolveViaSymbolGraph(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        var graph = workspace.GetSymbolGraph();
        var key = graph.FindSymbolAt(uri, line, column);
        if (key is null || graph.GetDefinition(key) is not { } definition)
            return null;
        if (key.Kind is not (SymbolKind.Module or SymbolKind.Variant or SymbolKind.Field or SymbolKind.Decision)
            && definition.BoundDeclaration is not BoundParameter)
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
