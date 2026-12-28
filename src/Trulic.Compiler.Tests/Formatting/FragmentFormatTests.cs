using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>A fragment that code writes or quotes is laid out by the rules that lay out a module.</summary>
public class FragmentFormatTests
{
    [Fact]
    public void ASourceFragmentKeepsDecisionMarkersButEvidenceQuotesOmitThem()
    {
        const string input = "(1)==1 [#Policy, #\"Allow one?\"]";
        var tree = SyntaxTree.Parse($"module Orders\npure Fee(n: Integer): Integer {{ return n\nverify \"fee\" {{ {input} }} }}");
        var row = tree.Root.DescendantNodes().Single(n => n.Kind == SyntaxKind.VerifyRow);
        const string source = "(1) == 1 [#Policy, #\"Allow one?\"]";
        Assert.Equal(source, Formatter.FormatVerifyRow(input));
        Assert.Equal(source, Formatter.FormatNode(row, FragmentKind.FunctionVerifyRow));
        Assert.Equal("(1) == 1", Formatter.FormatVerifyRowNode(row));
    }

    /// <summary>A fragment of a module from its lossless syntax tree.</summary>
    private sealed record Fragment(string What, SyntaxNode Node, FragmentKind Kind);

    private static readonly FormattingOptions OneLine = FormattingOptions.Default with { LineWidth = int.MaxValue / 2 };

    private static FormattingOptions? OptionsFor(FragmentKind kind) =>
        kind is FragmentKind.MatchArm or FragmentKind.TableRow or FragmentKind.FunctionVerifyRow
            or FragmentKind.TypeAliasVerifyRow or FragmentKind.TransitionVerifyRow
            ? OneLine
            : null;

    private static bool HasComments(SyntaxNode node) =>
        node.DescendantTokens().Any(t => t.LeadingTrivia.Concat(t.TrailingTrivia).Any(piece => piece.IsComment));

    private static bool IsExpressionKind(SyntaxKind kind) => kind is
        SyntaxKind.LiteralExpression or SyntaxKind.NameExpression or SyntaxKind.QualifiedNameExpression
        or SyntaxKind.ItExpression or SyntaxKind.UnaryExpression or SyntaxKind.BinaryExpression
        or SyntaxKind.RoundedExpression or SyntaxKind.WithExpression or SyntaxKind.MemberAccessExpression
        or SyntaxKind.IndexExpression or SyntaxKind.CallExpression or SyntaxKind.LambdaExpression
        or SyntaxKind.SomeExpression or SyntaxKind.NoneExpression or SyntaxKind.ListExpression
        or SyntaxKind.ConstructExpression or SyntaxKind.BareConstructExpression
        or SyntaxKind.TernaryExpression or SyntaxKind.MatchExpression or SyntaxKind.TableExpression;

    /// <summary>Each fragment of <paramref name="tree"/> that a caller can quote or write: every expression,
    /// pattern, block, arm, arm body and table row, and each verify row in the form of its owner.</summary>
    private static IEnumerable<Fragment> Fragments(SyntaxTree tree)
    {
        var module = ModuleSyntax.Of(tree);
        if (module is null)
            yield break;

        var rows = new Dictionary<SyntaxNode, VerifyRowOwner>();
        foreach (var declaration in module.Declarations)
        {
            var (blocks, owner) = declaration switch
            {
                FunctionDeclarationSyntax f => (f.VerifyBlocks.Select(b => b.Node), VerifyRowOwner.Function),
                TypeAliasDeclarationSyntax a => (a.VerifyBlocks.Select(b => b.Node), VerifyRowOwner.TypeAlias),
                _ => (declaration.Node.DescendantNodes()
                    .Where(n => n.Kind == SyntaxKind.TransitionsBlock)
                    .SelectMany(t => t.ChildNodes(SyntaxKind.VerifyBlock)), VerifyRowOwner.Transitions),
            };
            foreach (var row in blocks.SelectMany(b => b.ChildNodes(SyntaxKind.VerifyRow)))
                rows[row] = owner;
        }

        foreach (var node in tree.Root.DescendantNodes())
        {
            switch (node.Kind)
            {
                case SyntaxKind.VerifyRow when rows.TryGetValue(node, out var owner):
                    var kind = owner switch
                    {
                        VerifyRowOwner.Function => FragmentKind.FunctionVerifyRow,
                        VerifyRowOwner.TypeAlias => FragmentKind.TypeAliasVerifyRow,
                        _ => FragmentKind.TransitionVerifyRow,
                    };
                    yield return new("verify row", node, kind);
                    break;
                case SyntaxKind.MatchArm:
                {
                    var children = node.ChildNodes().ToList();
                    yield return new("arm", node, FragmentKind.MatchArm);
                    yield return new("arm body", children[children.Count - 1], FragmentKind.ArmBody);
                    yield return new("pattern", children[0], FragmentKind.Pattern);
                    break;
                }
                case SyntaxKind.TableRow:
                    yield return new("table row", node, FragmentKind.TableRow);
                    foreach (var pattern in node.ChildNode(SyntaxKind.TablePatternList)!.ChildNodes())
                        yield return new("pattern", pattern, FragmentKind.Pattern);
                    break;
                case SyntaxKind.Block:
                    yield return new("block", node, FragmentKind.Block);
                    break;
                // Pattern items make an expected payload a part of its row, which the row fragment lays out.
                case SyntaxKind.ConstructExpression when SyntaxView.Of(node) is ConstructExpressionSyntax { ExpectationItems.Count: > 0 }:
                    break;
                default:
                    if (IsExpressionKind(node.Kind))
                        yield return new("expression", node, FragmentKind.Expression);
                    break;
            }
        }
    }

    /// <summary>A quoted row stays on one line and shows no comment, also when its author wrote a list over
    /// lines.</summary>
    [Fact]
    public void AQuotedRow_PutsAListOverLinesOnOneLine()
    {
        const string source = "module M\n\npure F(n: Integer): List<P> {\n    return []\n\n    verify \"v\" {\n        (1) == [\n            P { X: 1 },  // first\n"
            + "            P { X: 2 },\n        ] emits [\n            E.A,\n        ]\n    }\n}\n";
        var row = SyntaxTree.Parse(source).Root.DescendantNodes().Single(node => node.Kind == SyntaxKind.VerifyRow);

        Assert.Equal(source, Formatter.FormatOrThrow(source), StringComparer.Ordinal);
        Assert.Equal("(1) == [P { X: 1 }, P { X: 2 }] emits [E.A]", Formatter.FormatVerifyRowNode(row));
    }

    /// <summary>Each fragment of the corpus is laid out directly from its syntax node, and every comment-free
    /// fragment parses back identically through <see cref="Formatter.TryFormatFragment"/>.</summary>
    [Fact]
    public void Every_fragment_a_caller_spells_from_the_corpus_is_laid_out()
    {
        var failures = new List<string>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (name, source) in SyntaxTreeTests.Corpus())
        {
            var (module, _, tree) = TrulicParser.TryParseWithTree(source);
            if (module is null || tree.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                continue;
            foreach (var fragment in Fragments(tree))
            {
                counts[fragment.What] = counts.GetValueOrDefault(fragment.What) + 1;
                var options = OptionsFor(fragment.Kind);
                var fromNode = Formatter.FormatNode(fragment.Node, fragment.Kind, options);
                if (string.IsNullOrEmpty(fromNode))
                {
                    failures.Add($"{name} {fragment.What} at {fragment.Node.Location.Line}: empty FormatNode output");
                    continue;
                }
                if (HasComments(fragment.Node))
                    continue;
                var fromText = Formatter.TryFormatFragment(fragment.Kind, fragment.Node.ToString(), options);
                if (fromText is null)
                    failures.Add($"{name} {fragment.What} at {fragment.Node.Location.Line}: {fragment.Node}");
                else if (fromText != fromNode)
                    failures.Add($"{name} {fragment.What} at {fragment.Node.Location.Line}:\n{fromNode}\nvs\n{fromText}");
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(40)));
        Assert.All(new[] { "expression", "pattern", "block", "arm body", "arm", "table row", "verify row" },
            what => Assert.True(counts.GetValueOrDefault(what) >= 150, $"only {counts.GetValueOrDefault(what)} {what} fragments"));
    }

    /// <summary>In each module of the corpus as the module formatter writes it, each fragment laid out alone
    /// is the text the formatter wrote for it: a fragment it put on one line, and the body of a function,
    /// which starts at the first column.</summary>
    [Fact]
    public void A_fragment_laid_out_alone_is_what_the_module_formatter_writes()
    {
        var failures = new List<string>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (relative, source) in SyntaxTreeTests.Corpus())
        {
            if (Formatter.Format(source).Output is not { } formatted)
                continue;
            var (module, _, tree) = TrulicParser.TryParseWithTree(formatted);
            if (module is null || ModuleSyntax.Of(tree) is not { } syntaxModule)
                continue;
            var bodies = new HashSet<SyntaxNode>(
                syntaxModule.Declarations.OfType<FunctionDeclarationSyntax>().Select(f => f.Body?.Node).OfType<SyntaxNode>());
            var statements = new HashSet<SyntaxNode>(tree.Root.DescendantNodes()
                .Select(n => SyntaxView.Of(n) switch
                {
                    ReturnStatementSyntax r => r.Value?.Node,
                    CheckClauseSyntax c => c.Condition?.Node,
                    _ => null,
                })
                .OfType<SyntaxNode>());

            foreach (var fragment in Fragments(tree))
            {
                // A type alias's row is quoted without the parentheses it is written with.
                var compared = fragment.What switch
                {
                    "block" => bodies.Contains(fragment.Node),
                    "expression" => statements.Contains(fragment.Node),
                    "arm body" => false,
                    _ => fragment.Kind != FragmentKind.TypeAliasVerifyRow,
                };
                if (!compared)
                    continue;
                var written = fragment.What == "block" ? Statements(fragment.Node) : fragment.Node.ToString();
                var multiline = written.Contains('\n', StringComparison.Ordinal);
                if (multiline && (fragment.What != "block" || written.Contains("\n\n", StringComparison.Ordinal)
                    || HasComments(fragment.Node)))
                    continue;
                var what = multiline ? "function body" : fragment.What;
                counts[what] = counts.GetValueOrDefault(what) + 1;
                var options = OptionsFor(fragment.Kind);
                if (Formatter.FormatNode(fragment.Node, fragment.Kind, options) is var text && text != written)
                    failures.Add($"{relative} {what}:\n{text}\nis written\n{written}");
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(40)));
        Assert.All(new[] { "verify row", "arm", "pattern", "table row", "expression", "function body" },
            what => Assert.True(counts.GetValueOrDefault(what) >= 100, $"only {counts.GetValueOrDefault(what)} {what} fragments"));
    }

    /// <summary>A function body as written up to its verification, which a body fragment leaves out.</summary>
    private static string Statements(SyntaxNode block)
    {
        var children = block.ChildNodes().ToList();
        var first = children.FindIndex(n => n.Kind is SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock);
        if (first < 1)
            return block.ToString();
        return block.ToString()[..(children[first - 1].Span.End - block.Span.Start)] + "\n}";
    }

    /// <summary>The layouts that span lines, for the entries that a caller formats from a syntax node and the
    /// module formatter cannot show at the first column: an arm body, a type alias's row, and a row of a
    /// <c>transitions</c> block.</summary>
    [Fact]
    public void Fragments_from_syntax_nodes_span_lines_as_the_layout_says()
    {
        var (_, _, tree) = TrulicParser.TryParseWithTree("""
            module M
            error E { Bad }
            union Status { Open
              Closed }
            type Small: Integer
              verify "small" {
                (match true { true => 1
                  false => 2 }) == 1
                (-1) rejects E.Bad
              }
            pure Pick(n: Integer): String {
              return match n {
                1 => { if (n > 0) { return "one" } else if (n < 0) { return "minus" } return "zero" }
                _ => reject E.Bad
              }
            }
            entity Door {
              S: Status
              transitions on S {
                Shut: Open => Closed
                verify "shut" {
                  Shut(Door.Open) is {
                    S: Status.Closed
                  }
                }
              }
            }
            """);
        var arms = tree.Root.DescendantNodes().Where(n => n.Kind == SyntaxKind.MatchArm).ToList();
        var blockArm = arms.Single(a => a.ChildNodes().Last().Kind == SyntaxKind.Block);
        var rejectArm = arms.Single(a => a.ChildNodes().Last().Kind == SyntaxKind.RejectStatement);
        var aliasRows = ModuleSyntax.Of(tree)!.Declarations.OfType<TypeAliasDeclarationSyntax>().Single()
            .VerifyBlocks.Single().Assertions;
        var transitionRow = tree.Root.DescendantNodes().Where(n => n.Kind == SyntaxKind.TransitionsBlock).Single()
            .DescendantNodes().Where(n => n.Kind == SyntaxKind.VerifyRow).Single();

        Assert.Equal(
            "{\n    if (n > 0) {\n        return \"one\"\n    } else if (n < 0) {\n        return \"minus\"\n    }\n    return \"zero\"\n}",
            Formatter.FormatNode(blockArm.ChildNodes().Last(), FragmentKind.ArmBody));
        Assert.Equal("reject E.Bad", Formatter.FormatNode(rejectArm.ChildNodes().Last(), FragmentKind.ArmBody));
        Assert.Equal("1 => { … }", Formatter.FormatMatchArmNode(blockArm));
        Assert.Equal(
            "match true {\n    true => 1\n    false => 2\n} == 1",
            Formatter.FormatVerifyRowNode(aliasRows[0].Node, VerifyRowOwner.TypeAlias));
        Assert.Equal("-1 rejects E.Bad", Formatter.FormatVerifyRowNode(aliasRows[1].Node, VerifyRowOwner.TypeAlias));
        Assert.Equal(
            "Shut(Door.Open) is {\n    S: Status.Closed\n}",
            Formatter.FormatVerifyRowNode(transitionRow, VerifyRowOwner.Transitions));
    }

    [Fact]
    public void A_receiver_that_reads_as_a_type_name_keeps_its_parentheses()
    {
        Assert.Equal("(Å).N", Formatter.FormatExpression("(Å).N"));
        Assert.Equal("å.N", Formatter.FormatExpression("(å).N"));
    }

    [Fact]
    public void A_long_expression_wraps_its_list_one_field_per_line()
    {
        var wide = "Order { Id: \"11111111-1111-1111-1111-111111111111\", Customer: \"22222222-2222-2222-2222-222222222222\", Total: 1 }";

        Assert.Equal(
            "Order {\n    Id: \"11111111-1111-1111-1111-111111111111\"\n    Customer: \"22222222-2222-2222-2222-222222222222\"\n    Total: 1\n}",
            Formatter.FormatExpression(wide));
    }

    [Fact]
    public void Each_kind_is_read_in_its_own_place()
    {
        Assert.Equal("a + b * c", Formatter.FormatExpression("((a) + (b * c))"));
        Assert.Equal("x => x.Total", Formatter.FormatExpression("x  =>  x.Total"));
        Assert.Equal("> 3", Formatter.FormatPattern(">  (3)"));
        Assert.Equal("{\n    let n = 1\n    return n\n}", Formatter.FormatBlock("{ let n = 1; return n; }"));
        Assert.Equal("reject E.Bad", Formatter.FormatArmBody("reject  E.Bad"));
        Assert.Equal("Some(x) when x > 1 => { … }", Formatter.FormatMatchArm("Some(x) when (x > 1) => { return x; }"));
        Assert.Equal("(_, > 2) => true", Formatter.FormatTableRow("( _ ,> 2 ) =>  true"));
        Assert.Equal("Pay(Order.Draft) rejects E.Bad", Formatter.FormatVerifyRow("Pay( Order.Draft )  rejects E.Bad", VerifyRowOwner.Transitions));
        Assert.Equal("[Paid { At: 1 }] from Draft is { S: 2 }", Formatter.FormatVerifyRow("[Paid{At:1}]  from Draft is {S:2}", VerifyRowOwner.Transitions));
    }

    [Fact]
    public void Text_that_is_not_the_fragment_comes_back_as_it_is()
    {
        Assert.Equal("1 +", Formatter.FormatExpression("1 +"));
        Assert.Equal("1); return (2", Formatter.FormatExpression("1); return (2"));
        Assert.Equal("a // note", Formatter.FormatExpression("a // note"));
    }

    [Theory]
    [InlineData("expression", "1, 2")]
    [InlineData("expression", "f(1), g(2)")]
    [InlineData("pattern", "a, b")]
    [InlineData("pattern", "a => 1\n    b")]
    [InlineData("arm body", "1\n    _ => 2")]
    [InlineData("arm", "a => 1\n    b => 2")]
    [InlineData("table row", "(1) => 2\n    (3) => 4")]
    [InlineData("verify row", "(1) == 2\n    (3) == 4")]
    [InlineData("block", "{ }\n\npure G(): Integer { }")]
    public void Text_that_holds_more_than_one_fragment_comes_back_as_it_is(string kind, string text)
    {
        var laidOut = kind switch
        {
            "expression" => Formatter.FormatExpression(text),
            "pattern" => Formatter.FormatPattern(text),
            "arm body" => Formatter.FormatArmBody(text),
            "arm" => Formatter.FormatMatchArm(text),
            "table row" => Formatter.FormatTableRow(text),
            "verify row" => Formatter.FormatVerifyRow(text),
            _ => Formatter.FormatBlock(text),
        };
        Assert.Equal(text, laidOut);
    }

    // A documentation table cell holds one line, and the joined text must still read as the same Trulic.
    [Theory]
    [InlineData("{\n    emit E(1)\n    return b\n}", "{ emit E(1); return b }")]
    [InlineData("B {\n    X: 1\n    Y: n + 1\n}", "B { X: 1, Y: n + 1 }")]
    [InlineData("b with {\n    X: 1\n    Y: 2\n}", "b with { X: 1, Y: 2 }")]
    [InlineData("match n {\n    1 => b\n    _ => c\n}", "match n { 1 => b, _ => c }")]
    [InlineData("n\n    + 1", "n + 1")]
    [InlineData("F(\n    a,\n    b\n)", "F(a, b)")]
    public void JoinLines_SeparatesStatementsWithSemicolonsAndBracedItemsWithCommas(string text, string expected)
    {
        var joined = Formatter.JoinLines(text);

        Assert.Equal(expected, joined);
        Assert.Equal(Formatter.JoinLines(Formatter.FormatArmBody(joined)), joined);
    }
}
