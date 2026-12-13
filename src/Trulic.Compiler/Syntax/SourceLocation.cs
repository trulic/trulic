namespace Trulic.Compiler.Syntax;

public record SourceLocation(int Line, int Column);

public readonly record struct NameSpan(SourceLocation Start, SourceLocation End);
