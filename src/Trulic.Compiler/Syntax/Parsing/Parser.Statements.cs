using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Syntax.Parsing;

/// <summary>
/// Statement productions: let, return, reject, emit, if statements, expression
/// statements, and braced blocks with statement-level error recovery.
/// </summary>
public sealed partial class Parser
{
    // -------------------------------------------------------------------------
    // Blocks
    // -------------------------------------------------------------------------

    /// <summary>
    /// Parses <c>{ statement; ... }</c>. Statements other than <c>if</c> are
    /// <c>;</c>-terminated; newlines are insignificant. The last expression
    /// statement becomes the block's trailing (implicit return) expression.
    /// Recovers at statement boundaries so one broken statement doesn't hide
    /// errors in the rest of the block.
    /// </summary>
    internal Block ParseBlockInternal()
    {
        var loc = Loc;
        Expect(TokenKind.LBrace, "to open the block");
        SkipNewlines();

        var statements = new List<AstNode>();
        while (Kind != TokenKind.RBrace && Kind != TokenKind.Eof)
        {
            var before = _pos;
            try
            {
                statements.Add(ParseBlockItem());
            }
            catch (ParseFailureException)
            {
                // Under active speculation, statement-level recovery would drop
                // the broken statement while diagnostics are suppressed, letting
                // a speculative parse "succeed" with silently altered semantics
                // (#461). Let the failure unwind to the speculation boundary so
                // the caller rewinds and re-parses non-speculatively, surfacing
                // the real diagnostic instead of deleting a statement.
                if (_speculationDepth > 0)
                    throw;
                SyncToStatement();
                if (_pos == before)
                    Advance(); // guarantee progress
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

    /// <summary>
    /// One item inside a block: an if statement (block-terminated, no semicolon)
    /// or a semicolon-terminated simple statement.
    /// </summary>
    private AstNode ParseBlockItem()
    {
        SkipNewlines();

        if (Kind == TokenKind.If)
        {
            // An `if` in statement position is ambiguous: an if-statement
            // (blocks of `;`-terminated statements, no semicolon after) or an
            // if-expression (single expressions, mandatory else) used as an
            // expression statement (which may carry a postfix/binary
            // continuation, e.g. `if (c) {1} else {2} + 3`). Prefer the
            // statement form; fall back to the expression-statement form.
            var ifStatement = Speculate<AstNode>(() => ParseIfStatement());
            if (ifStatement is not null)
                return ifStatement;

            var exprStatement = Speculate<AstNode>(ParseSimpleStatementWithTerminator);
            if (exprStatement is not null)
                return exprStatement;

            // Neither interpretation parsed. Re-run the if-statement form
            // non-speculatively so its diagnostic (e.g. a missing `;` inside the
            // block) is surfaced, rather than the expression path's less-apt
            // "expected an expression" (#461).
            return ParseIfStatement();
        }

        return ParseSimpleStatementWithTerminator();
    }

    /// <summary>Parses a simple statement and consumes its terminating <c>;</c>.</summary>
    private AstNode ParseSimpleStatementWithTerminator()
    {
        var statement = ParseSimpleStatement();

        ExpectTerminator(TokenKind.Semicolon,
            ContextForSemicolon(statement),
            help: "add a semicolon");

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

    // -------------------------------------------------------------------------
    // Statements
    // -------------------------------------------------------------------------

    /// <summary>
    /// A statement without its terminating semicolon: let, return, reject,
    /// emit, or an expression statement.
    /// </summary>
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

    /// <summary>
    /// A standalone statement (match-arm bodies, test entry point): like
    /// <see cref="ParseSimpleStatement"/> but also allowing if statements,
    /// with no semicolon requirement.
    /// </summary>
    internal AstNode ParseStandaloneStatement()
    {
        if (Kind == TokenKind.If)
        {
            // Same ambiguity as in ParseBlockItem: prefer the if-statement
            // interpretation, fall back to an if-expression statement, and if
            // neither parses re-run the if-statement form non-speculatively so
            // its diagnostic is reported instead of a statement being dropped
            // under speculation (#461).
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
        var loc = Loc;
        Advance(); // return
        var value = ParseExpr();
        return Spanned(new ReturnStatement(value, loc));
    }

    private RejectStatement ParseRejectStatement()
    {
        var loc = Loc;
        Advance(); // reject
        var error = ParseExpr();
        return Spanned(new RejectStatement(error, loc));
    }

    private EmitStatement ParseEmitStatement()
    {
        var loc = Loc;
        Advance(); // emit
        var evt = ParseExpr();
        return Spanned(new EmitStatement(evt, loc));
    }

    private ExprStatement ParseExpressionStatement()
    {
        var loc = Loc;
        var expression = ParseExpr();
        return Spanned(new ExprStatement(expression, loc));
    }

    // -------------------------------------------------------------------------
    // If statement: if (condition) { ... } [else { ... } | else if ...]
    // -------------------------------------------------------------------------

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
        var loc = Loc;
        Advance(); // if

        Expect(TokenKind.LParen, "after `if` (conditions are parenthesized)",
            help: "write the condition in parentheses: `if (condition)`");
        var condition = ParseExpr();
        Expect(TokenKind.RParen, "to close the `if` condition");

        var thenBlock = ParseBlockInternal();

        // Optional else: newlines before `else` belong to it only when `else`
        // actually follows.
        Block? elseBlock = null;
        var saved = _pos;
        SkipNewlines();
        if (Kind == TokenKind.Else)
        {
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
            _pos = saved;
        }

        return Spanned(new IfStatement(condition, thenBlock, elseBlock, loc));
    }
}
