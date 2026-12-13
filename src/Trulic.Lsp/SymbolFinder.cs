using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp;

public record SymbolFinderResult(SymbolEntry Symbol, Token Token);

public static class SymbolFinder
{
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

            if (column < token.Column)
                continue;
            if (token.EndLine != token.Line || column < Math.Max(token.Column + 1, token.EndColumn))
                return token;
        }

        return null;
    }

    public static SymbolFinderResult? FindSymbolAtPosition(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        var tokens = workspace.GetTokens(uri);
        if (tokens.Count == 0)
            return null;

        var token = FindTokenAtPosition(tokens, line, column);
        if (token is null)
            return null;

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

    private static SymbolFinderResult? ResolveSubject(TrulicWorkspace workspace, string uri, Token token)
    {
        var module = workspace.GetDocumentSource(uri) is { } source ? ModuleSyntax.Of(source.Tree) : null;
        var symbolTable = workspace.GetSymbolTable(uri);
        if (module is null || symbolTable is null)
            return null;

        var subject = FindEnclosingSubjectFunction(module, token.Line, token.Column);
        if (subject?.Name is not { } name)
            return null;

        var entry = symbolTable.ResolveFunction(name);
        return entry is null ? null : new SymbolFinderResult(entry, token);
    }

    private static FunctionDeclarationSyntax? FindEnclosingSubjectFunction(ModuleSyntax module, int line, int column)
    {
        foreach (var fn in module.Declarations.OfType<FunctionDeclarationSyntax>())
        {
            var blocks = fn.VerifyBlocks.Cast<SyntaxView>()
                .Concat(fn.ForallBlocks);
            foreach (var block in blocks)
                if (Contains(block, line, column))
                    return fn;
        }
        return null;
    }

    private static bool Contains(SyntaxView node, int line, int column)
    {
        var start = node.Location;
        var end = node.End;
        var afterStart = line > start.Line || (line == start.Line && column >= start.Column);
        var beforeEnd = line < end.Line || (line == end.Line && column <= end.Column);
        return afterStart && beforeEnd;
    }
}
