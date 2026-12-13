using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Ast;

public record LetStatement(
    string Name,
    TypeRef? TypeAnnotation,
    AstNode Value,
    SourceLocation Location
) : AstNode(Location);

public record ReturnStatement(
    AstNode Value,
    SourceLocation Location
) : AstNode(Location);

public record RejectStatement(
    AstNode Error,
    SourceLocation Location
) : AstNode(Location);

public record EmitStatement(
    AstNode Event,
    SourceLocation Location
) : AstNode(Location);

public record IfStatement(
    AstNode Condition,
    Block ThenBlock,
    Block? ElseBlock,
    SourceLocation Location
) : AstNode(Location);

public record ExprStatement(
    AstNode Expression,
    SourceLocation Location
) : AstNode(Location);

public record Block(
    IReadOnlyList<AstNode> Statements,
    AstNode? TrailingExpr,
    SourceLocation Location
) : AstNode(Location)
{
    public bool IsElseIf { get; init; }
}
