namespace Trulic.Compiler.Syntax;

internal static class RowDraft
{
    /// <summary>The draft an author completes from <paramref name="row"/>: its inputs and the blank in place of the
    /// expected side. A validated row states what the code does, so an author-facing draft keeps only its inputs.
    /// Null when the row does not start with its inputs in parentheses.</summary>
    internal static string? Of(string row)
    {
        var depth = 0;
        foreach (var token in Lexer.Tokenize(row).Tokens)
        {
            if (depth == 0 && token.Kind != TokenKind.LParen)
                return null;
            if (token.Kind is TokenKind.LParen or TokenKind.LBracket or TokenKind.LBrace)
                depth++;
            else if (token.Kind is TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace && --depth == 0)
                return token.Line == 1 ? $"{row[..token.Column]} == {TrulicIdentifier.RowBlank}" : null;
        }
        return null;
    }
}
