using Pidgin;

namespace Trulic.Compiler.Syntax;

/// <summary>
/// Adapter that makes IReadOnlyList&lt;Token&gt; compatible with Pidgin's parsing infrastructure.
/// Provides convenience methods for running parsers over token lists produced by the Lexer.
/// </summary>
public static class TokenParser
{
    /// <summary>
    /// Runs a Pidgin parser over a token list, returning the parsed result or throwing on failure.
    /// </summary>
    public static T Parse<T>(Parser<Token, T> parser, IReadOnlyList<Token> tokens)
    {
        var result = parser.ParseReadOnlyList(tokens);
        if (result.Success)
            return result.Value;

        var message = FormatError(result, tokens, out var line, out var column);
        throw new ParseException(message, line, column);
    }

    /// <summary>
    /// Tries to run a Pidgin parser over a token list, returning the Pidgin Result.
    /// </summary>
    public static Result<Token, T> TryParse<T>(Parser<Token, T> parser, IReadOnlyList<Token> tokens)
    {
        return parser.ParseReadOnlyList(tokens);
    }

    private static string FormatError<T>(Result<Token, T> result, IReadOnlyList<Token> tokens,
        out int line, out int column)
    {
        line = 0;
        column = 0;
        var error = result.Error;
        if (error is not null)
        {
            var errorPos = error.ErrorPos;
            var tokenIndex = errorPos.Col - 1; // Pidgin SourcePos is 1-based
            var contextToken = tokenIndex >= 0 && tokenIndex < tokens.Count ? tokens[tokenIndex] : null;
            if (contextToken is not null)
            {
                line = contextToken.Line;
                column = contextToken.Column;
                return $"Parse error: near '{contextToken.Value}' ({contextToken.Kind}) at line {contextToken.Line}:{contextToken.Column}";
            }
        }
        return "Parse error at unknown location";
    }
}

/// <summary>
/// Exception thrown when parsing fails.
/// </summary>
public class ParseException : Exception
{
    public int Line { get; }
    public int Column { get; }

    public ParseException(string message, int line = 0, int column = 0) : base(message)
    {
        Line = line;
        Column = column;
    }
}
