using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Hir;

/// <summary>A statement of a block.</summary>
internal abstract record BoundStmt(AstNode Syntax) : BoundNode(Syntax);

/// <summary><c>let Name: Annotation = Value</c>. <see cref="Type"/> is the type the local has.</summary>
internal sealed record BoundLet(AstNode Syntax, string Name, BoundTypeRef? Annotation, BoundExpr Value, BoundType? Type)
    : BoundStmt(Syntax)
{
    public LetStatement Written => (LetStatement)Syntax;
}

internal sealed record BoundReturn(AstNode Syntax, BoundExpr Value) : BoundStmt(Syntax);

internal sealed record BoundReject(AstNode Syntax, BoundExpr Error) : BoundStmt(Syntax);

internal sealed record BoundEmit(AstNode Syntax, BoundExpr Event) : BoundStmt(Syntax);

internal sealed record BoundIf(AstNode Syntax, BoundExpr Condition, BoundBlock Then, BoundBlock? Else) : BoundStmt(Syntax);

/// <summary>An expression in statement position, such as a <c>match</c> whose arms return.</summary>
internal sealed record BoundExpressionStatement(AstNode Syntax, BoundExpr Expression) : BoundStmt(Syntax);
