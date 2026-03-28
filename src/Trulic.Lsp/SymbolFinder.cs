namespace Trulic.Lsp;

/// <summary>Result of a symbol lookup at a cursor position.</summary>
public record SymbolFinderResult(SymbolEntry Symbol, Token Token);

/// <summary>
/// Resolves a cursor position to a symbol by finding the token at that position
/// and looking it up in the symbol table.
/// </summary>
public static class SymbolFinder
{
    /// <summary>
    /// Finds the token whose span contains the given 1-based line and column.
    /// </summary>
    public static Token? FindTokenAtPosition(IReadOnlyList<Token> tokens, int line, int column)
    {
        Token? best = null;

        foreach (var token in tokens)
        {
            if (token.Kind is TokenKind.Newline or TokenKind.Eof)
                continue;

            if (token.Line == line &&
                column >= token.Column &&
                column < token.Column + token.Value.Length)
            {
                best = token;
                break;
            }

            // Also match single-char tokens exactly
            if (token.Line == line && column == token.Column)
            {
                best = token;
                break;
            }
        }

        return best;
    }

    /// <summary>
    /// Finds the symbol at the given position in a document.
    /// Returns null for keywords, literals, or unresolvable positions.
    /// </summary>
    public static SymbolFinderResult? FindSymbolAtPosition(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        var tokens = workspace.GetTokens(uri);
        if (tokens.Count == 0)
            return null;

        var token = FindTokenAtPosition(tokens, line, column);
        if (token is null)
            return null;

        // Only resolve type identifiers and regular identifiers
        if (token.Kind is not (TokenKind.TypeIdentifier or TokenKind.Identifier))
            return null;

        var symbolTable = workspace.GetSymbolTable(uri);
        if (symbolTable is null)
            return null;

        // Try type resolution first, then function
        var entry = symbolTable.ResolveType(token.Value)
                    ?? symbolTable.ResolveFunction(token.Value);

        if (entry is null)
            return null;

        return new SymbolFinderResult(entry, token);
    }
}
