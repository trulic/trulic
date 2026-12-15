using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Parsing;

public sealed partial class Parser
{

    internal void ParseBlockInternal()
    {
        using var node = Node(SyntaxKind.Block);
        Expect(TokenKind.LBrace, "to open the block");
        SkipNewlines();

        while (Kind != TokenKind.RBrace && Kind != TokenKind.Eof)
        {
            var before = _pos;
            var depth = TreeDepth;
            try
            {
                ParseBlockItem();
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
    }

    private void ParseBlockItem()
    {
        SkipNewlines();

        if (Kind == TokenKind.If)
        {
            if (Speculate(ParseIfStatement))
                return;

            if (Speculate(ParseSimpleStatementWithTerminator))
                return;

            ParseIfStatement();
            return;
        }

        ParseSimpleStatementWithTerminator();
    }

    private void ParseSimpleStatementWithTerminator()
    {
        var statementKind = ParseSimpleStatement();

        ExpectTerminator(TokenKind.Semicolon,
            ContextForSemicolon(statementKind),
            help: "add a semicolon");
        _cst.AbsorbTrailingToken();
    }

    private static string ContextForSemicolon(SyntaxKind statementKind) => statementKind switch
    {
        SyntaxKind.LetStatement => "after the `let` binding",
        SyntaxKind.ReturnStatement => "after the `return` statement",
        SyntaxKind.RejectStatement => "after the `reject` statement",
        SyntaxKind.EmitStatement => "after the `emit` statement",
        _ => "after the expression",
    };

    private SyntaxKind ParseSimpleStatement()
    {
        switch (Kind)
        {
            case TokenKind.Let:
                ParseLetStatement();
                return SyntaxKind.LetStatement;
            case TokenKind.Return:
                ParseReturnStatement();
                return SyntaxKind.ReturnStatement;
            case TokenKind.Reject:
                ParseRejectStatement();
                return SyntaxKind.RejectStatement;
            case TokenKind.Emit:
                ParseEmitStatement();
                return SyntaxKind.EmitStatement;
            default:
                ParseExpressionStatement();
                return SyntaxKind.ExpressionStatement;
        }
    }

    internal void ParseStandaloneStatement()
    {
        if (Kind == TokenKind.If)
        {
            if (Speculate(ParseIfStatement))
                return;

            if (Speculate(() => _ = ParseSimpleStatement()))
                return;

            ParseIfStatement();
            return;
        }

        _ = ParseSimpleStatement();
    }

    private void ParseLetStatement()
    {
        using var node = Node(SyntaxKind.LetStatement);
        Advance(); // let

        var name = Expect(TokenKind.Identifier, "after `let` to name the binding",
            help: "bindings are written `let name = value;`");
        if (_verifyBlockDepth > 0 && name.Value == "it")
            throw ItCannotBeBinderError(name);

        if (Kind == TokenKind.Colon)
        {
            Advance();
            _ = ParseTypeRefInternal();
        }

        Expect(TokenKind.Equals, $"to bind a value to `{name.Value}`",
            help: "bindings are written `let name = value;`");

        _ = ParseExpr();
    }

    private void ParseReturnStatement()
    {
        using var node = Node(SyntaxKind.ReturnStatement);
        Advance(); // return
        _ = ParseExpr();
    }

    private void ParseRejectStatement()
    {
        using var node = Node(SyntaxKind.RejectStatement);
        Advance(); // reject
        _ = ParseExpr();
    }

    private void ParseEmitStatement()
    {
        using var node = Node(SyntaxKind.EmitStatement);
        Advance(); // emit
        _ = ParseExpr();
    }

    private void ParseExpressionStatement()
    {
        if (IsContextual("check")
            && Peek().Kind is TokenKind.Identifier or TokenKind.TypeIdentifier or TokenKind.LParen
                or TokenKind.Bang or TokenKind.True or TokenKind.False or TokenKind.IntegerLiteral
                or TokenKind.DecimalLiteral or TokenKind.StringLiteral
            && !SpeculatesValidExpressionStatement())
        {
            throw Error(
                $"expected a statement, found {DescribeActual(Current)}",
                Current,
                help: "`check` clauses appear after the function signature, before the body — they are not statements");
        }
        if (IsContextual("rejects")
            && Peek().Kind == TokenKind.TypeIdentifier
            && !SpeculatesValidExpressionStatement())
        {
            throw Error(
                $"expected a statement, found {DescribeActual(Current)}",
                Current,
                help: "`rejects` is declared on the function signature, not inside the body");
        }
        using var node = Node(SyntaxKind.ExpressionStatement);
        _ = ParseExpr();
    }

    private bool SpeculatesValidExpressionStatement() =>
        Probe(() =>
        {
            _ = ParseExpr();
            return Kind is TokenKind.Semicolon or TokenKind.Comma or TokenKind.Newline or TokenKind.RBrace or TokenKind.Eof;
        });

    private void ExpectElseBranch()
    {
        if (Kind is not (TokenKind.LBrace or TokenKind.If))
            throw Error($"expected `{{` or `if` after `else`, found {DescribeActual(Current)}",
                Current, label: "expected `{` or `if` here",
                help: "write `else { … }` or `else if (condition) { … }`",
                expected: [TokenKind.LBrace.ToString(), TokenKind.If.ToString()]);
    }

    private void ParseIfStatement()
    {
        using var node = Node(SyntaxKind.IfStatement);
        Advance(); // if

        Expect(TokenKind.LParen, "after `if` (conditions are parenthesized)",
            help: "write the condition in parentheses: `if (condition)`");
        _ = ParseExpr();
        Expect(TokenKind.RParen, "to close the `if` condition");

        ParseBlockInternal();

        var saved = Mark();
        SkipNewlines();
        if (Kind == TokenKind.Else)
        {
            using var elseClause = Node(SyntaxKind.ElseClause);
            Advance();
            ExpectElseBranch();
            if (Kind == TokenKind.If)
                ParseIfStatement();
            else
                ParseBlockInternal();
        }
        else
        {
            Reset(saved);
        }
    }
}
