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
    // Check statement: check condition rejects Error because "reason"
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> CheckStmt = Parse.Ref(() => CheckStmtImpl);
    private static TokenListParser<TokenKind, AstNode> CheckStmtImpl =>
        from loc in CurrentPos
        from _check in Tok(TokenKind.Check)
        from condition in ExpressionParser.Expr
        from _nl in SkipNewlines
        from _rejects in Tok(TokenKind.Rejects)
        from error in ExpressionParser.Expr
        from _nl2 in SkipNewlines
        from because in BecauseClause.Optional()
        select (AstNode)new CheckStatement(
            condition,
            error,
            because.HasValue ? because.Value : null,
            loc);

    private static readonly TokenListParser<TokenKind, string> BecauseClause = Parse.Ref(() =>
        from _because in Tok(TokenKind.Because)
        from reason in TokValue(TokenKind.StringLiteral)
        select reason);

    // -------------------------------------------------------------------------
    // If statement: if (condition) { stmts } else { stmts }
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> IfStmt = Parse.Ref(() => IfStmtImpl);
    private static TokenListParser<TokenKind, AstNode> IfStmtImpl =>
        from loc in CurrentPos
        from _if in Tok(TokenKind.If)
        from _lp in Tok(TokenKind.LParen)
        from condition in ExpressionParser.Expr
        from _rp in Tok(TokenKind.RParen)
        from thenBlock in Block
        from elseBlock in ElseBlock.Try().Optional()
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
    // Block: { stmt1; stmt2; ... }
    // Semicolons required after simple statements (let, return, reject, emit,
    // expression). If statements are block-terminated and need no semicolon.
    // Newlines are insignificant whitespace inside blocks.
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, Block> Block = Parse.Ref(() => BlockImpl);

    private static readonly TokenListParser<TokenKind, AstNode> SemiTerminatedStmt = Parse.Ref(() =>
        LetStmt.Try()
            .Or(ReturnStmt.Try())
            .Or(RejectStmt.Try())
            .Or(EmitStmt.Try())
            .Or(CheckStmt.Try())
            .Or(ExpressionStatement)
            .Before(Tok(TokenKind.Semicolon)));

    private static readonly TokenListParser<TokenKind, AstNode> BlockItem = Parse.Ref(() =>
        from _nl in SkipNewlines
        from stmt in IfStmt.Try().Or(SemiTerminatedStmt)
        from _nl2 in SkipNewlines
        select stmt);

    private static TokenListParser<TokenKind, Block> BlockImpl =>
        from loc in CurrentPos
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from stmts in BlockItem.Try().Many()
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
            .Or(CheckStmt.Try())
            .Or(IfStmt.Try())
            .Or(ExpressionStatement));

    private static readonly TokenListParser<TokenKind, AstNode> ExpressionStatement = Parse.Ref(() => ExpressionStatementImpl);
    private static TokenListParser<TokenKind, AstNode> ExpressionStatementImpl =>
        from loc in CurrentPos
        from expr in ExpressionParser.Expr
        select (AstNode)new ExprStatement(expr, loc);
}
