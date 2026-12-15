using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>The edit API a code fix builds its changes with: offsets and locations both ways, the token and
/// node at a place, and the helpers that remove or add a line. A helper keeps each comment or refuses.</summary>
public class SyntaxEditTests
{
    private const string Module = """
        module M

        pure F(x: Integer): Integer
          check x > 0 rejects E
        {
          let a = 1;
          let b = 2;

          let c = 3;
          return a;
        }

        """;

    public static TheoryData<string> LineBreaks => new() { "\n", "\r\n", "\r" };

    private static SyntaxTree Parse(string source, string lineBreak = "\n") =>
        SyntaxTree.Parse(source.ReplaceLineEndings(lineBreak));

    private static SyntaxNode Statement(SyntaxTree tree, string name) =>
        tree.Root.DescendantNodes().Single(n => n.Kind == SyntaxKind.LetStatement
            && n.ChildToken(TokenKind.Identifier)?.Text == name);

    private static string Edit(SyntaxTree tree, params TextChange?[] changes) =>
        TextChange.Apply(tree.Text, changes.Select(c => c!.Value));

    [Theory]
    [MemberData(nameof(LineBreaks))]
    public void Offsets_and_locations_map_both_ways_at_each_line_break(string lineBreak)
    {
        var lines = new LineMap("ab" + lineBreak + "cd" + lineBreak + lineBreak + "e");

        Assert.Equal(4, lines.LineCount);
        Assert.Equal(lineBreak, lines.LineBreak);
        for (var offset = 0; offset <= lines.Text.Length; offset++)
        {
            var location = lines.GetLocation(offset);
            if (lineBreak == "\r\n" && offset > 0 && lines.Text[offset - 1] == '\r')
                continue; // between `\r` and `\n`: not a place the lexer names
            Assert.Equal(offset, lines.GetOffset(location));
        }
        Assert.Equal(new SourceLocation(2, 2), lines.GetLocation(2 + lineBreak.Length + 1));
        Assert.Equal(-1, lines.GetOffset(new SourceLocation(1, 4)));
        Assert.Equal(-1, lines.GetOffset(new SourceLocation(5, 1)));
        Assert.Equal("\n", new LineMap("no break").LineBreak);
    }

    [Fact]
    public void Changes_apply_in_the_order_of_their_start_and_refuse_an_overlap()
    {
        var changes = new[]
        {
            new TextChange(new SourceSpan(4, 2), "EF"),
            TextChange.Insert(0, ">"),
            new TextChange(new SourceSpan(1, 1), "b"),
            TextChange.Insert(1, "1"),
            TextChange.Insert(1, "2"),
        };

        Assert.Equal(">a12bcdEF", TextChange.Apply("aBcdef", changes));
        Assert.False(TextChange.Overlap(changes));
        Assert.True(TextChange.Overlap([new TextChange(new SourceSpan(0, 3), ""), new TextChange(new SourceSpan(2, 1), "")]));
        Assert.Throws<ArgumentException>(() =>
            TextChange.Apply("abc", [new TextChange(new SourceSpan(0, 3), ""), TextChange.Insert(2, "x")]));
    }

    [Fact]
    public void A_token_owns_the_offsets_of_its_trivia()
    {
        var tree = Parse(Module);
        var let = Statement(tree, "b").FirstToken()!;

        Assert.Same(let, tree.FindToken(let.Span.Start));
        Assert.Same(let, tree.FindToken(let.Position));
        Assert.Equal(TokenKind.Eof, tree.FindToken(tree.Text.Length).Kind);
        Assert.Equal(TokenKind.Newline, let.PreviousToken()!.Kind);
        Assert.Equal(TokenKind.Identifier, let.NextToken()!.Kind);
        Assert.Same(let, let.NextToken()!.PreviousToken());
    }

    [Fact]
    public void An_ast_record_finds_the_node_it_was_parsed_from()
    {
        const string source = "module M\npure F(a: Boolean, b: Boolean, c: Boolean): Boolean\n  check a && b && c rejects E\n{ return a; }\n";
        var (module, _, tree) = TrulicParser.TryParseWithTree(source);
        var outer = (BinaryExpressionSyntax)((FunctionDeclarationSyntax)module!.Declarations[0]).Checks[0].Condition!;
        var inner = (BinaryExpressionSyntax)outer.Left!;

        Assert.Equal("a && b && c", tree.FindNode(outer.Location, outer.End, SyntaxKind.BinaryExpression)!.ToString());
        Assert.Equal("a && b", tree.FindNode(inner.Location, inner.End, SyntaxKind.BinaryExpression)!.ToString());
        Assert.Equal(SyntaxKind.CheckClause, tree.FindNode(outer.Location)!.Parent!.Kind);
        Assert.Null(tree.FindNode(new SourceLocation(3, 4)));
    }

    [Fact]
    public void A_documented_declaration_is_found_from_its_keyword()
    {
        const string source = "module M\n/// About F.\npure F(x: Integer): Integer\n  /// About the rows.\n  verify \"v\" { (1) == 1 }\n{ return x; }\n";
        var (module, _, tree) = TrulicParser.TryParseWithTree(source);
        var function = (FunctionDeclarationSyntax)module!.Declarations[0];

        var declaration = tree.FindNode(function.Location, kind: SyntaxKind.FunctionDeclaration)!;
        var block = tree.FindNode(function.VerifyBlocks[0].Location, kind: SyntaxKind.VerifyBlock)!;

        Assert.Equal(SyntaxKind.DocComment, declaration.ChildNodes().First().Kind);
        Assert.Equal(TokenKind.Pure, tree.FindToken(function.Location)!.Kind);
        Assert.Equal("/// About the rows.\n  verify \"v\" { (1) == 1 }", block.ToString());
        Assert.Null(tree.FindToken(new SourceLocation(3, 2)));
    }

    [Fact]
    public void The_covering_node_keeps_the_parentheses_an_ast_span_cuts()
    {
        const string source = "module M\npure F(a: Boolean, b: Boolean): Boolean\n  check (a) && b rejects E\n{ return a; }\n";
        var (module, _, tree) = TrulicParser.TryParseWithTree(source);
        var condition = (BinaryExpressionSyntax)((FunctionDeclarationSyntax)module!.Declarations[0]).Checks[0].Condition!;
        var start = tree.GetOffset(condition.Left!.Location);

        var node = tree.FindCoveringNode(new SourceSpan(start, tree.GetOffset(condition.End) - start));

        Assert.Equal("(a) && b", node!.ToString());
        Assert.Equal(SyntaxKind.Module, tree.FindCoveringNode(new SourceSpan(0, source.Length))!.Kind);
    }

    [Fact]
    public void No_covering_node_when_the_request_is_outside_every_node()
    {
        var tree = SyntaxTree.Parse("  module M");

        Assert.Null(tree.FindCoveringNode(new SourceSpan(0, 1)));
        Assert.Equal(SyntaxKind.ModuleHeader, tree.FindCoveringNode(new SourceSpan(2, 3))!.Kind);
    }

    [Theory]
    [MemberData(nameof(LineBreaks))]
    public void A_statement_alone_on_its_line_goes_with_its_line(string lineBreak)
    {
        var tree = Parse(Module, lineBreak);

        var edited = Edit(tree, SyntaxEdits.Remove(Statement(tree, "b")));

        Assert.Equal(Module.Replace("  let b = 2;\n", "").ReplaceLineEndings(lineBreak), edited);
    }

    [Fact]
    public void A_statement_that_shares_its_line_goes_alone()
    {
        var tree = Parse(Module.Replace("let a = 1;\n  let b = 2;", "let a = 1; let b = 2;"));

        var edited = Edit(tree, SyntaxEdits.Remove(Statement(tree, "b")));

        Assert.Contains("  let a = 1; \n", edited);
    }

    [Theory]
    [InlineData("let b = /* two */ 2;")]
    [InlineData("let b = 2; // two")]
    [InlineData("/* two */ let b = 2;")]
    public void A_removal_refuses_a_comment_on_the_lines_it_would_change(string statement)
    {
        var tree = Parse(Module.Replace("let b = 2;", statement));

        Assert.Null(SyntaxEdits.Remove(Statement(tree, "b")));
        Assert.Null(SyntaxEdits.RemoveLines([Statement(tree, "a"), Statement(tree, "b")]));
    }

    [Theory]
    [MemberData(nameof(LineBreaks))]
    public void A_removal_refuses_the_doc_comment_of_a_declaration(string lineBreak)
    {
        var tree = Parse("module M\n/// keep this\npure F(): Integer { return 1; }\n", lineBreak);
        var declaration = tree.Root.DescendantNodes().Single(n => n.Kind == SyntaxKind.FunctionDeclaration);

        Assert.Null(SyntaxEdits.Remove(declaration));
        Assert.Null(SyntaxEdits.RemoveLines([declaration]));
    }

    [Fact]
    public void A_comment_on_the_line_above_stays()
    {
        var tree = Parse(Module.Replace("  let b = 2;", "  // about b\n  let b = 2;"));

        var edited = Edit(tree, SyntaxEdits.Remove(Statement(tree, "b")));

        Assert.Contains("  let a = 1;\n  // about b\n\n  let c = 3;", edited);
    }

    [Theory]
    [MemberData(nameof(LineBreaks))]
    public void Removed_lines_take_the_blank_lines_between_them(string lineBreak)
    {
        var tree = Parse(Module, lineBreak);

        var edited = Edit(tree, SyntaxEdits.RemoveLines([Statement(tree, "b"), Statement(tree, "c")]));

        Assert.Equal(Module.Replace("  let b = 2;\n\n  let c = 3;\n", "").ReplaceLineEndings(lineBreak), edited);
        Assert.Null(SyntaxEdits.RemoveLines([Statement(tree, "a"), Statement(tree, "c")]));
    }

    [Theory]
    [MemberData(nameof(LineBreaks))]
    public void A_new_line_takes_the_anchor_indentation_and_the_file_line_break(string lineBreak)
    {
        var tree = Parse(Module.Replace("check x > 0 rejects E", "check x > 0 rejects E // why"), lineBreak);
        var check = tree.Root.DescendantNodes().Single(n => n.Kind == SyntaxKind.CheckClause);
        var block = check.Parent!.ChildNode(SyntaxKind.Block)!;

        var edited = Edit(tree,
            SyntaxEdits.InsertLineAfter(check, "check x < 9 rejects E"),
            SyntaxEdits.InsertLineBefore(block, "verify \"v\" { }", "  "));

        Assert.Equal(
            Module.Replace("check x > 0 rejects E\n", "check x > 0 rejects E // why\n  check x < 9 rejects E\n  verify \"v\" { }\n")
                .ReplaceLineEndings(lineBreak),
            edited);
        Assert.Null(SyntaxEdits.InsertLineBefore(check.FirstToken()!.NextToken()!, "x"));
        Assert.Null(SyntaxEdits.InsertLineAfter(check.FirstToken()!, "x"));
    }

    [Theory]
    [InlineData("module M /* block\n*/ // keep", "module M /* block\n*/ // keep\nimport N")]
    [InlineData("module M // keep", "module M // keep\nimport N")]
    [InlineData("module M /* a */ /* b\n*/", "module M /* a */ /* b\n*/\nimport N")]
    public void A_new_last_line_goes_after_each_comment_on_the_anchor_line(string source, string expected)
    {
        var tree = SyntaxTree.Parse(source);
        var header = tree.Root.DescendantNodes().Single(n => n.Kind == SyntaxKind.ModuleHeader);

        Assert.Equal(expected, Edit(tree, SyntaxEdits.InsertLineAfter(header, "import N")));
    }

    [Theory]
    [InlineData("module M /* a\n*/ /* b */ pure F(): Integer { return 1; }", "/* b */")]
    [InlineData("module M /* a */ // b\npure F(): Integer { return 1; }", "// b")]
    [InlineData("module M /* a\n*/ /* b */", "/* b */")]
    public void The_line_end_comes_after_each_comment_of_a_run(string source, string lastComment)
    {
        var tree = SyntaxTree.Parse(source);
        var header = tree.Root.DescendantNodes().Single(n => n.Kind == SyntaxKind.ModuleHeader);

        Assert.Equal(source.IndexOf(lastComment, StringComparison.Ordinal) + lastComment.Length, SyntaxEdits.LineEnd(header));
    }
}
