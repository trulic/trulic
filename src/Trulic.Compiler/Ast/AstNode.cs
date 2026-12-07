namespace Trulic.Compiler.Ast;

public record SourceLocation(int Line, int Column);

public readonly record struct NameSpan(SourceLocation Start, SourceLocation End);

public abstract record AstNode(SourceLocation Location)
{
    internal SourceLocation? WrittenLocation { get; init; }

    public SourceLocation? End { get; init; }
}

public record DocComment(string Text, SourceLocation Location) : AstNode(Location);
