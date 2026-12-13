namespace Trulic.Compiler.Syntax.Tree;

public enum SyntaxTriviaKind
{
    /// <summary>A run of spaces and tabs.</summary>
    Whitespace,

    /// <summary>A line break the parser does not read: one after the first in a run of line breaks, or one
    /// inside a token's leading trivia.</summary>
    EndOfLine,

    /// <summary>A <c>// …</c> comment, up to but not including its line break.</summary>
    LineComment,

    /// <summary>A <c>/* … */</c> comment, or an unterminated one up to the end of the file.</summary>
    BlockComment,

    /// <summary>Characters the lexer reported and dropped, such as an unexpected character.</summary>
    SkippedText,
}

/// <summary>Text between two tokens. A token owns the trivia before it on its own line and earlier lines
/// (leading), and the trivia after it up to its line break (trailing). A block comment that starts in the
/// trailing trivia and spans lines trails whole, and the trivia after it leads the next token.</summary>
public sealed class SyntaxTrivia
{
    internal SyntaxTrivia(SyntaxTriviaKind kind, string text, int position)
    {
        Kind = kind;
        Text = text;
        Position = position;
    }

    public SyntaxTriviaKind Kind { get; }

    public string Text { get; }

    public int Position { get; }

    public SourceSpan Span => new(Position, Text.Length);

    public bool IsComment => Kind is SyntaxTriviaKind.LineComment or SyntaxTriviaKind.BlockComment;

    public override string ToString() => Text;
}

/// <summary>A range of source characters, <c>[Start, Start + Length)</c>.</summary>
public readonly record struct SourceSpan(int Start, int Length)
{
    public int End => Start + Length;

    public bool Contains(int position) => position >= Start && position < End;
}
