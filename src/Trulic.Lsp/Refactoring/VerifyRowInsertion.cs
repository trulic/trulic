using Trulic.Compiler.Formatting;

namespace Trulic.Lsp.Refactoring;

internal static class VerifyRowInsertion
{
    internal sealed record Edit(int StartLine, int StartCharacter, int EndLine, int EndCharacter, string Text);

    public static Edit? For(string source, IReadOnlyList<Token> tokens, FunctionDecl function, string row)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(row);
        var newline = Formatter.DetectNewline(source);
        var lines = source.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        string LineAt(int line) => line >= 1 && line <= lines.Count ? lines[line - 1] : "";
        var functionIndent = Indentation(LineAt(function.Location.Line));

        if (function.VerifyBlocks.Count > 0)
        {
            var block = function.VerifyBlocks[^1];
            if (ClosingBrace(tokens, block.Location) is not { } close) return null;
            var blockIndent = Indentation(LineAt(block.Location.Line));
            var rowIndent = block.Assertions.Count > 0 && block.Assertions[^1].Location.Line != block.Location.Line
                ? Indentation(LineAt(block.Assertions[^1].Location.Line))
                : blockIndent + Unit(blockIndent, functionIndent);
            if (Indentation(LineAt(close.Line)).Length == close.Column - 1)
                return new Edit(close.Line - 1, 0, close.Line - 1, 0, $"{rowIndent}{row}{newline}");
            // `}` shares its line with the block's rows: break before it.
            return Before(LineAt(close.Line), close, $"{newline}{rowIndent}{row}{newline}{blockIndent}");
        }

        if (function.Body is null) return null;
        var open = tokens.FirstOrDefault(t => t.Kind == TokenKind.LBrace
            && t.Line == function.Body.Location.Line && t.Column == function.Body.Location.Column);
        if (open is null) return null;
        var clauseIndent = function.Checks.Count > 0
            ? Indentation(LineAt(function.Checks[0].Location.Line))
            : functionIndent + "  ";
        var unit = Unit(clauseIndent, functionIndent);
        var verify = $"{clauseIndent}verify \"boundary\" {{{newline}{clauseIndent}{unit}{row}{newline}{clauseIndent}}}{newline}";
        if (Indentation(LineAt(open.Line)).Length == open.Column - 1)
            return new Edit(open.Line - 1, 0, open.Line - 1, 0, verify);
        // `{` ends the header line: the block goes between them.
        return Before(LineAt(open.Line), open, newline + verify + functionIndent);
    }

    private static Edit Before(string line, Token brace, string text)
    {
        var end = brace.Column - 1;
        var start = end;
        while (start > 0 && line[start - 1] is ' ' or '\t') start--;
        return new Edit(brace.Line - 1, start, brace.Line - 1, end, text);
    }

    private static string Unit(string inner, string outer) =>
        inner.Length > outer.Length && inner.StartsWith(outer, StringComparison.Ordinal)
            ? inner[outer.Length..]
            : "  ";

    private static string Indentation(string line) => line[..(line.Length - line.TrimStart(' ', '\t').Length)];

    private static Token? ClosingBrace(IReadOnlyList<Token> tokens, SourceLocation keyword)
    {
        var depth = 0;
        var started = false;
        foreach (var token in tokens)
        {
            if (!started)
            {
                if (token.Line < keyword.Line || (token.Line == keyword.Line && token.Column < keyword.Column)) continue;
                if (token.Kind != TokenKind.LBrace) continue;
                started = true;
            }
            if (token.Kind == TokenKind.LBrace) depth++;
            else if (token.Kind == TokenKind.RBrace && --depth == 0) return token;
        }
        return null;
    }
}
