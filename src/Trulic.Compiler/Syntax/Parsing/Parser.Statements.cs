using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Parsing;

public sealed partial class Parser
{

    internal void ParseBlockInternal()
    {
        using (Newlines(NewlineMode.Whitespace))
        {
            using var node = Node(SyntaxKind.Block);
            Expect(TokenKind.LBrace, "to open the block");
            SkipNewlines();

            while (Kind != TokenKind.RBrace && Kind != TokenKind.Eof && !AtDeclarationLine)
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
                    Recover(depth, before, () => SyncToStatement(before));
                }
                SkipNewlines();
            }

            ExpectTerminator(TokenKind.RBrace, "to close the block");
        }
    }

    private void ParseBlockItem()
    {
        SkipNewlines();

        if (StartsVerification())
            throw MisplacedVerification("inside a branch or a nested block");

        switch (TryParseKeywordStatement(matchIsStatement: true))
        {
            case null:
                throw UnexpectedBlockItemError();
            // A statement that ends with its own `}` needs no separator before the next one on its line.
            case SyntaxKind.IfStatement or SyntaxKind.ExpressionStatement:
                if (Kind == TokenKind.Semicolon)
                {
                    Advance();
                    _cst.AbsorbTrailingToken();
                }
                return;
            case { } kind:
                ConsumeStatementTerminator(kind);
                return;
        }
    }

    /// <summary>Parses a statement that starts with its keyword and returns its kind, or returns null when the current
    /// token starts none. A <c>match</c> is a statement only where <paramref name="matchIsStatement"/> says so.</summary>
    private SyntaxKind? TryParseKeywordStatement(bool matchIsStatement, bool inArm = false)
    {
        switch (Kind)
        {
            case TokenKind.If:
                ParseIfStatement();
                return SyntaxKind.IfStatement;
            case TokenKind.Let:
                ParseLetStatement(inArm);
                return SyntaxKind.LetStatement;
            case TokenKind.Return:
                ParseReturnStatement(inArm);
                return SyntaxKind.ReturnStatement;
            case TokenKind.Reject:
                ParseRejectStatement(inArm);
                return SyntaxKind.RejectStatement;
            case TokenKind.Emit:
                ParseEmitStatement();
                return SyntaxKind.EmitStatement;
            case TokenKind.Match when matchIsStatement:
                ParseMatchStatement();
                return SyntaxKind.ExpressionStatement;
            default:
                return null;
        }
    }

    private void ConsumeStatementTerminator(SyntaxKind statementKind)
    {
        if (Kind == TokenKind.Semicolon)
        {
            Advance();
            _cst.AbsorbTrailingToken();
            return;
        }

        if (Kind is TokenKind.Newline or TokenKind.RBrace or TokenKind.Eof)
            return;

        var prev = Previous;
        throw Error(
            $"expected a line break or `;` {ContextForSemicolon(statementKind)}, found {DescribeActual(Current)}",
            Current,
            label: "expected a line break or `;` here",
            help: "put the next statement on its own line, or separate statements on one line with `;`",
            expected: [TokenKind.Newline.ToString(), TokenKind.Semicolon.ToString()],
            location: new SourceLocation(prev.EndLine, prev.EndColumn),
            length: 1);
    }

    private static string ContextForSemicolon(SyntaxKind statementKind) => statementKind switch
    {
        SyntaxKind.LetStatement => "after the `let` binding",
        SyntaxKind.ReturnStatement => "after the `return` statement",
        SyntaxKind.RejectStatement => "after the `reject` statement",
        SyntaxKind.EmitStatement => "after the `emit` statement",
        _ => throw new InvalidOperationException($"a {statementKind} ends at its own `}}` and needs no terminator"),
    };

    private ParseFailureException UnexpectedBlockItemError()
    {
        if (Kind == TokenKind.Identifier && Peek().Kind == TokenKind.Equals)
            return Error("A binding cannot change. Use `let` to bind a new name.", Peek());

        if (IsContextual("check"))
        {
            return Error(
                $"expected a statement, found {DescribeActual(Current)}",
                Current,
                help: "`check` clauses appear after the function signature, before the body — they are not statements");
        }

        if (IsContextual("rejects"))
        {
            return Error(
                $"expected a statement, found {DescribeActual(Current)}",
                Current,
                help: "`rejects` is declared on the function signature, not inside the body");
        }

        return Error(
            $"expected a statement (`let`, `return`, `reject`, `emit`, `if`, or `match`), found {DescribeActual(Current)}",
            Current,
            label: "expected a statement here",
            help: "blocks contain only statements; write `return <value>` to return a value");
    }

    internal void ParseStandaloneStatement(bool inArm = false)
    {
        if (TryParseKeywordStatement(matchIsStatement: false, inArm) is null)
            ParseExpressionStatement();
    }

    private void ParseLetStatement(bool inArm)
    {
        using var node = Node(SyntaxKind.LetStatement);
        Advance(); // let
        if (AllowLeadingNewlineInExpr)
            SkipNewlines();

        var name = Expect(TokenKind.Identifier, "after `let` to name the binding",
            help: "bindings are written `let name = value`");
        if (_verifyBlockDepth > 0 && name.Value == "it")
            throw ItCannotBeBinderError(name);

        if (TryAdvancePastNewlineTo(TokenKind.Colon))
        {
            Advance();
            if (AllowLeadingNewlineInExpr)
                SkipNewlines();
            _ = ParseTypeRefInternal();
        }

        if (AllowLeadingNewlineInExpr && Kind == TokenKind.Newline && PeekNonNewline().Kind == TokenKind.Equals)
            SkipNewlines();

        Expect(TokenKind.Equals, $"to bind a value to `{name.Value}`",
            help: "bindings are written `let name = value`");
        SkipNewlines();

        _ = ParseExpr();
        if (!inArm)
            ParseDecisions();
    }

    private bool StartsFoldSubject()
    {
        var index = NextNonNewlineIndex(_pos + 1);
        var token = TokenAt(index);
        if (token.Kind != TokenKind.Identifier) return token.Kind is TokenKind.TypeIdentifier or TokenKind.LParen;
        // A return of a local named fold can precede a verify block or continue with a value update.
        return token.Value switch
        {
            "verify" when TokenAt(index + 1).Kind is TokenKind.StringLiteral or TokenKind.LBrace => false,
            "with" when NextNonNewlineToken(index + 1).Kind == TokenKind.LBrace => false,
            "rounded" => false,
            _ => true,
        };
    }

    private void ParseReturnStatement(bool inArm)
    {
        using var node = Node(SyntaxKind.ReturnStatement);
        Advance(); // return
        SkipNewlines();
        if (IsContextual("fold") && StartsFoldSubject())
            ParseMatchExpr(fold: true);
        else
            _ = ParseExpr();
        if (!inArm)
            ParseDecisions();
    }

    private void ParseRejectStatement(bool inArm)
    {
        using var node = Node(SyntaxKind.RejectStatement);
        Advance(); // reject
        SkipNewlines();
        _ = ParseExpr();
        if (!inArm)
            ParseDecisions();
    }

    private void ParseEmitStatement()
    {
        using var node = Node(SyntaxKind.EmitStatement);
        Advance(); // emit
        SkipNewlines();
        _ = ParseExpr();
    }

    private void ParseMatchStatement()
    {
        using var node = Node(SyntaxKind.ExpressionStatement);
        ParseMatchExpr(statementPosition: true);
    }

    private void ParseExpressionStatement()
    {
        var startToken = Current;
        var startPos = _pos;
        var isCheck = IsContextual("check");
        var isRejects = !isCheck && IsContextual("rejects");
        using var node = Node(SyntaxKind.ExpressionStatement);
        _ = ParseExpr();
        if ((isCheck || isRejects)
            && Kind is not (TokenKind.Semicolon or TokenKind.Comma or TokenKind.Newline or TokenKind.RBrace or TokenKind.Eof)
            && (_pos == startPos + 1 || IsContextual("rejects") || IsContextual("because")))
        {
            throw Error(
                $"expected a statement, found {DescribeActual(startToken)}",
                startToken,
                help: isCheck
                    ? "`check` clauses appear after the function signature, before the body — they are not statements"
                    : "`rejects` is declared on the function signature, not inside the body");
        }
    }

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
        if (AllowLeadingNewlineInExpr)
            SkipNewlines();

        Expect(TokenKind.LParen, "after `if` (conditions are parenthesized)",
            help: "write the condition in parentheses: `if (condition)`");
        using (Newlines(NewlineMode.Whitespace))
        {
            SkipNewlines();
            _ = ParseExpr();
            SkipNewlines();
            if (Kind == TokenKind.Equals)
                throw Error("Use `==` for equality in an `if` condition.", Current);
            Expect(TokenKind.RParen, "to close the `if` condition");
        }

        if (Kind == TokenKind.Newline && PeekNonNewline().Kind == TokenKind.LBrace)
            SkipNewlines();
        ParseDecisions(beforeBrace: true);
        ParseBlockInternal();

        var saved = Mark();
        SkipNewlines();
        if (Kind == TokenKind.Else)
        {
            using var elseClause = Node(SyntaxKind.ElseClause);
            Advance();
            if (Kind == TokenKind.Newline && PeekNonNewline().Kind is TokenKind.LBrace or TokenKind.If)
                SkipNewlines();
            if (Kind != TokenKind.If)
                ParseDecisions(beforeBrace: true);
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
