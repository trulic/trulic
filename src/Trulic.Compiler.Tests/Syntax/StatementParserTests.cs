using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Parsers;

namespace Trulic.Compiler.Tests.Syntax;

public class StatementParserTests
{
    private static AstNode ParseStatement(string source)
    {
        var tokens = Lexer.Tokenize(source).Tokens;
        return TokenParser.Parse(StatementParser.Statement, tokens);
    }

    private static Block ParseBlock(string source)
    {
        var tokens = Lexer.Tokenize("{ " + source + " }").Tokens;
        return TokenParser.Parse(StatementParser.Block, tokens);
    }

    // -----------------------------------------------------------------------
    // Let statement
    // -----------------------------------------------------------------------

    [Fact]
    public void LetStatement_SimpleBinding()
    {
        var node = ParseStatement("let x = 42");
        var let = Assert.IsType<LetStatement>(node);
        Assert.Equal("x", let.Name);
        Assert.Null(let.TypeAnnotation);
        var val = Assert.IsType<LiteralExpr>(let.Value);
        Assert.Equal(LiteralKind.Integer, val.Kind);
        Assert.Equal("42", val.RawValue);
    }

    [Fact]
    public void LetStatement_WithTypeAnnotation()
    {
        var node = ParseStatement("let x: Integer = 42");
        var let = Assert.IsType<LetStatement>(node);
        Assert.Equal("x", let.Name);
        Assert.NotNull(let.TypeAnnotation);
        Assert.Equal("Integer", let.TypeAnnotation!.Name);
        Assert.IsType<LiteralExpr>(let.Value);
    }

    [Fact]
    public void LetStatement_WithExpression()
    {
        var node = ParseStatement("let total = a + b");
        var let = Assert.IsType<LetStatement>(node);
        Assert.Equal("total", let.Name);
        var bin = Assert.IsType<BinaryExpr>(let.Value);
        Assert.Equal("+", bin.Operator);
    }

    [Fact]
    public void LetStatement_StringValue()
    {
        var node = ParseStatement("let name = \"hello\"");
        var let = Assert.IsType<LetStatement>(node);
        var val = Assert.IsType<LiteralExpr>(let.Value);
        Assert.Equal(LiteralKind.String, val.Kind);
    }

    // -----------------------------------------------------------------------
    // Return statement
    // -----------------------------------------------------------------------

    [Fact]
    public void ReturnStatement_Literal()
    {
        var node = ParseStatement("return 42");
        var ret = Assert.IsType<ReturnStatement>(node);
        var val = Assert.IsType<LiteralExpr>(ret.Value);
        Assert.Equal("42", val.RawValue);
    }

    [Fact]
    public void ReturnStatement_BinaryExpr()
    {
        var node = ParseStatement("return a + b");
        var ret = Assert.IsType<ReturnStatement>(node);
        var bin = Assert.IsType<BinaryExpr>(ret.Value);
        Assert.Equal("+", bin.Operator);
    }

    [Fact]
    public void ReturnStatement_Identifier()
    {
        var node = ParseStatement("return result");
        var ret = Assert.IsType<ReturnStatement>(node);
        Assert.IsType<IdentifierExpr>(ret.Value);
    }

    // -----------------------------------------------------------------------
    // Reject statement
    // -----------------------------------------------------------------------

    [Fact]
    public void RejectStatement_QualifiedError()
    {
        var node = ParseStatement("reject OrderError.InvalidPayment(msg)");
        var rej = Assert.IsType<RejectStatement>(node);
        var call = Assert.IsType<CallExpr>(rej.Error);
        Assert.Single(call.Arguments);
    }

    [Fact]
    public void RejectStatement_SimpleError()
    {
        var node = ParseStatement("reject NotFound");
        var rej = Assert.IsType<RejectStatement>(node);
        Assert.IsType<IdentifierExpr>(rej.Error);
    }

    // -----------------------------------------------------------------------
    // Emit statement
    // -----------------------------------------------------------------------

    [Fact]
    public void EmitStatement_QualifiedEvent()
    {
        var node = ParseStatement("emit OrderEvent.Submitted(orderId)");
        var em = Assert.IsType<EmitStatement>(node);
        var call = Assert.IsType<CallExpr>(em.Event);
        Assert.Single(call.Arguments);
    }

    [Fact]
    public void EmitStatement_ConstructorEvent()
    {
        var node = ParseStatement("emit OrderEvent.Created { Id: orderId }");
        var em = Assert.IsType<EmitStatement>(node);
        Assert.IsType<ConstructExpr>(em.Event);
    }

    // -----------------------------------------------------------------------
    // If statement
    // -----------------------------------------------------------------------

    [Fact]
    public void IfStatement_WithoutElse()
    {
        var node = ParseStatement("if (x > 0) { return x; }");
        var ifStmt = Assert.IsType<IfStatement>(node);
        var cond = Assert.IsType<BinaryExpr>(ifStmt.Condition);
        Assert.Equal(">", cond.Operator);
        Assert.NotNull(ifStmt.ThenBlock);
        Assert.Null(ifStmt.ElseBlock);
    }

    [Fact]
    public void IfStatement_WithElse()
    {
        var node = ParseStatement("if (x > 0) { return x; } else { return y; }");
        var ifStmt = Assert.IsType<IfStatement>(node);
        Assert.NotNull(ifStmt.ThenBlock);
        Assert.NotNull(ifStmt.ElseBlock);
    }

    [Fact]
    public void IfStatement_EqualityCondition()
    {
        var node = ParseStatement("if (status == Active) { return true; }");
        var ifStmt = Assert.IsType<IfStatement>(node);
        var cond = Assert.IsType<BinaryExpr>(ifStmt.Condition);
        Assert.Equal("==", cond.Operator);
    }

    // -----------------------------------------------------------------------
    // Block parsing
    // -----------------------------------------------------------------------

    [Fact]
    public void Block_SingleLetStatement()
    {
        var block = ParseBlock("let x = 1;");
        Assert.Single(block.Statements);
        Assert.IsType<LetStatement>(block.Statements[0]);
    }

    [Fact]
    public void Block_MultipleStatements()
    {
        var block = ParseBlock("let x = 1;\nlet y = 2;\nreturn x + y;");
        // return x + y is the last statement
        Assert.True(block.Statements.Count >= 2);
    }

    [Fact]
    public void Block_TrailingExpression()
    {
        var block = ParseBlock("let x = 1;\nx + 2;");
        Assert.Single(block.Statements);
        Assert.IsType<LetStatement>(block.Statements[0]);
        Assert.NotNull(block.TrailingExpr);
        Assert.IsType<BinaryExpr>(block.TrailingExpr);
    }

    // -----------------------------------------------------------------------
    // Semicolons: newlines insignificant inside blocks
    // -----------------------------------------------------------------------

    [Fact]
    public void Block_SemicolonsWithoutNewlines()
    {
        var block = ParseBlock("let x = 1; let y = 2; return x + y;");
        Assert.True(block.Statements.Count >= 2);
    }

    [Fact]
    public void Block_ExtraNewlinesBetweenStatements()
    {
        var block = ParseBlock("let x = 1;\n\n\nreturn x;");
        Assert.Equal(2, block.Statements.Count);
    }

    [Fact]
    public void Block_TrailingNewlineBeforeClosingBrace()
    {
        var tokens = Lexer.Tokenize("{ return x;\n}").Tokens;
        var block = TokenParser.Parse(StatementParser.Block, tokens);
        Assert.Single(block.Statements);
        Assert.IsType<ReturnStatement>(block.Statements[0]);
    }

    // -----------------------------------------------------------------------
    // If statement does not require trailing semicolon
    // -----------------------------------------------------------------------

    [Fact]
    public void Block_IfFollowedByReturn_NoSemicolonAfterIf()
    {
        var block = ParseBlock("if (x > 0) { return x; }\nreturn y;");
        Assert.Equal(2, block.Statements.Count);
        Assert.IsType<IfStatement>(block.Statements[0]);
        Assert.IsType<ReturnStatement>(block.Statements[1]);
    }
}
