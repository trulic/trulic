using Trulic.Compiler.Analysis;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>A source fix finds its text through the syntax tree. So it edits a file at the right place for
/// each line break the lexer reads (<c>\n</c>, <c>\r\n</c>, <c>\r</c>), and a line it adds ends with the
/// file's own line break.</summary>
public class SourceFixLineBreakTests
{
    public static TheoryData<string> LineBreaks => new() { "\n", "\r\n", "\r" };

    [Theory]
    [MemberData(nameof(LineBreaks))]
    public void A_guard_on_lines_of_its_own_becomes_a_check(string lineBreak)
    {
        const string source = """
            module M
            error E { Bad }
            pure F(n: Integer): Integer
                rejects E
            {
                if (n == 7) {
                    reject E.Bad
                }
                return n

                verify "f" {
                    (1) == 1
                    (7) rejects E.Bad
                }
            }
            """;

        var result = IfRejectRewriter.Rewrite(source.ReplaceLineEndings(lineBreak));

        Assert.Equal(1, result.Applied);
        Assert.Equal("""
            module M
            error E { Bad }
            pure F(n: Integer): Integer
                rejects E
                check n != 7 rejects E.Bad
            {
                return n

                verify "f" {
                    (1) == 1
                    (7) rejects E.Bad
                }
            }
            """.ReplaceLineEndings(lineBreak), result.Output);
    }

    [Theory]
    [MemberData(nameof(LineBreaks))]
    public void A_new_import_line_takes_the_file_line_break(string lineBreak)
    {
        const string declaring = "module R.C\n\nshape Line {\n  Price: Decimal\n}\n";
        const string using_ = "module R.E\n\npure Uses(l: Line): Decimal\n{\n  return l.Price\n}\n";

        var result = MissingImportRewriter.Rewrite([declaring.ReplaceLineEndings(lineBreak), using_.ReplaceLineEndings(lineBreak)]);

        Assert.Equal(1, result[1].Applied);
        Assert.Equal(
            "module R.E\n\nimport R.C { Line }\n\npure Uses(l: Line): Decimal\n{\n  return l.Price\n}\n".ReplaceLineEndings(lineBreak),
            result[1].Output);
    }

    [Theory]
    [InlineData("module R.E // the uses\n", "module R.E // the uses\n\nimport R.C { Line }\n")]
    [InlineData("module R.E\nimport R.D // the old one\n", "module R.E\nimport R.D // the old one\nimport R.C { Line }\n")]
    public void A_new_import_line_leaves_the_comment_on_the_line_above(string head, string expected)
    {
        const string declaring = "module R.C\n\nshape Line {\n  Price: Decimal\n}\n";
        const string other = "module R.D\n\nshape Unused {\n  Count: Integer\n}\n";
        const string body = "\npure Uses(l: Line): Decimal\n{\n  return l.Price\n}\n";

        var result = MissingImportRewriter.Rewrite([declaring, other, head + body]);

        Assert.Equal(1, result[2].Applied);
        Assert.Equal(expected + body, result[2].Output);
    }

    [Fact]
    public void A_new_import_line_keeps_a_comment_run_together_and_ends_before_the_code()
    {
        const string declaring = "module R.C\n\nshape Line {\n  Price: Decimal\n}\n";
        const string code = "pure Uses(l: Line): Decimal { return l.Price }\n";

        var result = MissingImportRewriter.Rewrite([declaring, "module R.E /* block\n*/ /* keep */ " + code]);

        Assert.Equal(1, result[1].Applied);
        Assert.Equal("module R.E /* block\n*/ /* keep */\n\nimport R.C { Line }\n" + code, result[1].Output);
    }

    [Theory]
    [MemberData(nameof(LineBreaks))]
    public void A_pascal_case_value_is_renamed_where_it_is_written(string lineBreak)
    {
        const string source = """
            module M

            pure Echo(Value: String): String
            {
              return Value
            }
            """;

        var result = ValueNameCaseRewriter.Rewrite(source.ReplaceLineEndings(lineBreak));

        Assert.Equal(2, result.Applied);
        Assert.Equal(source.Replace("Value", "value").ReplaceLineEndings(lineBreak), result.Output);
    }

    [Theory]
    [MemberData(nameof(LineBreaks))]
    public void A_single_use_let_moves_into_its_match(string lineBreak)
    {
        const string source = """
            module P.M
            error E { Neg }
            pure Risky(n: Integer): Integer
              rejects E
            {
              if (n < 0) { reject E.Neg } return n

              verify "risky" {
                (1) == 1
                (-1) rejects E.Neg
              }
            }
            pure Host(n: Integer): Integer
            {
              let r = Risky(n)
              return match r {
                Neg => 0
                v => v + 1
              }

              verify "host" {
                (1) == 2
              }
            }
            """;

        var result = LetMatchRejectionRewriter.Rewrite(source.ReplaceLineEndings(lineBreak));

        Assert.Equal(1, result.Applied);
        Assert.Equal(
            source.Replace("  let r = Risky(n)\n  return match r {", "  return match Risky(n) {").ReplaceLineEndings(lineBreak),
            result.Output);
    }
}
