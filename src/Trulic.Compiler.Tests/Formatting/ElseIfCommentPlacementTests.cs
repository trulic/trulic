using Trulic.Compiler.Formatting;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

public class ElseIfCommentPlacementTests
{
    [Theory]
    [InlineData("else { /* keep */ if (true) { 1 } else { 2 } }")]
    [InlineData("else {\n// keep\nif (true) { 1 } else { 2 } }")]
    public void NestedElse_CommentRemainsVisibleUntilItsBlockConsumesIt(string source)
    {
        var lex = Lexer.Tokenize(source);
        var cursor = new TriviaCursor(lex.Trivia, lex.Tokens);
        Assert.True(cursor.HasCommentBetween(1, 3));
        Assert.Single(cursor.TakeElseLeading(new SourceLocation(1, 6)));
        Assert.False(cursor.HasCommentBetween(1, 3));
    }

    public static IEnumerable<object[]> Layouts() =>
        from name in new[] { "SInline", "SLine", "EInline", "ELine" }
        from width in new[] { 40, 100 }
        from style in Enum.GetValues<IndentStyle>()
        select new object[] { name, width, style };

    public static IEnumerable<object[]> ExpressionStartLayouts() =>
        from name in new[] { "EInserted", "EAuthored", "EValue", "EValueParen", "SInserted", "SAuthored", "SValue", "SValueParen" }
        from width in new[] { 40, 100 }
        from style in Enum.GetValues<IndentStyle>()
        select new object[] { name, width, style };

    private static string Function(string text, string name)
    {
        text = text.ReplaceLineEndings("\n");
        var start = text.IndexOf("pure " + name + "(", StringComparison.Ordinal);
        var end = text.IndexOf("\npure ", start + 1, StringComparison.Ordinal);
        return "module Test.C\n\n" + text[start..(end < 0 ? text.Length : end)].TrimEnd() + "\n";
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public void NestedElse_CommentsStayInsideTheWrittenBlock(string name, int width, IndentStyle style) =>
        AssertFormattedFunction(name, width, style);

    [Theory]
    [MemberData(nameof(ExpressionStartLayouts))]
    public void ElseBlock_CommentsStayInsideAcrossExpressionStarts(string name, int width, IndentStyle style) =>
        AssertFormattedFunction(name, width, style);

    private static void AssertFormattedFunction(string name, int width, IndentStyle style)
    {
        const string fixture = "else-comment-prefix.input.trulic";
        var options = new FormattingOptions(width, style);
        var source = Function(File.ReadAllText(FormatterCorpus.InputPath(fixture)), name);
        var expected = Function(File.ReadAllText(FormatterCorpus.ExpectedPath(fixture)), name);
        expected = string.Join("\n", expected.Split('\n').Select(line =>
        {
            var spaces = line.TakeWhile(c => c == ' ').Count();
            return string.Concat(Enumerable.Repeat(options.IndentUnit, spaces / 4)) + line[spaces..];
        }));
        var output = Formatter.FormatOrThrow(source, options).ReplaceLineEndings("\n");
        Assert.Equal(expected, output);
        Assert.Equal(output, Formatter.FormatOrThrow(output, options).ReplaceLineEndings("\n"));
    }
}
