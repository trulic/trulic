using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Syntax;

public record LexResult(
    IReadOnlyList<Token> Tokens,
    IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyList<TriviaToken> Trivia);
