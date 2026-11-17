using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

public class ElseIfCommentContractTests
{
    public static IEnumerable<object[]> Layouts() =>
        from width in new[] { 40, 100 }
        from style in Enum.GetValues<IndentStyle>()
        select new object[] { width, style };

    public static IEnumerable<object[]> Spellings() =>
        from layout in Layouts()
        from expression in new[] { false, true }
        from shortForm in new[] { false, true }
        select new[] { layout[0], layout[1], expression, shortForm };

    [Theory]
    [MemberData(nameof(Spellings))]
    public void ElseIf_CommentSurvivesBothSpellings(int width, IndentStyle style, bool expression, bool shortForm)
    {
        var source = "module Test.C\npure F(n: Integer): Integer {\n"
            + (expression ? "return " : "") + "if (n < 0) { " + (expression ? "1" : "return 1;")
            + " } else " + (shortForm ? "/* keep */ " : "{ /* keep */ ")
            + "if (n == 0) { " + (expression ? "2" : "return 2;") + " } else { "
            + (expression ? "3" : "return 3;") + " }" + (shortForm ? "" : " }")
            + (expression ? ";" : "") + "\n}";
        var output = Formatter.FormatOrThrow(source, new FormattingOptions(width, style));
        var comment = Assert.Single(Lexer.Tokenize(output).Trivia, t => t.Kind != TriviaKind.BlankLine);
        Assert.Equal(TriviaKind.BlockComment, comment.Kind);
        Assert.Equal(" keep ", comment.Value);
    }

    public static IEnumerable<object[]> ExpressionComments() =>
        from layout in Layouts()
        from body in new[]
        {
            "return if (n < 0) { 1 } else { /* keep */ if (n == 0) { 2 } else { 3 } + 1 };",
            "return if (n < 0) { /* then */ 1 } else { /* keep */ 3 };",
        }
        select new[] { layout[0], layout[1], body };

    [Theory]
    [MemberData(nameof(ExpressionComments))]
    public void ExpressionComments_TwoPassesAgree(int width, IndentStyle style, string body)
    {
        var source = "module Test.C\npure F(n: Integer): Integer {\n" + body + "\n}";
        var options = new FormattingOptions(width, style);
        var once = Formatter.FormatOrThrow(source, options);
        Assert.Equal(
            Lexer.Tokenize(source).Trivia.Where(t => t.Kind != TriviaKind.BlankLine).Select(t => (t.Kind, t.Value)),
            Lexer.Tokenize(once).Trivia.Where(t => t.Kind != TriviaKind.BlankLine).Select(t => (t.Kind, t.Value)));
        Assert.Equal(once, Formatter.FormatOrThrow(once, options));
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public void StatementElse_StandaloneCommentStaysBeforeTheInnerIf(int width, IndentStyle style)
    {
        const string source = "module Test.C\npure F(n: Integer): Integer {\n"
            + "if (n < 0) { return 1; } else {\n// keep\n"
            + "if (n == 0) { return 2; } else { return 3; } }\n}";
        var options = new FormattingOptions(width, style);
        var indent = options.IndentUnit;
        var expected = "module Test.C\n\npure F(n: Integer): Integer\n{\n"
            + indent + "if (n < 0) {\n" + indent + indent + "return 1;\n"
            + indent + "} else {\n" + indent + indent + "// keep\n"
            + indent + indent + "if (n == 0) {\n" + indent + indent + indent + "return 2;\n"
            + indent + indent + "} else {\n" + indent + indent + indent + "return 3;\n"
            + indent + indent + "}\n" + indent + "}\n}\n";
        Assert.Equal(expected, Formatter.FormatOrThrow(source, options).ReplaceLineEndings("\n"));
    }
}
