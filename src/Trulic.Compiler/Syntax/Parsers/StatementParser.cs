using Superpower;
using Trulic.Compiler.Ast;
using static Trulic.Compiler.Syntax.Parsers.CommonParsers;

#pragma warning disable CS8602, CS8603, CS8604

namespace Trulic.Compiler.Syntax.Parsers;

/// <summary>
/// Parses Trulic statements: let, return, reject, emit, if, expression statements, and blocks.
/// </summary>
public static class StatementParser
{
    // -------------------------------------------------------------------------
    // Let statement: let name = expr  or  let name: Type = expr
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> LetStmt = Parse.Ref(() => LetStmtImpl);
    private static TokenListParser<TokenKind, AstNode> LetStmtImpl =>
        from loc in CurrentPos
        from _let in Tok(TokenKind.Let)
        from name in CommonParsers.Identifier
        from typeAnn in TypeAnnotation.Optional()
        from _eq in Tok(TokenKind.Equals)
        from value in ExpressionParser.Expr
        select (AstNode)new LetStatement(
            name,
            typeAnn.HasValue ? typeAnn.Value : null,
            value,
            loc);

    private static readonly TokenListParser<TokenKind, TypeRef> TypeAnnotation = Parse.Ref(() => TypeAnnotationImpl);
    private static TokenListParser<TokenKind, TypeRef> TypeAnnotationImpl =>
        from _colon in Tok(TokenKind.Colon)
        from type in CommonParsers.TypeRef
        select type;

    // -------------------------------------------------------------------------
    // Return statement: return expr
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> ReturnStmt = Parse.Ref(() => ReturnStmtImpl);
    private static TokenListParser<TokenKind, AstNode> ReturnStmtImpl =>
        from loc in CurrentPos
        from _ret in Tok(TokenKind.Return)
        from value in ExpressionParser.Expr
        select (AstNode)new ReturnStatement(value, loc);

    // -------------------------------------------------------------------------
    // Reject statement: reject ErrorType.Variant(...)
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> RejectStmt = Parse.Ref(() => RejectStmtImpl);
    private static TokenListParser<TokenKind, AstNode> RejectStmtImpl =>
        from loc in CurrentPos
        from _reject in Tok(TokenKind.Reject)
        from error in ExpressionParser.Expr
        select (AstNode)new RejectStatement(error, loc);

    // -------------------------------------------------------------------------
    // Emit statement: emit EventType.Variant(...)
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> EmitStmt = Parse.Ref(() => EmitStmtImpl);
    private static TokenListParser<TokenKind, AstNode> EmitStmtImpl =>
        from loc in CurrentPos
        from _emit in Tok(TokenKind.Emit)
        from evt in ExpressionParser.Expr
        select (AstNode)new EmitStatement(evt, loc);

    // -------------------------------------------------------------------------
    // If statement: if condition { stmts } else { stmts }
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> IfStmt = Parse.Ref(() => IfStmtImpl);
    private static TokenListParser<TokenKind, AstNode> IfStmtImpl =>
        from loc in CurrentPos
        from _if in Tok(TokenKind.If)
        from condition in ExpressionParser.Expr
        from thenBlock in Block
        from elseBlock in ElseBlock.Optional()
        select (AstNode)new IfStatement(
            condition,
            thenBlock,
            elseBlock.HasValue ? elseBlock.Value : null,
            loc);

    private static readonly TokenListParser<TokenKind, Block> ElseBlock = Parse.Ref(() => ElseBlockImpl);
    private static TokenListParser<TokenKind, Block> ElseBlockImpl =>
        from _nl in SkipNewlines
        from _else in Tok(TokenKind.Else)
        from block in Block
        select block;

    // -------------------------------------------------------------------------
    // Block: { stmt1 stmt2 ... }
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, Block> Block = Parse.Ref(() => BlockImpl);

    private static TokenListParser<TokenKind, Block> BlockImpl =>
        from loc in CurrentPos
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from stmts in Statement.SeparatedAndOptionallyTerminated(Newline)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select MakeBlock(stmts.ToList(), loc);

    private static Block MakeBlock(List<AstNode> stmts, SourceLocation loc)
    {
        // The last expression can be a trailing expression (implicit return)
        if (stmts.Count > 0 && stmts[^1] is ExprStatement es)
        {
            var statements = stmts.Take(stmts.Count - 1).ToList();
            return new Block(statements, es.Expression, loc);
        }
        return new Block(stmts, null, loc);
    }

    // -------------------------------------------------------------------------
    // Statement (any)
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> Statement = Parse.Ref(() =>
        LetStmt.Try()
            .Or(ReturnStmt.Try())
            .Or(RejectStmt.Try())
            .Or(EmitStmt.Try())
            .Or(IfStmt.Try())
            .Or(ExpressionStatement));

    private static readonly TokenListParser<TokenKind, AstNode> ExpressionStatement = Parse.Ref(() => ExpressionStatementImpl);
    private static TokenListParser<TokenKind, AstNode> ExpressionStatementImpl =>
        from loc in CurrentPos
        from expr in ExpressionParser.Expr
        select (AstNode)new ExprStatement(expr, loc);
}
