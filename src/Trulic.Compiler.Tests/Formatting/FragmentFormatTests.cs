using Trulic.Compiler.Ast;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>A fragment that code writes or quotes is laid out by the rules that lay out a module.</summary>
public class FragmentFormatTests
{
    /// <summary>A fragment of a module as a caller spells it from its Ast.</summary>
    private sealed record Fragment(string What, AstNode Node, FragmentKind Kind, string Text);

    /// <summary>Each fragment of <paramref name="module"/> that a caller can quote or write: every expression,
    /// pattern, block, arm, arm body and table row, and each verify row in the form of its owner.</summary>
    private static IEnumerable<Fragment> Fragments(ModuleDecl module)
    {
        var rows = new Dictionary<AstNode, VerifyRowOwner>(ReferenceEqualityComparer.Instance);
        foreach (var declaration in module.Declarations)
        {
            var (blocks, owner) = declaration switch
            {
                FunctionDecl f => (f.VerifyBlocks, VerifyRowOwner.Function),
                TypeAliasDecl a => (a.VerifyBlocks, VerifyRowOwner.TypeAlias),
                _ => (FormatterCorpus.Walk(declaration).OfType<TransitionsBlock>().SelectMany(t => t.VerifyBlocks).ToList(),
                    VerifyRowOwner.Transitions),
            };
            foreach (var row in blocks.SelectMany(b => b.Assertions))
                rows[row] = owner;
        }

        foreach (var node in FormatterCorpus.Walk(module))
        {
            switch (node)
            {
                case VerifyAssertion row when rows.TryGetValue(row, out var owner):
                    var kind = owner switch
                    {
                        VerifyRowOwner.Function => FragmentKind.FunctionVerifyRow,
                        VerifyRowOwner.TypeAlias => FragmentKind.TypeAliasVerifyRow,
                        _ => FragmentKind.TransitionVerifyRow,
                    };
                    yield return new("verify row", row, kind, AstFragmentText.VerifyRow(row, owner));
                    break;
                case MatchArm arm:
                    yield return new("arm", arm, FragmentKind.MatchArm, AstFragmentText.MatchArm(arm));
                    yield return new("arm body", arm.Body, FragmentKind.ArmBody, AstFragmentText.ArmBody(arm.Body));
                    yield return new("pattern", arm.Pattern, FragmentKind.Pattern, AstFragmentText.Pattern(arm.Pattern));
                    break;
                case TableRow row:
                    yield return new("table row", row, FragmentKind.TableRow, AstFragmentText.TableRow(row));
                    foreach (var pattern in row.Patterns)
                        yield return new("pattern", pattern, FragmentKind.Pattern, AstFragmentText.Pattern(pattern));
                    break;
                // The block a projection's `init` lowers to, a row of a projection, and the parts of a list or a
                // record that are no expression alone; a sequence of facts is an expression only in a row.
                case Block { TrailingExpr: ConstructExpr { Type.Name: "_Init" } }:
                case ConstructExpr { Type.Name: "_Init" }:
                case VerifyAssertion:
                case FieldAssignment or IndexedFieldAssignment or BindingPattern or TypeCasePattern or ListExpr { TrailingComma: true }:
                    break;
                case Block block:
                    yield return new("block", block, FragmentKind.Block, AstFragmentText.Block(block));
                    break;
                default:
                    var text = AstFragmentText.Expression(node);
                    if (!text.StartsWith("/* unsupported", StringComparison.Ordinal))
                        yield return new("expression", node, FragmentKind.Expression, text);
                    break;
            }
        }
    }

    /// <summary>Each fragment of the corpus that a caller spells from its Ast reads back as that fragment, so
    /// no caller gets its text back unformatted.</summary>
    [Fact]
    public void Every_fragment_a_caller_spells_from_the_corpus_is_laid_out()
    {
        var failures = new List<string>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (name, source) in SyntaxTreeTests.Corpus())
        {
            if (TrulicParser.TryParse(source).Module is not { } module)
                continue;
            foreach (var fragment in Fragments(module))
            {
                counts[fragment.What] = counts.GetValueOrDefault(fragment.What) + 1;
                if (Formatter.TryFormatFragment(fragment.Kind, fragment.Text) is null)
                    failures.Add($"{name} {fragment.What} at {fragment.Node.Location.Line}: {fragment.Text}");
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
            if (module is null || tree.AstMap is not { } map)
                continue;
            var bodies = new HashSet<AstNode>(
                module.Declarations.OfType<FunctionDecl>().Select(f => f.Body).OfType<Block>(), ReferenceEqualityComparer.Instance);
            var statements = new HashSet<AstNode>(FormatterCorpus.Walk(module)
                .Select(n => n switch { ReturnStatement r => r.Value, CheckClause c => c.Condition, _ => null })
                .OfType<AstNode>(), ReferenceEqualityComparer.Instance);

            foreach (var fragment in Fragments(module))
            {
                // A type alias's row is quoted without the parentheses it is written with.
                var compared = fragment.What switch
                {
                    "block" => bodies.Contains(fragment.Node),
                    "expression" => statements.Contains(fragment.Node),
                    "arm body" => false,
                    _ => fragment.Kind != FragmentKind.TypeAliasVerifyRow,
                };
                if (!compared || map.IsDesugared(fragment.Node) || map.NodeOf(fragment.Node) is not { } syntax)
                    continue;
                var written = syntax.ToString();
                var multiline = written.Contains('\n', StringComparison.Ordinal);
                // An Ast holds no comment and no blank line.
                if (multiline && (fragment.What != "block" || written.Contains("\n\n", StringComparison.Ordinal)
                    || syntax.DescendantTokens().Any(t => t.LeadingTrivia.Concat(t.TrailingTrivia).Any(piece => piece.IsComment))))
                    continue;
                var what = multiline ? "function body" : fragment.What;
                counts[what] = counts.GetValueOrDefault(what) + 1;
                var options = fragment.Kind is FragmentKind.MatchArm or FragmentKind.TableRow or FragmentKind.FunctionVerifyRow
                    or FragmentKind.TransitionVerifyRow
                    ? FormattingOptions.Default with { LineWidth = int.MaxValue / 2 }
                    : null;
                if (Formatter.FormatFragment(fragment.Kind, fragment.Text, options) is var text && text != written)
                    failures.Add($"{relative} {what}:\n{text}\nis written\n{written}");
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(40)));
        Assert.All(new[] { "verify row", "arm", "pattern", "table row", "expression", "function body" },
            what => Assert.True(counts.GetValueOrDefault(what) >= 100, $"only {counts.GetValueOrDefault(what)} {what} fragments"));
    }

    /// <summary>The layouts that span lines, for the entries that a caller fills from an Ast and the module
    /// formatter cannot show at the first column: an arm body, a type alias's row, and a row of a
    /// <c>transitions</c> block.</summary>
    [Fact]
    public void Fragments_spelled_from_an_Ast_span_lines_as_the_layout_says()
    {
        var module = TrulicParser.Parse("""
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
                1 => { if (n > 0) { return "one"; } else if (n < 0) { return "minus"; } return "zero"; }
                _ => reject E.Bad
              };
            }
            entity Door {
              S: Status
              transitions on S {
                Shut: Open => Closed
                verify "shut" { Shut(Door.Open) is { S: Status.Closed, } }
              }
            }
            """);
        var arms = FormatterCorpus.Walk(module).OfType<MatchArm>().ToList();
        var aliasRows = module.Declarations.OfType<TypeAliasDecl>().Single().VerifyBlocks.Single().Assertions;
        var transitionRow = FormatterCorpus.Walk(module).OfType<TransitionsBlock>().Single().VerifyBlocks.Single().Assertions.Single();

        Assert.Equal(
            "{\n    if (n > 0) {\n        return \"one\";\n    } else if (n < 0) {\n        return \"minus\";\n    }\n    return \"zero\";\n}",
            Formatter.FormatArmBody(AstFragmentText.ArmBody(arms.Single(a => a.Body is Block).Body)));
        Assert.Equal("reject E.Bad", Formatter.FormatArmBody(AstFragmentText.ArmBody(arms.Single(a => a.Body is RejectStatement).Body)));
        Assert.Equal("1 => { … }", Formatter.FormatMatchArm(AstFragmentText.MatchArm(arms.Single(a => a.Body is Block))));
        Assert.Equal(
            "match true {\n    true => 1\n    false => 2\n} == 1",
            Formatter.FormatVerifyRow(AstFragmentText.VerifyRow(aliasRows[0], VerifyRowOwner.TypeAlias), VerifyRowOwner.TypeAlias));
        Assert.Equal("-1 rejects E.Bad", Formatter.FormatVerifyRow(AstFragmentText.VerifyRow(aliasRows[1], VerifyRowOwner.TypeAlias), VerifyRowOwner.TypeAlias));
        Assert.Equal(
            "Shut(Door.Open) is {\n    S: Status.Closed,\n}",
            Formatter.FormatVerifyRow(AstFragmentText.VerifyRow(transitionRow, VerifyRowOwner.Transitions), VerifyRowOwner.Transitions));
    }

    [Fact]
    public void A_receiver_that_reads_as_a_type_name_keeps_its_parentheses()
    {
        var receiver = new MemberAccessExpr(new IdentifierExpr("Å", new SourceLocation(1, 1)), "N", new SourceLocation(1, 1));
        Assert.Equal("(Å).N", Formatter.FormatExpression(AstFragmentText.Expression(receiver)));
        var plain = receiver with { Object = new IdentifierExpr("å", new SourceLocation(1, 1)) };
        Assert.Equal("å.N", Formatter.FormatExpression(AstFragmentText.Expression(plain)));
    }

    [Fact]
    public void A_long_expression_wraps_and_a_trailing_comma_breaks_its_list()
    {
        var wide = "Order { Id: \"11111111-1111-1111-1111-111111111111\", Customer: \"22222222-2222-2222-2222-222222222222\", Total: 1 }";

        Assert.Equal(
            "Order {\n    Id: \"11111111-1111-1111-1111-111111111111\",\n    Customer: \"22222222-2222-2222-2222-222222222222\",\n    Total: 1,\n}",
            Formatter.FormatExpression(wide));
        Assert.Equal("Order {\n    Id: 1,\n}", Formatter.FormatExpression("Order { Id: 1, }"));
        Assert.Equal("(Order {\n    Id: 1,\n}) == 2", Formatter.FormatVerifyRow("(Order{Id:1,})==2"));
    }

    [Fact]
    public void Each_kind_is_read_in_its_own_place()
    {
        Assert.Equal("a + b * c", Formatter.FormatExpression("((a) + (b * c))"));
        Assert.Equal("x => x.Total", Formatter.FormatExpression("x  =>  x.Total"));
        Assert.Equal("> 3", Formatter.FormatPattern(">  (3)"));
        Assert.Equal("{\n    let n = 1;\n    return n;\n}", Formatter.FormatBlock("{ let n = 1; return n; }"));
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
}
