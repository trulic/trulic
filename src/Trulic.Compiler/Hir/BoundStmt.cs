using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

/// <summary>A statement of a block.</summary>
internal abstract record BoundStmt(SyntaxNode Syntax) : BoundNode(Syntax);

/// <summary><c>let Name: Annotation = Value</c>. <see cref="Type"/> is the type the local has.</summary>
internal sealed record BoundLet(SyntaxNode Syntax, string Name, BoundTypeRef? Annotation, BoundExpr Value, BoundType? Type)
    : BoundStmt(Syntax)
{
    public LetStatementSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as LetStatementSyntax;
}

internal sealed record BoundReturn(SyntaxNode Syntax, BoundExpr Value) : BoundStmt(Syntax);

internal sealed record BoundReject(SyntaxNode Syntax, BoundExpr Error) : BoundStmt(Syntax);

internal sealed record BoundEmit(SyntaxNode Syntax, BoundExpr Event) : BoundStmt(Syntax);

internal sealed record BoundIf(SyntaxNode Syntax, BoundExpr Condition, BoundBlock Then, BoundBlock? Else) : BoundStmt(Syntax);

/// <summary>An expression in statement position, such as a <c>match</c> whose arms return.</summary>
internal sealed record BoundExpressionStatement(SyntaxNode Syntax, BoundExpr Expression) : BoundStmt(Syntax);
