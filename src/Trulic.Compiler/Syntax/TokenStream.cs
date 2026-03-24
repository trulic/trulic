using Pidgin;

namespace Trulic.Compiler.Syntax;

/// <summary>
/// Adapter that makes IReadOnlyList&lt;Token&gt; compatible with Pidgin's parsing infrastructure.
/// Pidgin can parse any IEnumerable&lt;TToken&gt;, so this simply provides convenience methods
/// for running parsers over token lists produced by the Lexer.
/// </summary>
public static class TokenStream
{
    /// <summary>
    /// Runs a Pidgin parser over a token list, returning the parsed result or throwing on failure.
    /// </summary>
    public static T Parse<T>(Parser<Token, T> parser, IReadOnlyList<Token> tokens)
    {
        var result = parser.Parse(tokens);
        if (result.Success)
            return result.Value;

        throw new ParseException(FormatError(result, tokens));
    }

    /// <summary>
    /// Tries to run a Pidgin parser over a token list, returning the Pidgin Result.
    /// </summary>
    public static Result<Token, T> TryParse<T>(Parser<Token, T> parser, IReadOnlyList<Token> tokens)
    {
        return parser.Parse(tokens);
    }

    private static string FormatError<T>(Result<Token, T> result, IReadOnlyList<Token> tokens)
    {
        var error = result.Error;
        return error != null
            ? $"Parse error: {error.Message}"
            : "Parse error at unknown location";
    }
}

/// <summary>
/// Exception thrown when parsing fails.
/// </summary>
public class ParseException : Exception
{
    public ParseException(string message) : base(message) { }
}
