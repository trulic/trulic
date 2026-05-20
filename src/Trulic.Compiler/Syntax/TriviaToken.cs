namespace Trulic.Compiler.Syntax;

/// <summary>
/// Categories of side-channel trivia the lexer records for the formatter.
/// </summary>
public enum TriviaKind
{
    /// <summary>A <c>//</c> line comment.</summary>
    LineComment,

    /// <summary>A <c>/* ... */</c> block comment.</summary>
    BlockComment,

    /// <summary>
    /// A run of two or more consecutive newlines, collapsed to a single
    /// entry. Single newlines are not trivia — they stay implicit in the
    /// parser-facing <see cref="TokenKind.Newline"/> stream.
    /// </summary>
    BlankLine,
}

/// <summary>
/// A piece of formatter-only trivia — a comment or a blank line — that the
/// lexer keeps out of the parser-facing <see cref="Token"/> stream. Trivia
/// travels in <see cref="LexResult.Trivia"/>, a side channel the parser never
/// reads; the upcoming <c>compile format</c> command consumes it to re-attach
/// comments positionally. Doc comments (<c>///</c>) are <em>not</em> trivia —
/// they remain real <see cref="TokenKind.DocComment"/> tokens.
/// </summary>
/// <param name="Kind">Which category of trivia this is.</param>
/// <param name="Value">
/// For comments, the text between the delimiters, verbatim — no <c>//</c> or
/// <c>/* */</c>, and no trimming. Empty for <see cref="TriviaKind.BlankLine"/>.
/// </param>
/// <param name="Line">1-based source line where the trivia starts.</param>
/// <param name="Column">1-based source column where the trivia starts.</param>
/// <param name="NextTokenIndex">
/// Index into <see cref="LexResult.Tokens"/> of the first token lexed after
/// this trivia. The formatter uses it to anchor the trivia positionally and
/// classify it as leading, trailing, or standalone. The referenced token may
/// be a <see cref="TokenKind.Newline"/> or <see cref="TokenKind.Eof"/> token.
/// </param>
public sealed record TriviaToken(
    TriviaKind Kind,
    string Value,
    int Line,
    int Column,
    int NextTokenIndex);
