using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Parsing;

public sealed partial class Parser
{

    internal Block ParseBlockInternal()
    {
        using var node = Node(SyntaxKind.Block);
        var loc = Loc;
        Expect(TokenKind.LBrace, "to open the block");
        SkipNewlines();

        var statements = new List<AstNode>();
        while (Kind != TokenKind.RBrace && Kind != TokenKind.Eof)
        {
            var before = _pos;
            var depth = TreeDepth;
            try
            {
                statements.Add(ParseBlockItem());
            }
            catch (ParseFailureException)
            {
                if (_speculationDepth > 0)
                    throw;
                Recover(depth, before, SyncToStatement);
            }
            SkipNewlines();
        }

        ExpectTerminator(TokenKind.RBrace, "to close the block");
        return Spanned(MakeBlock(statements, loc));
    }

    private static Block MakeBlock(List<AstNode> statements, SourceLocation loc)
    {
        // The last expression statement is the block's implicit return value.
        if (statements.Count > 0 && statements[statements.Count - 1] is ExprStatement trailing)
        {
            var rest = statements.Take(statements.Count - 1).ToList();
            return new Block(rest, trailing.Expression, loc);
        }
        return new Block(statements, null, loc);
    }

    private AstNode ParseBlockItem()
    {
        SkipNewlines();

        if (Kind == TokenKind.If)
        {
            var ifStatement = Speculate<AstNode>(() => ParseIfStatement());
            if (ifStatement is not null)
                return ifStatement;

            var exprStatement = Speculate<AstNode>(ParseSimpleStatementWithTerminator);
            if (exprStatement is not null)
                return exprStatement;

            return ParseIfStatement();
        }

        return ParseSimpleStatementWithTerminator();
    }

    private AstNode ParseSimpleStatementWithTerminator()
    {
        var statement = ParseSimpleStatement();

        ExpectTerminator(TokenKind.Semicolon,
            ContextForSemicolon(statement),
            help: "add a semicolon");
        _cst?.AbsorbTrailingToken();

        return statement;
    }

    private static string ContextForSemicolon(AstNode statement) => statement switch
    {
        LetStatement => "after the `let` binding",
        ReturnStatement => "after the `return` statement",
        RejectStatement => "after the `reject` statement",
        EmitStatement => "after the `emit` statement",
        _ => "after the expression",
    };

    private AstNode ParseSimpleStatement()
    {
        switch (Kind)
        {
            case TokenKind.Let:
                return ParseLetStatement();
            case TokenKind.Return:
                return ParseReturnStatement();
            case TokenKind.Reject:
                return ParseRejectStatement();
            case TokenKind.Emit:
                return ParseEmitStatement();
            default:
                return ParseExpressionStatement();
        }
    }

    internal AstNode ParseStandaloneStatement()
    {
        if (Kind == TokenKind.If)
        {
            var ifStatement = Speculate<AstNode>(() => ParseIfStatement());
            if (ifStatement is not null)
                return ifStatement;

            var simple = Speculate<AstNode>(ParseSimpleStatement);
            if (simple is not null)
                return simple;

            return ParseIfStatement();
        }

        return ParseSimpleStatement();
    }

    private LetStatement ParseLetStatement()
    {
        using var node = Node(SyntaxKind.LetStatement);
        var loc = Loc;
        Advance(); // let

        var name = Expect(TokenKind.Identifier, "after `let` to name the binding",
            help: "bindings are written `let name = value;`");

        TypeRef? typeAnnotation = null;
        if (Kind == TokenKind.Colon)
        {
            Advance();
            typeAnnotation = ParseTypeRefInternal();
        }

        Expect(TokenKind.Equals, $"to bind a value to `{name.Value}`",
            help: "bindings are written `let name = value;`");

        var value = ParseExpr();
        return Spanned(new LetStatement(name.Value, typeAnnotation, value, loc));
    }

    private ReturnStatement ParseReturnStatement()
    {
        using var node = Node(SyntaxKind.ReturnStatement);
        var loc = Loc;
        Advance(); // return
        var value = ParseExpr();
        return Spanned(new ReturnStatement(value, loc));
    }

    private RejectStatement ParseRejectStatement()
    {
        using var node = Node(SyntaxKind.RejectStatement);
        var loc = Loc;
        Advance(); // reject
        var error = ParseExpr();
        return Spanned(new RejectStatement(error, loc));
    }

    private EmitStatement ParseEmitStatement()
    {
        using var node = Node(SyntaxKind.EmitStatement);
        var loc = Loc;
        Advance(); // emit
        var evt = ParseExpr();
        return Spanned(new EmitStatement(evt, loc));
    }

    private ExprStatement ParseExpressionStatement()
    {
        using var node = Node(SyntaxKind.ExpressionStatement);
        var loc = Loc;
        var expression = ParseExpr();
        return Spanned(new ExprStatement(expression, loc));
    }

    private void ExpectElseBranch()
    {
        if (Kind is not (TokenKind.LBrace or TokenKind.If))
            throw Error($"expected `{{` or `if` after `else`, found {DescribeActual(Current)}",
                Current, label: "expected `{` or `if` here",
                help: "write `else { … }` or `else if (condition) { … }`",
                expected: [TokenKind.LBrace.ToString(), TokenKind.If.ToString()]);
    }

    private IfStatement ParseIfStatement()
    {
        using var node = Node(SyntaxKind.IfStatement);
        var loc = Loc;
        Advance(); // if

        Expect(TokenKind.LParen, "after `if` (conditions are parenthesized)",
            help: "write the condition in parentheses: `if (condition)`");
        var condition = ParseExpr();
        Expect(TokenKind.RParen, "to close the `if` condition");

        var thenBlock = ParseBlockInternal();

        Block? elseBlock = null;
        var saved = Mark();
        SkipNewlines();
        if (Kind == TokenKind.Else)
        {
            using var elseClause = Node(SyntaxKind.ElseClause);
            Advance();
            ExpectElseBranch();
            if (Kind == TokenKind.If)
            {
                var inner = ParseIfStatement();
                elseBlock = new Block([inner], null, inner.Location) { End = inner.End, IsElseIf = true };
            }
            else
            {
                elseBlock = ParseBlockInternal();
            }
        }
        else
        {
            Reset(saved);
        }

        return Spanned(new IfStatement(condition, thenBlock, elseBlock, loc));
    }
}
