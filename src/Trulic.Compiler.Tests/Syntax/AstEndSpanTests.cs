using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// End-span accuracy for parser-produced AST nodes (#335). Every node carries an
/// <see cref="AstNode.End"/> (1-based, end-exclusive) reaching the end of its last
/// token, so tooling can take a tight text span instead of reconstructing it.
/// These tests pin the span across node kinds — literals through whole functions —
/// and confirm synthetic placeholders stay null.
/// </summary>
public class AstEndSpanTests
{
    private static (int Line, int Col) Start(AstNode n) => (n.Location.Line, n.Location.Column);
    private static (int Line, int Col) End(AstNode n)
    {
        Assert.NotNull(n.End);
        return (n.End!.Line, n.End.Column);
    }

    [Fact]
    public void IntegerLiteral_EndIsOnePastLastDigit()
    {
        var expr = TrulicParser.ParseExpression("42");
        Assert.Equal((1, 1), Start(expr));
        Assert.Equal((1, 3), End(expr)); // "42" -> end col 3
    }

    [Fact]
    public void Identifier_EndCoversName()
    {
        var expr = TrulicParser.ParseExpression("total");
        Assert.Equal((1, 6), End(expr)); // 5 chars -> end col 6
    }

    [Fact]
    public void BinaryExpr_SpansBothOperands()
    {
        // "1 + 2" : starts at col 1, ends one past the `2` at col 5 -> col 6.
        var expr = TrulicParser.ParseExpression("1 + 2");
        var binary = Assert.IsType<BinaryExpr>(expr);
        Assert.Equal((1, 1), Start(binary));
        Assert.Equal((1, 6), End(binary));
        // Left and right operands carry their own tight spans.
        Assert.Equal((1, 2), End(binary.Left));   // `1`
        Assert.Equal((1, 6), End(binary.Right));  // `2`
    }

    [Fact]
    public void CallExpr_EndIsClosingParen()
    {
        var expr = TrulicParser.ParseExpression("Foo(a, b)");
        var call = Assert.IsType<CallExpr>(expr);
        Assert.Equal((1, 10), End(call)); // ")" at col 9 -> end col 10
    }

    [Fact]
    public void StringLiteral_EndCoversQuotes()
    {
        var expr = TrulicParser.ParseExpression("\"hi\"");
        Assert.Equal((1, 5), End(expr)); // `"hi"` is 4 source cols -> end col 5
    }

    [Fact]
    public void IfExpr_SpansToClosingElseBrace()
    {
        var expr = TrulicParser.ParseExpression("if (x) { 1 } else { 2 }");
        var ifExpr = Assert.IsType<IfExpr>(expr);
        Assert.Equal((1, 1), Start(ifExpr));
        Assert.Equal((1, 24), End(ifExpr)); // final `}` at col 23 -> end 24
    }

    [Fact]
    public void LetStatement_EndIsEndOfValue_NotSemicolon()
    {
        // The statement node spans its value; the terminating `;` is consumed by
        // the block, not the statement.
        var block = TrulicParser.ParseBlock("{ let x = 41; x; }");
        var let = Assert.IsType<LetStatement>(block.Statements[0]);
        Assert.Equal((1, 13), End(let)); // `41` is cols 11-12 -> end col 13
    }

    [Fact]
    public void IfStatement_SpansEntireGuard()
    {
        // The if-reject rewriter relies on this span to delete a guard precisely.
        var block = TrulicParser.ParseBlock("{ if (x) { reject E; } 0; }");
        var ifs = Assert.IsType<IfStatement>(block.Statements[0]);
        Assert.Equal((1, 3), Start(ifs));   // `if` at col 3
        Assert.Equal((1, 23), End(ifs));    // guard `}` at col 22 -> end 23
    }

    [Fact]
    public void Block_SpansBraces()
    {
        var block = TrulicParser.ParseBlock("{ 1; }");
        Assert.Equal((1, 1), Start(block));
        Assert.Equal((1, 7), End(block)); // closing `}` at col 6 -> end 7
    }

    [Fact]
    public void FunctionAndModule_CarrySpans()
    {
        const string source =
            "module M\n" +
            "pure Double(x: Integer): Integer\n" +
            "{\n" +
            "    x + x;\n" +
            "}\n";
        var module = TrulicParser.Parse(source);
        Assert.NotNull(module.End);

        var func = Assert.IsType<FunctionDecl>(module.Declarations[0]);
        Assert.Equal((2, 1), Start(func));  // `pure` at line 2 col 1
        Assert.Equal((5, 2), End(func));    // body `}` at line 5 col 1 -> end col 2
    }

    [Fact]
    public void MultiLineCall_EndOnLastLine()
    {
        // An argument list may break across lines; the call's end follows the
        // closing paren onto the later line.
        var block = TrulicParser.ParseBlock("{\n  Foo(a,\n      b);\n}");
        var call = Assert.IsType<CallExpr>(block.TrailingExpr);
        Assert.Equal((2, 3), Start(call));  // `Foo` on line 2 col 3
        Assert.Equal((3, 9), End(call));    // `)` on line 3 col 8 -> end col 9
    }

    [Fact]
    public void ComparisonPattern_SyntheticUnderscore_HasNoEnd()
    {
        // `>= 100` synthesizes a `_` left operand with no backing tokens: it stays
        // null, while the binary pattern around it carries a real span. Comparison
        // patterns are only valid in pattern position (#483), so parse it as one.
        var expr = TrulicParser.ParsePattern(">= 100");
        var binary = Assert.IsType<BinaryExpr>(expr);
        var underscore = Assert.IsType<IdentifierExpr>(binary.Left);
        Assert.Equal("_", underscore.Name);
        Assert.Null(underscore.End);
        Assert.NotNull(binary.End);
    }

    [Fact]
    public void TableInputs_SpanTheIdentifier_NotTheTableKeyword()
    {
        // The input columns must span their own identifier tokens, not start at
        // the `table` keyword (where the production captures `loc`).
        var table = Assert.IsType<TableExpr>(TrulicParser.ParseExpression("table (a, b) { (_, _) => 1 }"));
        var a = Assert.IsType<IdentifierExpr>(table.InputVars[0]);
        var b = Assert.IsType<IdentifierExpr>(table.InputVars[1]);
        Assert.Equal((1, 8), Start(a));   // `a` at col 8, not the `table` keyword
        Assert.Equal((1, 9), End(a));
        Assert.Equal((1, 11), Start(b));  // `b` at col 11
        Assert.Equal((1, 12), End(b));
    }

    [Fact]
    public void ConstructExpr_TypeRef_EndsAtTheTypeName_NotTheBrace()
    {
        // The constructed type carries its own tight span (through the type name /
        // generic args), independent of the constructor body's closing brace.
        var ctor = Assert.IsType<ConstructExpr>(TrulicParser.ParseExpression("Foo { X: 1 }"));
        Assert.Equal((1, 1), Start(ctor.Type));
        Assert.Equal((1, 4), End(ctor.Type)); // `Foo` ends at col 4, well before `}`
    }

    [Fact]
    public void TransitionVerifyCallee_EndStopsAtTransitionName_NotClosingParen()
    {
        // A transition verify-case calls the transition: `Confirm(Order.Draft)`.
        // The callee identifier is stamped with its own end at the transition
        // name, not the call's closing `)` (which `Spanned` would otherwise give).
        // Mutation testing flagged this stamp as a survivor (#337): the line ran
        // under existing tests but nothing asserted the callee's end, so the
        // #335 end-span work could have shipped a wrong/absent value here green.
        const string source =
            "module M\n" +
            "entity Order {\n" +
            "  Status: OrderStatus\n" +
            "  transitions on Status {\n" +
            "    Confirm() {\n" +
            "      Draft => Confirmed\n" +
            "    }\n" +
            "    verify \"lifecycle\" {\n" +
            "      Confirm(Order.Draft) is { Status: OrderStatus.Confirmed }\n" +
            "    }\n" +
            "  }\n" +
            "}\n";
        var module = TrulicParser.Parse(source);
        var entity = Assert.IsType<EntityDecl>(module.Declarations[0]);
        Assert.NotNull(entity.Transitions);
        var verify = Assert.Single(entity.Transitions!.VerifyBlocks);
        var call = Assert.IsType<CallExpr>(verify.Assertions[0].Inputs[0]);
        var callee = Assert.IsType<IdentifierExpr>(call.Target);

        Assert.Equal("Confirm", callee.Name);
        Assert.Equal((9, 7), Start(callee));  // `Confirm` at line 9 col 7
        Assert.Equal((9, 14), End(callee));   // 7 chars -> end col 14 (the `(`)
        // The callee's end stops before the call's own end at the `)`.
        Assert.NotNull(call.End);
        Assert.True(call.End!.Column > callee.End!.Column);
    }
}
