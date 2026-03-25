namespace Trulic.Compiler.Ast;

/// <summary>Source location for diagnostics.</summary>
public record SourceLocation(int Line, int Column);

/// <summary>Base for all AST nodes.</summary>
public abstract record AstNode(SourceLocation Location);

/// <summary>Documentation comment attached to a declaration.</summary>
public record DocComment(string Text, SourceLocation Location) : AstNode(Location);
