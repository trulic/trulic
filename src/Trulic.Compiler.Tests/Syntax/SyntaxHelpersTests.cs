using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

public sealed class SyntaxHelpersTests
{
    [Fact]
    public void SyntaxTreeBuilder_handles_nested_OpenAt_AbsorbLeading_Unwrap_and_Restore()
    {
        const string source = "a.b.c";
        var tokens = Lexer.Tokenize(source).Tokens;
        var builder = new SyntaxTreeBuilder(tokens.Count);

        builder.Open(SyntaxKind.SourceFile);
        var cp = builder.Checkpoint();

        builder.Open(SyntaxKind.NameExpression);
        builder.Token(0);
        builder.Close();

        // Speculative OpenAt at a checkpoint created before Save, then Restore.
        var saved = builder.Save();
        builder.OpenAt(cp, SyntaxKind.BinaryExpression);
        builder.Token(1);
        builder.Close();
        builder.Restore(saved);

        // Two real left-recursive OpenAt wraps at the same checkpoint.
        builder.OpenAt(cp, SyntaxKind.MemberAccessExpression);
        builder.Token(1);
        builder.Token(2);
        builder.Close();

        builder.OpenAt(cp, SyntaxKind.MemberAccessExpression);
        builder.Token(3);
        builder.Token(4);
        builder.Close();

        builder.Token(5); // EOF
        builder.Close();

        var tree = new SyntaxTree(source, builder.Build(tokens, source), []);
        Assert.Equal(source, tree.Root.ToFullString());
        var outer = Assert.IsType<MemberAccessExpressionSyntax>(SyntaxView.Of(tree.Root.ChildNodes().Single()));
        Assert.Equal("c", outer.MemberName);
        var inner = Assert.IsType<MemberAccessExpressionSyntax>(outer.Object);
        Assert.Equal("b", inner.MemberName);
        var head = Assert.IsType<NameExpressionSyntax>(inner.Object);
        Assert.Equal("a", head.Name);
    }

    [Fact]
    public void SyntaxTreeBuilder_AbsorbLeading_chained_and_UnwrapLastClosed_preserve_tree()
    {
        const string source = "a b c";
        var tokens = Lexer.Tokenize(source).Tokens;
        var builder = new SyntaxTreeBuilder(tokens.Count);

        builder.Open(SyntaxKind.SourceFile);
        var cpOuter = builder.Checkpoint();
        builder.Token(0); // a
        var cpInner = builder.Checkpoint();
        builder.Token(1); // b
        builder.Open(SyntaxKind.NameExpression);
        builder.Token(2); // c
        builder.Close();

        // Absorb b, then absorb a as well.
        builder.AbsorbLeading(cpInner);
        builder.AbsorbLeading(cpOuter);

        // Unwrap the absorbed node and verify its children stay in place.
        builder.UnwrapLastClosed();

        builder.Token(3); // EOF
        builder.Close();

        var tree = new SyntaxTree(source, builder.Build(tokens, source), []);
        Assert.Equal(source, tree.Root.ToFullString());
        Assert.Empty(tree.Root.ChildNodes());
    }

    [Fact]
    public void SyntaxBlockReturn_collects_returned_expressions_including_else_if_and_statement_matches()
    {
        const string source = """
            module M

            union U {
              A(X: Integer),
              B,
            }

            pure F(u: U, n: Integer): Integer {
              let k = 1
              if (n > 0) {
                return k + 1
              } else if (n < 0) {
                match u {
                  A(x) => {
                    let y = x + k
                    return y
                  },
                  B => return 0,
                }
              } else {
                return 2
              }
            }
            """;

        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);

        var cstFn = ModuleSyntax.Of(tree)!.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var cstReturned = SyntaxBlockReturn.ReturnedExpressions(cstFn.Body!).ToList();

        Assert.Equal(4, cstReturned.Count);
        Assert.Equal("k + 1", SyntaxSpelling.Spell(cstReturned[0].Expr));
        Assert.Equal(["k"], cstReturned[0].LetsCrossed);
        Assert.Empty(cstReturned[0].ArmsCrossed);

        Assert.Equal("y", SyntaxSpelling.Spell(cstReturned[1].Expr));
        Assert.Equal(["k", "y"], cstReturned[1].LetsCrossed);
        Assert.Single(cstReturned[1].ArmsCrossed);

        // A `return` that is the whole body of a statement arm leaves the function, as one in a block arm does.
        Assert.Equal("0", SyntaxSpelling.Spell(cstReturned[2].Expr));
        Assert.Equal(["k"], cstReturned[2].LetsCrossed);
        Assert.Single(cstReturned[2].ArmsCrossed);

        Assert.Equal("2", SyntaxSpelling.Spell(cstReturned[3].Expr));
        Assert.Equal(["k"], cstReturned[3].LetsCrossed);
        Assert.Empty(cstReturned[3].ArmsCrossed);
    }

    [Fact]
    public void SyntaxPatternHelpers_extracts_wildcards_and_bound_names_on_nested_patterns()
    {
        const string source = """
            module M

            shape Box { W: Integer, H: Integer }
            union Item {
              Circle(Radius: Integer),
              Framed(Box: Box),
              Empty,
            }

            pure F(item: Option<Item>): Integer {
              return match item {
                Some(Circle c(r)) => r,
                Some(Framed(Box { W: w, H: _ })) => w,
                Some(other) => 0,
                None => 0,
                _ => 0,
              }
            }
            """;

        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);

        var cstFn = ModuleSyntax.Of(tree)!.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var cstMatch = ((ReturnStatementSyntax)cstFn.Body!.Statements[0]).Value as MatchExpressionSyntax;
        Assert.NotNull(cstMatch);
        Assert.Equal(5, cstMatch!.Arms.Count);

        var expected = new (bool Wildcard, string[] Names)[]
        {
            (false, ["r", "c"]),
            (false, ["w"]),
            (false, ["other"]),
            (false, []),
            (true, []),
        };

        for (var i = 0; i < expected.Length; i++)
        {
            var cstPat = cstMatch.Arms[i].Pattern;
            Assert.Equal(expected[i].Wildcard, SyntaxPatternHelpers.IsWildcard(cstPat));
            Assert.Equal(expected[i].Names, SyntaxPatternHelpers.BoundNames(cstPat).ToArray());
        }
    }

    [Fact]
    public void SyntaxWalk_EvaluatedChildren_skips_patterns_and_walks_guards_and_bodies()
    {
        const string source = """
            module M

            pure F(x: Integer): Integer {
              return match x {
                n when n > 0 => n + 1,
                _ => 0,
              }
            }
            """;

        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);

        var cstFn = ModuleSyntax.Of(tree)!.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var cstMatch = Assert.IsType<MatchExpressionSyntax>(((ReturnStatementSyntax)cstFn.Body!.Statements[0]).Value);

        var evaluated = SyntaxWalk.EvaluatedChildren(cstMatch).ToArray();
        Assert.Equal(
            [cstMatch.Subject!, cstMatch.Arms[0].Guard!, cstMatch.Arms[0].Body!, cstMatch.Arms[1].Body!],
            evaluated);

        var edges = SyntaxWalk.ConditionalEdges(cstMatch).ToArray();
        Assert.Equal(
            [
                (cstMatch.Subject!, false),
                (cstMatch.Arms[0].Guard!, true),
                (cstMatch.Arms[0].Body!, true),
                (cstMatch.Arms[1].Body!, true),
            ],
            edges);

        var patterns = SyntaxWalk.PatternChildren(cstMatch).ToArray();
        Assert.Equal(
            [cstMatch.Arms[0].Pattern!, cstMatch.Arms[1].Pattern!],
            patterns);
    }

    [Fact]
    public void Formatter_FormatNode_formats_expressions_and_redacts_marked_subtrees_without_reparsing()
    {
        const string source = """
            module M

            pure F(a: Integer, secret: Integer): Integer
            {
              return (a + secret) * 2

              verify "ok" {
                (1, 2) == 3
              }
            }
            """;

        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);

        var cstFn = ModuleSyntax.Of(tree)!.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var retExpr = ((ReturnStatementSyntax)cstFn.Body!.Statements[0]).Value!;

        // Unredacted FormatNode matches Formatter.FormatExpression on the written text
        Assert.Equal(
            Formatter.FormatExpression(retExpr.Node.ToString()),
            Formatter.FormatExpressionNode(retExpr.Node));
        Assert.Equal("(a + secret) * 2", Formatter.FormatExpressionNode(retExpr.Node));

        // Redacting `secret` replaces only that node with DocRedaction.Placeholder
        var secretNode = retExpr.Node.DescendantNodes()
            .Single(n => n.Kind == SyntaxKind.NameExpression && n.ToString() == "secret");
        var redacted = new HashSet<SyntaxNode> { secretNode };
        Assert.Equal(
            $"(a + {DocRedaction.Placeholder}) * 2",
            Formatter.FormatExpressionNode(retExpr.Node, redacted: redacted));

        // Verify row formatting matches Formatter.FormatVerifyRow
        var cstRow = cstFn.VerifyBlocks[0].Assertions[0];
        Assert.Equal(
            Formatter.FormatVerifyRow(cstRow.Node.ToString(), VerifyRowOwner.Function),
            Formatter.FormatVerifyRowNode(cstRow.Node, VerifyRowOwner.Function));
        Assert.Equal("(1, 2) == 3", Formatter.FormatVerifyRowNode(cstRow.Node, VerifyRowOwner.Function));
    }
}
