using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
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
    public void SyntaxBlockReturn_matches_BlockReturnSemantics_including_else_if()
    {
        const string source = """
            module M

            union U {
              A(X: Integer),
              B,
            }

            pure F(u: U, n: Integer): Integer {
              let k = 1;
              if (n > 0) {
                k + 1;
              } else if (n < 0) {
                match u {
                  A(x) => {
                    let y = x + k;
                    y;
                  },
                  B => 0,
                };
              } else {
                2;
              }
            }
            """;

        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);

        var astFn = module!.Declarations.OfType<FunctionDecl>().Single();
        var cstFn = ModuleSyntax.Of(tree)!.Declarations.OfType<FunctionDeclarationSyntax>().Single();

        var astReturned = BlockReturnSemantics.ReturnedExpressions(astFn.Body!).ToList();
        var cstReturned = SyntaxBlockReturn.ReturnedExpressions(cstFn.Body!).ToList();

        Assert.Equal(astReturned.Count, cstReturned.Count);
        for (var i = 0; i < astReturned.Count; i++)
        {
            Assert.Equal(astReturned[i].Expr.Location, cstReturned[i].Expr.Location);
            Assert.Equal(astReturned[i].LetsCrossed, cstReturned[i].LetsCrossed);
            Assert.Equal(astReturned[i].ArmsCrossed.Count, cstReturned[i].ArmsCrossed.Count);
        }
    }

    [Fact]
    public void SyntaxPatternHelpers_matches_PatternSyntax_on_nested_patterns()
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
              };
            }
            """;

        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);

        var astMatch = ((ReturnStatement)module!.Declarations.OfType<FunctionDecl>().Single().Body!.Statements[0]).Value as MatchExpr;
        var cstFn = ModuleSyntax.Of(tree)!.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var cstMatch = ((ReturnStatementSyntax)cstFn.Body!.Statements[0]).Value as MatchExpressionSyntax;
        Assert.NotNull(astMatch);
        Assert.NotNull(cstMatch);
        Assert.Equal(astMatch!.Arms.Count, cstMatch!.Arms.Count);

        for (var i = 0; i < astMatch.Arms.Count; i++)
        {
            var astPat = astMatch.Arms[i].Pattern;
            var cstPat = cstMatch.Arms[i].Pattern;
            Assert.Equal(
                Trulic.Compiler.Ast.PatternSyntax.IsWildcard(astPat),
                SyntaxPatternHelpers.IsWildcard(cstPat));
            Assert.Equal(
                Trulic.Compiler.Ast.PatternSyntax.BoundNames(astPat).ToArray(),
                SyntaxPatternHelpers.BoundNames(cstPat).ToArray());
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
              };
            }
            """;

        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);

        var astMatch = ((ReturnStatement)module!.Declarations.OfType<FunctionDecl>().Single().Body!.Statements[0]).Value;
        var cstFn = ModuleSyntax.Of(tree)!.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var cstMatch = ((ReturnStatementSyntax)cstFn.Body!.Statements[0]).Value!;

        Assert.Equal(
            AstWalk.EvaluatedChildren(astMatch).Select(n => n.Location).ToArray(),
            SyntaxWalk.EvaluatedChildren(cstMatch).Select(v => v.Location).ToArray());
        Assert.Equal(
            AstWalk.ConditionalEdges(astMatch).Select(e => (e.Child.Location, e.Conditional)).ToArray(),
            SyntaxWalk.ConditionalEdges(cstMatch).Select(e => (e.Child.Location, e.Conditional)).ToArray());
        Assert.Equal(
            AstWalk.PatternChildren(astMatch).Select(n => n.Location).ToArray(),
            SyntaxWalk.PatternChildren(cstMatch).Select(v => v.Location).ToArray());
    }

    [Fact]
    public void Formatter_FormatNode_formats_expressions_and_redacts_marked_subtrees_without_reparsing()
    {
        const string source = """
            module M

            pure F(a: Integer, secret: Integer): Integer
              verify "ok" {
                (1, 2) == 3
              }
            {
              return (a + secret) * 2;
            }
            """;

        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);

        var cstFn = ModuleSyntax.Of(tree)!.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var retExpr = ((ReturnStatementSyntax)cstFn.Body!.Statements[0]).Value!;

        // Unredacted FormatNode matches Formatter.FormatExpression(AstFragmentText.Expression(...))
        var astExpr = ((ReturnStatement)module!.Declarations.OfType<FunctionDecl>().Single().Body!.Statements[0]).Value;
        Assert.Equal(
            Formatter.FormatExpression(AstFragmentText.Expression(astExpr)),
            Formatter.FormatExpressionNode(retExpr.Node));

        // Redacting `secret` replaces only that node with DocRedaction.Placeholder
        var secretNode = retExpr.Node.DescendantNodes()
            .Single(n => n.Kind == SyntaxKind.NameExpression && n.ToString() == "secret");
        var redacted = new HashSet<SyntaxNode> { secretNode };
        Assert.Equal(
            $"(a + {DocRedaction.Placeholder}) * 2",
            Formatter.FormatExpressionNode(retExpr.Node, redacted: redacted));

        // Verify row formatting matches Formatter.FormatVerifyRow
        var cstRow = cstFn.VerifyBlocks[0].Assertions[0];
        var astRow = module.Declarations.OfType<FunctionDecl>().Single().VerifyBlocks[0].Assertions[0];
        Assert.Equal(
            Formatter.FormatVerifyRow(AstFragmentText.VerifyRow(astRow, VerifyRowOwner.Function), VerifyRowOwner.Function),
            Formatter.FormatVerifyRowNode(cstRow.Node, VerifyRowOwner.Function));
    }
}
