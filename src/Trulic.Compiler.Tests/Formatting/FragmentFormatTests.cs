using Trulic.Compiler.Ast;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>A fragment that code writes or quotes is laid out by the rules that lay out a module.</summary>
public class FragmentFormatTests
{
    /// <summary>In each module of the corpus as the module formatter writes it, each fragment that the
    /// formatter put on one line, spelled from its Ast and laid out alone, is the text of that line.</summary>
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

            void Check(string what, AstNode node, Func<string> laidOut)
            {
                if (map.IsDesugared(node) || map.NodeOf(node) is not { } syntax)
                    return;
                var written = syntax.ToString();
                if (written.Contains('\n', StringComparison.Ordinal))
                    return;
                counts[what] = counts.GetValueOrDefault(what) + 1;
                if (laidOut() is var text && text != written)
                    failures.Add($"{relative} {what}: `{text}` is written `{written}`");
            }

            var rows = new Dictionary<AstNode, bool>(ReferenceEqualityComparer.Instance);
            foreach (var declaration in module.Declarations)
            {
                var (blocks, function) = declaration switch
                {
                    FunctionDecl f => (f.VerifyBlocks, true),
                    _ => (FormatterCorpus.Walk(declaration).OfType<TransitionsBlock>().SelectMany(t => t.VerifyBlocks).ToList(), false),
                };
                foreach (var row in blocks.SelectMany(b => b.Assertions))
                    rows[row] = function;
            }

            foreach (var node in FormatterCorpus.Walk(module))
            {
                switch (node)
                {
                    case VerifyAssertion row when rows.TryGetValue(row, out var function):
                        Check("verify row", row, () => Formatter.FormatVerifyRow(AstFragmentText.VerifyRow(row, function), function));
                        break;
                    case MatchArm arm:
                        Check("arm", arm, () => Formatter.FormatMatchArm(AstFragmentText.MatchArm(arm)));
                        Check("pattern", arm.Pattern, () => Formatter.FormatPattern(AstFragmentText.Pattern(arm.Pattern)));
                        break;
                    case TableRow row:
                        Check("table row", row, () => Formatter.FormatTableRow(AstFragmentText.TableRow(row)));
                        foreach (var pattern in row.Patterns)
                            Check("pattern", pattern, () => Formatter.FormatPattern(AstFragmentText.Pattern(pattern)));
                        break;
                    case ReturnStatement { Value: var value }:
                        Check("expression", value, () => Formatter.FormatExpression(AstFragmentText.Expression(value)));
                        break;
                    case CheckClause check:
                        Check("expression", check.Condition, () => Formatter.FormatExpression(AstFragmentText.Expression(check.Condition)));
                        break;
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
        Assert.All(new[] { "verify row", "arm", "pattern", "table row", "expression" },
            what => Assert.True(counts.GetValueOrDefault(what) >= 100, $"only {counts.GetValueOrDefault(what)} {what} fragments"));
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
        Assert.Equal("Pay(Order.Draft) rejects E.Bad", Formatter.FormatVerifyRow("Pay( Order.Draft )  rejects E.Bad", function: false));
        Assert.Equal("[Paid { At: 1 }] from Draft is { S: 2 }", Formatter.FormatVerifyRow("[Paid{At:1}]  from Draft is {S:2}", function: false));
    }

    [Fact]
    public void Text_that_is_not_the_fragment_comes_back_as_it_is()
    {
        Assert.Equal("1 +", Formatter.FormatExpression("1 +"));
        Assert.Equal("1); return (2", Formatter.FormatExpression("1); return (2"));
        Assert.Equal("a // note", Formatter.FormatExpression("a // note"));
    }
}
