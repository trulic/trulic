using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

public class StatementParserTests
{
    private static SyntaxView ParseStatement(string source) =>
        TrulicParser.ParseStatement(source);

    private static BlockSyntax ParseBlock(string source) =>
        TrulicParser.ParseBlock("{ " + source + " }");

    // -----------------------------------------------------------------------
    // Let statement
    // -----------------------------------------------------------------------

    [Fact]
    public void LetStatementSyntax_SimpleBinding()
    {
        var node = ParseStatement("let x = 42");
        var let = Assert.IsType<LetStatementSyntax>(node);
        Assert.Equal("x", let.Name);
        Assert.Null(let.TypeAnnotation);
        var val = Assert.IsType<LiteralExpressionSyntax>(let.Value);
        Assert.Equal(LiteralKind.Integer, val.LiteralKind);
        Assert.Equal("42", val.RawValue);
    }

    [Fact]
    public void LetStatementSyntax_WithTypeAnnotation()
    {
        var node = ParseStatement("let x: Integer = 42");
        var let = Assert.IsType<LetStatementSyntax>(node);
        Assert.Equal("x", let.Name);
        Assert.NotNull(let.TypeAnnotation);
        Assert.Equal("Integer", let.TypeAnnotation!.Name);
        Assert.IsType<LiteralExpressionSyntax>(let.Value);
    }

    [Fact]
    public void LetStatementSyntax_WithExpression()
    {
        var node = ParseStatement("let total = a + b");
        var let = Assert.IsType<LetStatementSyntax>(node);
        Assert.Equal("total", let.Name);
        var bin = Assert.IsType<BinaryExpressionSyntax>(let.Value);
        Assert.Equal("+", bin.Operator);
    }

    [Fact]
    public void LetStatementSyntax_StringValue()
    {
        var node = ParseStatement("let name = \"hello\"");
        var let = Assert.IsType<LetStatementSyntax>(node);
        var val = Assert.IsType<LiteralExpressionSyntax>(let.Value);
        Assert.Equal(LiteralKind.String, val.LiteralKind);
    }

    // -----------------------------------------------------------------------
    // Return statement
    // -----------------------------------------------------------------------

    [Fact]
    public void ReturnStatementSyntax_Literal()
    {
        var node = ParseStatement("return 42");
        var ret = Assert.IsType<ReturnStatementSyntax>(node);
        var val = Assert.IsType<LiteralExpressionSyntax>(ret.Value);
        Assert.Equal("42", val.RawValue);
    }

    [Fact]
    public void ReturnStatementSyntax_BinaryExpressionSyntax()
    {
        var node = ParseStatement("return a + b");
        var ret = Assert.IsType<ReturnStatementSyntax>(node);
        var bin = Assert.IsType<BinaryExpressionSyntax>(ret.Value);
        Assert.Equal("+", bin.Operator);
    }

    [Fact]
    public void ReturnStatementSyntax_Identifier()
    {
        var node = ParseStatement("return result");
        var ret = Assert.IsType<ReturnStatementSyntax>(node);
        Assert.IsType<NameExpressionSyntax>(ret.Value);
    }

    // -----------------------------------------------------------------------
    // Reject statement
    // -----------------------------------------------------------------------

    [Fact]
    public void RejectStatementSyntax_QualifiedError()
    {
        var node = ParseStatement("reject OrderError.InvalidPayment(msg)");
        var rej = Assert.IsType<RejectStatementSyntax>(node);
        var call = Assert.IsType<CallExpressionSyntax>(rej.Error);
        Assert.Single(call.Arguments);
    }

    [Fact]
    public void RejectStatementSyntax_SimpleError()
    {
        var node = ParseStatement("reject NotFound");
        var rej = Assert.IsType<RejectStatementSyntax>(node);
        Assert.IsType<NameExpressionSyntax>(rej.Error);
    }

    // -----------------------------------------------------------------------
    // Emit statement
    // -----------------------------------------------------------------------

    [Fact]
    public void EmitStatementSyntax_QualifiedEvent()
    {
        var node = ParseStatement("emit OrderEvent.Submitted(orderId)");
        var em = Assert.IsType<EmitStatementSyntax>(node);
        var call = Assert.IsType<CallExpressionSyntax>(em.Event);
        Assert.Single(call.Arguments);
    }

    [Fact]
    public void EmitStatementSyntax_ConstructorEvent()
    {
        var node = ParseStatement("emit OrderEvent.Created { Id: orderId }");
        var em = Assert.IsType<EmitStatementSyntax>(node);
        Assert.IsType<ConstructExpressionSyntax>(em.Event);
    }

    // -----------------------------------------------------------------------
    // If statement
    // -----------------------------------------------------------------------

    [Fact]
    public void IfStatementSyntax_WithoutElse()
    {
        var node = ParseStatement("if (x > 0) { return x; }");
        var ifStmt = Assert.IsType<IfStatementSyntax>(node);
        var cond = Assert.IsType<BinaryExpressionSyntax>(ifStmt.Condition);
        Assert.Equal(">", cond.Operator);
        Assert.NotNull(ifStmt.ThenBlock);
        Assert.Null(ifStmt.ElseBlock);
    }

    [Fact]
    public void IfStatementSyntax_WithElse()
    {
        var node = ParseStatement("if (x > 0) { return x; } else { return y; }");
        var ifStmt = Assert.IsType<IfStatementSyntax>(node);
        Assert.NotNull(ifStmt.ThenBlock);
        Assert.NotNull(ifStmt.ElseBlock);
    }

    [Fact]
    public void IfStatementSyntax_EqualityCondition()
    {
        var node = ParseStatement("if (status == Active) { return true; }");
        var ifStmt = Assert.IsType<IfStatementSyntax>(node);
        var cond = Assert.IsType<BinaryExpressionSyntax>(ifStmt.Condition);
        Assert.Equal("==", cond.Operator);
    }

    // -----------------------------------------------------------------------
    // Block parsing
    // -----------------------------------------------------------------------

    [Fact]
    public void Block_SingleLetStatementSyntax()
    {
        var block = ParseBlock("let x = 1;");
        Assert.Single(block.Statements);
        Assert.IsType<LetStatementSyntax>(block.Statements[0]);
    }

    [Fact]
    public void Block_MultipleStatements()
    {
        var block = ParseBlock("let x = 1;\nlet y = 2;\nreturn x + y;");
        // return x + y is the last statement
        Assert.True(block.Statements.Count >= 2);
    }

    [Fact]
    public void Block_BareExpressionStatement_AsksForReturn()
    {
        var (_, diagnostics) = TrulicParser.TryParse(
            "module Test.Bare\npure F(x: Integer): Integer {\n  let y = 1\n  x + y\n}");

        var reported = diagnostics.First(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal("expected a statement (`let`, `return`, `reject`, `emit`, `if`, or `match`), found `x`", reported.Message);
        Assert.Equal((4, 3), (reported.Location.Line, reported.Location.Column));
        Assert.Equal("blocks contain only statements; write `return <value>` to return a value", reported.Help);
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
        var block = TrulicParser.ParseBlock("{ return x;\n}");
        Assert.Single(block.Statements);
        Assert.IsType<ReturnStatementSyntax>(block.Statements[0]);
    }

    // -----------------------------------------------------------------------
    // If statement does not require trailing semicolon
    // -----------------------------------------------------------------------

    [Fact]
    public void Block_IfFollowedByReturn_NoSemicolonAfterIf()
    {
        var block = ParseBlock("if (x > 0) { return x; }\nreturn y;");
        Assert.Equal(2, block.Statements.Count);
        Assert.IsType<IfStatementSyntax>(block.Statements[0]);
        Assert.IsType<ReturnStatementSyntax>(block.Statements[1]);
    }
}
