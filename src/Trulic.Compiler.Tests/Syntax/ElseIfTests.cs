using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Tests.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

public class ElseIfTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ElseIf_EqualsNestedAnalysisEmitAndMeasures(bool expression, bool hasFinalElse)
    {
        string Source(bool shortForm) => "module Test.Chain\npure Pick(n: Integer): Integer "
            + "verify \"signs\" { (-1) == 1\n (0) == 2\n (1) == 3 } { "
            + (expression ? "return " : "")
            + "if (n < 0) { " + (expression ? "1" : "return 1;") + " } else "
            + (shortForm ? "" : "{ ") + "if (n == 0) { " + (expression ? "2" : "return 2;")
            + " }" + (hasFinalElse ? " else { " + (expression ? "3" : "return 3;") + " }" : "")
            + (shortForm ? "" : " }") + (hasFinalElse ? "" : " return 3;")
            + (expression ? ";" : "") + " }";
        var modules = new[] { false, true }.Select(shortForm => TrulicParser.Parse(Source(shortForm))).ToArray();
        foreach (var module in modules)
            Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(LogicHasher.NodeHash(modules[0]), LogicHasher.NodeHash(modules[1]));
        Assert.Equal(CSharpEmitter.Emit(modules[0]).ToArray(), CSharpEmitter.Emit(modules[1]).ToArray());
        foreach (var module in modules)
        {
            var function = Assert.Single(FunctionMeasures.In(module));
            Assert.Equal(2, FunctionMeasures.Sites(function).Count());
            Assert.Equal(3, FunctionMeasures.Complexity(function));
            Assert.Equal(hasFinalElse ? 2 : 3, MutationVariantGenerator.Generate(module).Count);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ElseIf_InlineCommentHasPinnedPosition(bool expression)
    {
        var source = "module Test.Comment\npure Pick(n: Integer): Integer {\n"
            + (expression ? "return " : "") + "if (n < 0) { " + (expression ? "1" : "return 1;")
            + " } else /* keep */ if (n == 0) { " + (expression ? "2" : "return 2;")
            + " } else { " + (expression ? "3" : "return 3;") + " }" + (expression ? ";" : "") + " }";
        var body = expression
            ? "    return if (n < 0) { 1 } else if (n == 0) { 2 } else { 3 };  /* keep */\n"
            : "    if (n < 0) {  /* keep */\n        return 1;\n    } else if (n == 0) {\n        return 2;\n    } else {\n        return 3;\n    }\n";
        var expected = "module Test.Comment\n\npure Pick(n: Integer): Integer\n{\n" + body + "}\n";
        Assert.Equal(expected, Formatter.FormatOrThrow(source).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ElseIf_RejectChainReports6004()
    {
        var module = TrulicParser.Parse("""
            module Test.Guard
            error E { A, B, C }

            pure Pick(n: Integer): Integer
              rejects E
            {
                if (n < 0) { reject E.A; } else if (n == 0) { reject E.B; } else { reject E.C; }
            }
            """);
        var finding = Assert.Single(IfRejectPreconditionAnalyzer.Collect(module));
        Assert.Equal("TRULIC6004", finding.Diagnostic.Code);
        Assert.Null(finding.Rewrite);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ElseIf_ParsesArbitraryChain(bool expression)
    {
        var tail = expression ? "0" : "return 0;";
        for (var i = 0; i < 8; i++)
            tail = "if (n == " + i + ") { " + (expression ? "1" : "return 1;") + " } else " + (i == 0 ? "{ " + tail + " }" : tail);
        AstNode node = expression ? TrulicParser.ParseExpression(tail) : TrulicParser.ParseStatement(tail);
        for (var i = 0; i < 7; i++)
            node = expression ? Assert.IsType<IfExpr>(node).ElseBranch : Assert.Single(Assert.IsType<IfStatement>(node).ElseBlock!.Statements);
        if (expression) Assert.IsType<IfExpr>(node); else Assert.IsType<IfStatement>(node);
    }
}
