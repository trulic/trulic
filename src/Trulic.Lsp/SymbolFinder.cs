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
        foreach (var token in tokens)
        {
            if (token.Kind is TokenKind.Newline or TokenKind.Eof)
                continue;

            // Past the target line — stop early since tokens are ordered
            if (token.Line > line)
                break;

            if (token.Line != line)
                continue;

            // The hit region is the RAW SOURCE span, not the decoded Value's
            // length: Value strips the quotes and escapes from a string, `_`
            // from a numeric literal (#507), and composes an NFD identifier to
            // NFC (#579) — each of which makes Value.Length underrun the real
            // token, so a cursor on the token's last source character would
            // resolve to nothing. A multi-line token (a rationale body) runs to
            // the end of its start line.
            if (column < token.Column)
                continue;
            if (token.EndLine != token.Line || column < Math.Max(token.Column + 1, token.EndColumn))
                return token;
        }

        return null;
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

        // The subject keyword `it` (ADR-0012) resolves to the block's subject —
        // the enclosing function — so hover / go-to-definition / find-references
        // work on it and on every row-leading tuple that desugars to it.
        if (token.Kind == TokenKind.It)
            return ResolveSubject(workspace, uri, token);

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

    /// <summary>
    /// Resolves an <c>it</c> token to the subject of the verify / proof /
    /// conjecture block it sits in — the enclosing function — so tooling treats
    /// <c>it</c> as a reference to that function.
    /// </summary>
    private static SymbolFinderResult? ResolveSubject(TrulicWorkspace workspace, string uri, Token token)
    {
        var module = workspace.GetDocumentModule(uri);
        var symbolTable = workspace.GetSymbolTable(uri);
        if (module is null || symbolTable is null)
            return null;

        var subject = FindEnclosingSubjectFunction(module, token.Line, token.Column);
        if (subject is null)
            return null;

        var entry = symbolTable.ResolveFunction(subject.Name);
        return entry is null ? null : new SymbolFinderResult(entry, token);
    }

    /// <summary>The function whose verify / proof / conjecture block contains the
    /// given position — the subject an <c>it</c> there refers to.</summary>
    private static FunctionDecl? FindEnclosingSubjectFunction(ModuleDecl module, int line, int column)
    {
        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var blocks = fn.VerifyBlocks.Cast<AstNode>()
                .Concat(fn.ProofBlocks)
                .Concat(fn.ConjectureBlocks);
            foreach (var block in blocks)
                if (Contains(block, line, column))
                    return fn;
        }
        return null;
    }

    private static bool Contains(AstNode node, int line, int column)
    {
        var start = node.Location;
        var end = node.End;
        if (end is null)
            return false;
        var afterStart = line > start.Line || (line == start.Line && column >= start.Column);
        var beforeEnd = line < end.Line || (line == end.Line && column <= end.Column);
        return afterStart && beforeEnd;
    }
}
