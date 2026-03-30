namespace Trulic.Compiler.Ast;

// ---------------------------------------------------------------------------
// Statements
// ---------------------------------------------------------------------------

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

public record CheckStatement(
    AstNode Condition,
    AstNode RejectsExpr,
    string? Because,
    SourceLocation Location
) : AstNode(Location);

public record ExprStatement(
    AstNode Expression,
    SourceLocation Location
) : AstNode(Location);

/// <summary>
/// A block of statements with an optional trailing return expression.
/// </summary>
public record Block(
    IReadOnlyList<AstNode> Statements,
    AstNode? TrailingExpr,
    SourceLocation Location
) : AstNode(Location);
