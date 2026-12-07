namespace Trulic.Compiler.Syntax;

public enum TriviaKind
{
    LineComment,

    BlockComment,

    BlankLine,
}

public sealed record TriviaToken(
    TriviaKind Kind,
    string Value,
    int Line,
    int Column,
    int NextTokenIndex);
