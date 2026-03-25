using Superpower;
using Superpower.Model;

namespace Trulic.Compiler.Syntax;

/// <summary>
/// Thread-local context that stores the original Trulic tokens during parsing.
/// Allows custom combinators to return the Lexer's processed Token objects
/// (with quotes stripped, escapes resolved) instead of Superpower's raw TextSpan values.
/// </summary>
internal static class ParseContext
{
    [ThreadStatic]
    private static IReadOnlyList<Token>? _tokens;

    [ThreadStatic]
    private static int _tokenCount;

    internal static void Set(IReadOnlyList<Token> tokens)
    {
        _tokens = tokens;
        _tokenCount = tokens.Count;
    }

    /// <summary>
    /// Looks up the original Trulic Token by peeking at the Superpower token list.
    /// Uses the span's absolute position which we encode as the token index during construction.
    /// </summary>
    internal static Token GetOriginalBySpan(Token<TokenKind> supToken)
    {
        if (_tokens == null)
        {
            throw new InvalidOperationException(
                "ParseContext is not initialized. Call ParseContext.Set(...) before parsing.");
        }

        var index = supToken.Span.Position.Absolute;
        if (index < 0 || index >= _tokenCount)
        {
            throw new InvalidOperationException(
                $"ParseContext token index mapping is invalid. Index {index} is outside the range [0, {_tokenCount}).");
        }

        return _tokens[index];
    }

    internal static void Clear()
    {
        _tokens = null;
        _tokenCount = 0;
    }
}

/// <summary>
/// Bridge between the hand-written Lexer and Superpower's TokenListParser infrastructure.
/// Converts IReadOnlyList&lt;Token&gt; to Superpower's TokenList&lt;TokenKind&gt; and provides
/// convenience methods for running parsers.
/// </summary>
public static class TokenParser
{
    /// <summary>
    /// Runs a Superpower parser over a token list, returning the parsed result or throwing on failure.
    /// </summary>
    public static T Parse<T>(TokenListParser<TokenKind, T> parser, IReadOnlyList<Token> tokens, string source = "")
    {
        try
        {
            ParseContext.Set(tokens);
            var tokenList = BuildTokenList(tokens);
            var result = parser(tokenList);
            if (result.HasValue)
                return result.Value;

            var message = FormatError(result, tokens);
            throw new ParseException(message.message, message.line, message.column);
        }
        finally
        {
            ParseContext.Clear();
        }
    }

    /// <summary>
    /// Tries to run a parser over a token list.
    /// Returns success/failure without throwing.
    /// </summary>
    public static (bool Success, T? Value, string? Error) TryParse<T>(
        TokenListParser<TokenKind, T> parser, IReadOnlyList<Token> tokens, string source = "")
    {
        try
        {
            ParseContext.Set(tokens);
            var tokenList = BuildTokenList(tokens);
            var result = parser(tokenList);
            if (result.HasValue)
                return (true, result.Value, null);

            var (message, _, _) = FormatError(result, tokens);
            return (false, default, message);
        }
        finally
        {
            ParseContext.Clear();
        }
    }

    // Cached source strings for small token counts to avoid repeated allocation
    private const int CachedSourceSize = 4096;
    private static readonly string CachedSource = new(' ', CachedSourceSize);

    /// <summary>
    /// Builds a Superpower TokenList where each token's TextSpan.Position.Absolute
    /// encodes the index into the original token list. This allows ParseContext to
    /// map back to the original Trulic Token regardless of source text availability.
    /// </summary>
    private static TokenList<TokenKind> BuildTokenList(IReadOnlyList<Token> tokens)
    {
        var count = tokens.Count;
        if (count == 0)
            return new TokenList<TokenKind>(Array.Empty<Token<TokenKind>>());

        // Reuse cached source string for common sizes to avoid allocation
        var source = count <= CachedSourceSize ? CachedSource : new string(' ', count);
        var fullSpan = new TextSpan(source);
        var supTokens = new Token<TokenKind>[count];

        for (int i = 0; i < count; i++)
        {
            // Each token gets a 1-char span at position i
            var tokenSpan = fullSpan.Skip(i).First(1);
            supTokens[i] = new Token<TokenKind>(tokens[i].Kind, tokenSpan);
        }

        return new TokenList<TokenKind>(supTokens);
    }

    private static (string message, int line, int column) FormatError<T>(
        TokenListParserResult<TokenKind, T> result, IReadOnlyList<Token> tokens)
    {
        var expectations = result.Expectations ?? Array.Empty<string>();
        var expectationText = expectations.Length > 0
            ? string.Join(" or ", expectations)
            : "valid token";

        // Try to get position from remainder
        var peek = result.Remainder.ConsumeToken();
        if (peek.HasValue)
        {
            var original = ParseContext.GetOriginalBySpan(peek.Value);
            return (
                $"Parse error: expected {expectationText} near '{original.Value}' ({original.Kind}) at line {original.Line}:{original.Column}",
                original.Line,
                original.Column
            );
        }

        // At end of input, use last token
        if (tokens.Count > 0)
        {
            var lastToken = tokens[tokens.Count - 1];
            return (
                $"Parse error: expected {expectationText} at end of input (line {lastToken.Line}:{lastToken.Column})",
                lastToken.Line,
                lastToken.Column
            );
        }

        return ("Parse error at unknown location", 0, 0);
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
