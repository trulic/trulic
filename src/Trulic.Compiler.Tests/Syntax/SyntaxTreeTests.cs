using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Tests.Testing;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>The lossless tree: every input prints back byte for byte, every token sits where the lexer put
/// it, and a valid module's tree holds its declarations, statements, expressions, and patterns as distinct
/// kinds with its comments attached to tokens.</summary>
public class SyntaxTreeTests
{
    [Fact]
    public void Every_corpus_source_prints_back_exactly()
    {
        var failures = new List<string>();
        foreach (var (name, source) in Corpus())
        {
            var tree = SyntaxTree.Parse(source);
            if (Spelled(tree) != source)
                failures.Add($"{name}: tokens and trivia");
            else if (tree.Root.ToFullString() != source)
                failures.Add($"{name}: root text");
            else if (tree.Root.DescendantNodesAndSelf().FirstOrDefault(n => n.ToString() != source.Substring(n.Span.Start, n.Span.Length)) is { } node)
                failures.Add($"{name}: {node.Kind} at {node.Location.Line}:{node.Location.Column}");
        }
        Assert.Empty(failures);
    }

    // The tree's own text, token by token, so a token that holds the wrong text fails even when its
    // width is right.
    private static string Spelled(SyntaxTree tree)
    {
        var sb = new StringBuilder();
        foreach (var token in tree.Root.DescendantTokens())
        {
            foreach (var piece in token.LeadingTrivia)
                sb.Append(piece.Text);
            sb.Append(token.Text);
            foreach (var piece in token.TrailingTrivia)
                sb.Append(piece.Text);
        }
        return sb.ToString();
    }

    [Fact]
    public void A_source_with_a_token_deleted_or_cut_short_prints_back_exactly()
    {
        var failures = new List<string>();
        var cases = 0;
        foreach (var (name, source) in Corpus())
        {
            var tokens = Lexer.Tokenize(source).Tokens;
            var step = Math.Max(1, tokens.Count / 24);
            for (var i = 0; i < tokens.Count - 1; i += step)
            {
                var token = tokens[i];
                var deleted = source.Remove(token.Start, token.End - token.Start);
                var cut = source.Substring(0, token.End);
                foreach (var variant in new[] { deleted, cut })
                {
                    cases++;
                    if (Spelled(SyntaxTree.Parse(variant)) != variant)
                        failures.Add($"{name} @ token {i} ({token.Kind})");
                }
            }
        }
        Assert.True(cases > 1000, $"only {cases} perturbed sources");
        Assert.Empty(failures);
    }

    [Fact]
    public void Every_token_has_the_lexers_line_and_column()
    {
        var failures = new List<string>();
        foreach (var (name, source) in Corpus())
        {
            var lexed = Lexer.Tokenize(source).Tokens;
            var tree = SyntaxTree.Parse(source).Root.DescendantTokens().ToList();
            if (tree.Count != lexed.Count)
            {
                failures.Add($"{name}: {tree.Count} tree tokens, {lexed.Count} lexed");
                continue;
            }
            for (var i = 0; i < lexed.Count; i++)
            {
                var location = tree[i].Location;
                var kindMatches = tree[i].Kind == lexed[i].Kind
                    || (lexed[i].Kind is TokenKind.Identifier or TokenKind.TypeIdentifier
                        && Token.ContextualKeywords.TryGetValue(lexed[i].Value, out var contextual)
                        && tree[i].Kind == contextual);
                if (!kindMatches || location.Line != lexed[i].Line || location.Column != lexed[i].Column)
                {
                    failures.Add($"{name}: token {i} {tree[i].Kind} at {location.Line}:{location.Column}, lexed {lexed[i].Kind} at {lexed[i].Line}:{lexed[i].Column}");
                    break;
                }
            }
        }
        Assert.Empty(failures);
    }

    [Fact]
    public void A_valid_source_has_no_error_node_or_skipped_text()
    {
        var failures = new List<string>();
        var valid = 0;
        foreach (var (name, source) in Corpus())
        {
            var (module, _, tree) = TrulicParser.TryParseWithTree(source);
            if (module is null)
                continue;
            valid++;
            if (tree.Root.DescendantNodes().Any(n => n.Kind == SyntaxKind.Error))
                failures.Add($"{name}: error node");
            else if (tree.Root.DescendantTokens().SelectMany(t => t.LeadingTrivia.Concat(t.TrailingTrivia))
                .Any(t => t.Kind == SyntaxTriviaKind.SkippedText))
                failures.Add($"{name}: skipped text");
        }
        Assert.True(valid > 200, $"only {valid} valid sources");
        Assert.Empty(failures);
    }

    [Fact]
    public void A_valid_modules_declarations_are_the_module_nodes_children_in_order()
    {
        var failures = new List<string>();
        foreach (var (name, source) in Corpus())
        {
            var (module, _, tree) = TrulicParser.TryParseWithTree(source);
            if (module is null)
                continue;
            var moduleNode = Assert.Single(tree.Root.ChildNodes(), n => n.Kind == SyntaxKind.Module);
            var written = moduleNode.ChildNodes().Where(n => n.Kind.ToString().EndsWith("Declaration", StringComparison.Ordinal))
                .Select(n => n.Kind).ToList();
            var parsed = module.Declarations.Select(DeclarationKind).ToList();
            if (!written.SequenceEqual(parsed))
                failures.Add($"{name}: tree [{string.Join(", ", written)}], module [{string.Join(", ", parsed)}]");
        }
        Assert.Empty(failures);
    }

    [Fact]
    public void Comments_and_blank_lines_belong_to_the_tokens_around_them()
    {
        var tree = SyntaxTree.Parse("""
            module M // the module

            // a pure function
            pure F(x: Integer): Integer {
              return x; /* the input */
            }
            """.Replace("\r\n", "\n"));

        var tokens = tree.Root.DescendantTokens().ToList();
        string Trivia(IReadOnlyList<SyntaxTrivia> trivia) =>
            string.Join("|", trivia.Select(t => $"{t.Kind}:{t.Text.Replace("\n", "\\n")}"));

        var name = tokens.Single(t => t.Value == "M");
        Assert.Equal("Whitespace: |LineComment:// the module", Trivia(name.TrailingTrivia));
        var pure = tokens.Single(t => t.Kind == TokenKind.Pure);
        Assert.Equal("EndOfLine:\\n|LineComment:// a pure function|EndOfLine:\\n", Trivia(pure.LeadingTrivia));
        var semicolon = tokens.Single(t => t.Kind == TokenKind.Semicolon);
        Assert.Equal("Whitespace: |BlockComment:/* the input */", Trivia(semicolon.TrailingTrivia));
        Assert.Equal(SyntaxKind.ReturnStatement, semicolon.Parent!.Kind);
    }

    [Fact]
    public void A_block_comment_across_lines_trails_whole_and_the_space_after_it_leads_the_next_token()
    {
        var tree = SyntaxTree.Parse("module M\npure F(): Integer {\n  return /* first\r\nsecond */  1\n}\n");

        var tokens = tree.Root.DescendantTokens().ToList();
        var returnToken = tokens.Single(t => t.Kind == TokenKind.Return);
        Assert.Equal(["Whitespace", "BlockComment"], returnToken.TrailingTrivia.Select(t => t.Kind.ToString()));
        var one = tokens.Single(t => t.Kind == TokenKind.IntegerLiteral);
        Assert.Equal("  ", Assert.Single(one.LeadingTrivia).Text);
    }

    [Fact]
    public void A_signed_number_in_a_pattern_is_a_literal_pattern()
    {
        var tree = SyntaxTree.Parse("""
            module M

            pure F(n: Integer): Integer {
              return match n {
                -1 => 2,
                _ => -1,
              }
            }
            """.Replace("\r\n", "\n"));

        var arm = tree.Root.DescendantNodes().First(n => n.Kind == SyntaxKind.MatchArm);
        var pattern = arm.ChildNodes().First();
        Assert.Equal(SyntaxKind.LiteralPattern, pattern.Kind);
        Assert.Equal("-1", pattern.ToString());
        Assert.Empty(pattern.ChildNodes());
        Assert.Contains(tree.Root.DescendantNodes(), n => n.Kind == SyntaxKind.UnaryExpression && n.ToString() == "-1");
    }

    [Fact]
    public void A_sign_before_a_parenthesized_number_keeps_the_grouping_node()
    {
        var tree = SyntaxTree.Parse("module M\n\npure F(n: Integer): Integer {\n  return match n {\n    -(1) => 2,\n    _ => 0,\n  }\n}\n");

        var arm = tree.Root.DescendantNodes().First(n => n.Kind == SyntaxKind.MatchArm);
        var pattern = arm.ChildNodes().First();
        Assert.Equal(SyntaxKind.UnaryPattern, pattern.Kind);
        Assert.Equal(SyntaxKind.ParenthesizedPattern, Assert.Single(pattern.ChildNodes()).Kind);
    }

    [Fact]
    public void A_comment_before_the_end_of_the_file_is_inside_the_roots_span()
    {
        const string source = "module M // comment";
        var tree = SyntaxTree.Parse(source);

        Assert.Equal(source, tree.Root.ToString());
        Assert.Equal(source, tree.Root.ToFullString());
    }

    [Fact]
    public void Patterns_statements_and_expressions_are_distinct_kinds()
    {
        var tree = SyntaxTree.Parse("""
            module M

            union Shape {
              Circle(Radius: Integer),
              Square(Side: Integer),
            }

            pure Area(s: Shape): Integer {
              let n = 1
              return match s {
                Circle c => c.Radius * 3,
                Square(side) when side > n => side,
                _ => 0,
              }
            }
            """.Replace("\r\n", "\n"));

        var function = tree.Root.DescendantNodes().Single(n => n.Kind == SyntaxKind.FunctionDeclaration);
        var body = function.ChildNodes().Single(n => n.Kind == SyntaxKind.Block);
        Assert.Equal("""
            Block
              LBrace {
              Newline \n
              LetStatement
                Let let
                Identifier n
                Equals =
                LiteralExpression
                  IntegerLiteral 1
              Newline \n
              ReturnStatement
                Return return
                MatchExpression
                  Match match
                  NameExpression
                    Identifier s
                  LBrace {
                  Newline \n
                  MatchArm
                    BoundCasePattern
                      CasePattern
                        TypeIdentifier Circle
                      Identifier c
                    Arrow =>
                    ExpressionStatement
                      BinaryExpression
                        MemberAccessExpression
                          NameExpression
                            Identifier c
                          Dot .
                          TypeIdentifier Radius
                        Star *
                        LiteralExpression
                          IntegerLiteral 3
                  Comma ,
                  Newline \n
                  MatchArm
                    CasePayloadPattern
                      CasePattern
                        TypeIdentifier Square
                      ArgumentList
                        LParen (
                        NamePattern
                          Identifier side
                        RParen )
                    GuardClause
                      When when
                      BinaryExpression
                        NameExpression
                          Identifier side
                        GreaterThan >
                        NameExpression
                          Identifier n
                    Arrow =>
                    ExpressionStatement
                      NameExpression
                        Identifier side
                  Comma ,
                  Newline \n
                  MatchArm
                    WildcardPattern
                      Underscore _
                    Arrow =>
                    ExpressionStatement
                      LiteralExpression
                        IntegerLiteral 0
                  Comma ,
                  Newline \n
                  RBrace }
              Newline \n
              RBrace }

            """.Replace("\r\n", "\n"), body.Dump());
    }

    [Fact]
    public void A_doc_comment_and_a_rationale_are_nodes_of_their_own()
    {
        var tree = SyntaxTree.Parse("""
            module M

            rationale {
              Why the module exists.
            }

            /// An order.
            /// Two lines.
            shape Order {
              Id: String
            }
            """.Replace("\r\n", "\n"));

        var module = tree.Root.ChildNodes().Single();
        var rationale = module.ChildNodes().Single(n => n.Kind == SyntaxKind.Rationale);
        Assert.Equal([TokenKind.Rationale, TokenKind.LBrace, TokenKind.RationaleText, TokenKind.RBrace],
            rationale.ChildTokens().Select(t => t.Kind));
        var shape = module.ChildNodes().Single(n => n.Kind == SyntaxKind.ShapeDeclaration);
        var doc = shape.ChildNodes().First();
        Assert.Equal(SyntaxKind.DocComment, doc.Kind);
        Assert.Equal(["/// An order.", "/// Two lines."],
            doc.ChildTokens().Where(t => t.Kind == TokenKind.DocComment).Select(t => t.Text));
    }

    [Fact]
    public void A_parse_error_leaves_an_error_node_and_the_tree_spells_the_source()
    {
        const string source = "module M\n\nshape A {\n  Id String\n}\n\npure F(): Integer { return 1 }\n";
        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);

        Assert.Null(module);
        Assert.NotEmpty(diagnostics);
        Assert.Equal(source, tree.Root.ToFullString());
        Assert.Contains(tree.Root.DescendantNodes(), n => n.Kind == SyntaxKind.Error);
        Assert.Contains(tree.Root.DescendantNodes(), n => n.Kind == SyntaxKind.FunctionDeclaration);
    }

    [Fact]
    public void Characters_the_lexer_drops_are_skipped_text()
    {
        const string source = "module M\n\npure F(): Integer { return 1 € 0x; }\n";
        var tree = SyntaxTree.Parse(source);

        Assert.Equal(source, tree.Root.ToFullString());
        var skipped = tree.Root.DescendantTokens()
            .SelectMany(t => t.LeadingTrivia.Concat(t.TrailingTrivia))
            .Where(t => t.Kind == SyntaxTriviaKind.SkippedText)
            .Select(t => t.Text);
        Assert.Equal(["€", "0x"], skipped);
    }

    private static SyntaxKind DeclarationKind(DeclarationSyntax declaration) => declaration switch
    {
        TypeAliasDeclarationSyntax => SyntaxKind.TypeAliasDeclaration,
        TraitDeclarationSyntax => SyntaxKind.TraitDeclaration,
        UnionDeclarationSyntax => SyntaxKind.UnionDeclaration,
        EnumDeclarationSyntax => SyntaxKind.EnumDeclaration,
        ErrorDeclarationSyntax => SyntaxKind.ErrorDeclaration,
        ShapeDeclarationSyntax => SyntaxKind.ShapeDeclaration,
        EntityDeclarationSyntax => SyntaxKind.EntityDeclaration,
        FunctionDeclarationSyntax => SyntaxKind.FunctionDeclaration,
        TagDeclarationSyntax => SyntaxKind.TagDeclaration,
        ProjectionDeclarationSyntax => SyntaxKind.ProjectionDeclaration,
        ConstDeclarationSyntax => SyntaxKind.ConstDeclaration,
        _ => throw new InvalidOperationException(declaration.GetType().Name),
    };

    [Fact]
    public void ConcurrentFirstReads_OfTheTokens_GetOneArray()
    {
        var source = "module Test.Tokens\n\n" + string.Concat(Enumerable.Range(0, 400).Select(i =>
            $"pure F{i}(n: Integer): Integer {{ return n + {i} }}\n"));
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var tree = SyntaxTree.Parse(source);
            var arrays = SourceModuleTests.ReadTogether(8, () => tree.Tokens);
            Assert.All(arrays, tokens => Assert.Same(arrays[0], tokens));
        }
    }

    /// <summary>Every <c>.trulic</c> file in the repository and every Trulic snippet in its Markdown.</summary>
    internal static IEnumerable<(string Name, string Source)> Corpus()
    {
        var root = GoldenFile.RepoRoot();
        var skip = new[] { "bin", "obj", "node_modules", "artifacts", ".git" };
        bool Included(string path) =>
            !Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).Any(skip.Contains);

        foreach (var file in Directory.EnumerateFiles(root, "*.trulic", SearchOption.AllDirectories)
                     .Where(Included).OrderBy(f => f, StringComparer.Ordinal))
            yield return (Path.GetRelativePath(root, file), File.ReadAllText(file));

        var fence = new Regex(@"^```trulic[^\n]*\n(.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories)
                     .Where(Included).OrderBy(f => f, StringComparer.Ordinal))
        {
            var index = 0;
            foreach (Match match in fence.Matches(File.ReadAllText(file).Replace("\r\n", "\n")))
                yield return ($"{Path.GetRelativePath(root, file)}#{index++}", match.Groups[1].Value);
        }
    }
}
