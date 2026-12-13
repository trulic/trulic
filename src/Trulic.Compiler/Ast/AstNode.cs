using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Ast;

public abstract record AstNode(SourceLocation Location)
{
    internal SourceLocation? WrittenLocation { get; init; }

    public SourceLocation? End { get; init; }
}

public record DocComment(string Text, SourceLocation Location) : AstNode(Location);
