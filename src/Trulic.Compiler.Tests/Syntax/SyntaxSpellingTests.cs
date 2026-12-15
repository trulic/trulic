using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>The printer over the lossless tree spells each node cleanly into canonical one-line syntax
/// for diagnostics, hovers, and docs.</summary>
public class SyntaxSpellingTests
{
    [Fact]
    public void Every_spellable_node_in_the_corpus_spells_non_empty()
    {
        var modules = 0;
        var spelled = 0;
        var kinds = new HashSet<SyntaxKind>();
        foreach (var (name, source) in SyntaxTreeTests.Corpus())
        {
            var (module, _, tree) = TrulicParser.TryParseWithTree(source);
            if (module is null)
                continue;
            modules++;
            foreach (var node in tree.Root.DescendantNodes())
            {
                if (!SyntaxSpelling.Spells(node.Kind))
                    continue;
                spelled++;
                kinds.Add(node.Kind);
                var text = SyntaxSpelling.Spell(node);
                Assert.False(string.IsNullOrEmpty(text), $"{name}: {node.Kind} at {node.Location.Line}:{node.Location.Column}");
            }
        }
        Assert.True(modules > 200, $"only {modules} valid modules");
        Assert.True(spelled > 18000, $"only {spelled} written nodes spelled");
        Assert.NotEmpty(kinds);
    }

    [Theory]
    [InlineData("Circle(r) c", "Circle c(r)")]
    [InlineData("Box { W: w } b", "Box b { W: w }")]
    [InlineData("Wrap<Integer>.Held h { Value: v }", "Wrap.Held h { Value: v }")]
    [InlineData("> 0", "_ > 0")]
    [InlineData(">= 10 && < 20 || > 30", "_ >= 10 && _ < 20 || _ > 30")]
    [InlineData("-(2)", "-2")]
    [InlineData("Some", "Some")]
    [InlineData("Some(x)", "Some(x)")]
    [InlineData("None", "None")]
    public void Pattern_forms_spell_canonically(string pattern, string expected)
    {
        var match = (MatchExpressionSyntax)TrulicParser.ParseExpression($"match s {{ {pattern} => 1 }}");
        Assert.Equal(expected, SyntaxSpelling.Spell(match.Arms[0].Pattern));
    }

    [Theory]
    [InlineData("Home: { Zip: \"0\", City: \"x\" }", "Home.Zip == \"0\" && Home.City == \"x\"")]
    [InlineData("Home: { Zip: \"0\" }", "Home.Zip == \"0\"")]
    [InlineData("Home: { Zip: > \"0\" && < \"9\", City: \"x\" }", "Home.Zip > \"0\" && Home.Zip < \"9\" && Home.City == \"x\"")]
    [InlineData("Home: { City: \"x\", Zip: > \"0\" || < \"9\" }", "Home.City == \"x\" && (Home.Zip > \"0\" || Home.Zip < \"9\")")]
    [InlineData("A: { E: 3, B.C: { D: 1, F: 2 } }", "A.E == 3 && (A.B.C.D == 1 && A.B.C.F == 2)")]
    [InlineData("Total: 0", "Total: 0")]
    [InlineData("Total: > 0", "Total > 0")]
    [InlineData("(Total > 0)", "Total > 0")]
    [InlineData("Home: { Zip: > 9 || < 0 }", "Home.Zip > 9 || Home.Zip < 0")]
    [InlineData("Home: { Addr: { Zip: > 9 || < 0 } }", "Home.Addr.Zip > 9 || Home.Addr.Zip < 0")]
    public void A_field_expectation_spells_the_predicate_it_checks(string item, string spelled)
    {
        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(Expectation(item));
        Assert.True(module is not null, string.Join("\n", diagnostics.Select(d => d.Message)));

        Assert.Equal(spelled, SyntaxSpelling.Spell(First(tree.Root, SyntaxKind.FieldExpectation)));
    }

    [Theory]
    [InlineData("", "")]
    // Recovery closes the chain with its last operand missing.
    [InlineData(" + ]", " + ")]
    public void A_long_chain_spells_on_a_small_stack(string tail, string spelledTail)
    {
        const int terms = 20000;
        var tree = TrulicParser.ParseSyntaxTree(
            $"module M\n\npure F(): Integer {{\n  return {string.Join(" + ", Enumerable.Repeat("1", terms))}{tail};\n}}\n");
        var chain = First(tree.Root, SyntaxKind.BinaryExpression);

        string? spelled = null;
        var thread = new Thread(() => spelled = SyntaxSpelling.Spell(chain), 1 << 20);
        thread.Start();
        thread.Join();

        Assert.Equal(string.Join(" + ", Enumerable.Repeat("1", terms)) + spelledTail, spelled);
    }

    [Fact]
    public void A_field_comparison_chain_spells_in_work_linear_in_its_length() =>
        AssertLinear(
            1500,
            n => $"A.B: {{ C.D: {string.Join(" && ", Enumerable.Repeat("> 0", n))} }}",
            SyntaxKind.BinaryPattern,
            n => string.Join(" && ", Enumerable.Repeat("A.B.C.D > 0", n)));

    [Fact]
    public void A_deep_nested_field_expectation_spells_in_work_linear_in_its_depth() =>
        AssertLinear(
            1000,
            n => string.Concat(Enumerable.Repeat("A: { ", n)) + "Z: 0" + string.Concat(Enumerable.Repeat(" }", n)),
            SyntaxKind.FieldExpectation,
            n => string.Concat(Enumerable.Repeat("A.", n)) + "Z == 0");

    // Spelling an item twice the size allocates less than three times as much: linear work, not quadratic.
    private static void AssertLinear(int size, Func<int, string> item, SyntaxKind kind, Func<int, string> spelled)
    {
        long small = 0, large = 0;
        // The parser recurses into each nested expectation, so the test gives it a large stack.
        var thread = new Thread(() => (small, large) = (Allocated(size), Allocated(2 * size)), 256 << 20);
        thread.Start();
        thread.Join();

        Assert.True(large < 3 * small, $"{small} bytes at {size}, {large} bytes at {2 * size}");

        long Allocated(int n)
        {
            var node = First(TrulicParser.ParseSyntaxTree(Expectation(item(n))).Root, kind);
            SyntaxSpelling.Spell(node);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var text = SyntaxSpelling.Spell(node);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(spelled(n), text);
            return allocated;
        }
    }

    private static string Expectation(string item) =>
        $"module M\n\npure Same(o: Order): Order\n  verify \"v\" {{\n    (o) is {{ {item} }}\n  }}\n{{\n  return o;\n}}\n";

    // The first node of the kind, outermost first, found without recursion.
    private static SyntaxNode First(SyntaxNode root, SyntaxKind kind)
    {
        var queue = new Queue<SyntaxNode>([root]);
        while (queue.TryDequeue(out var node))
        {
            if (node.Kind == kind)
                return node;
            foreach (var child in node.ChildNodes())
                queue.Enqueue(child);
        }
        throw new InvalidOperationException($"no {kind}");
    }

    [Theory]
    [InlineData("( a+b )*c", "(a + b) * c")]
    [InlineData("a - (b - c)", "a - (b - c)")]
    [InlineData("(a - b) - c", "a - b - c")]
    [InlineData("a /* why */ + /* not */ b", "a + b")]
    [InlineData("1_000 + 0x0F", "1000 + 0x0F")]
    [InlineData("-(a + b).Abs", "-(a + b).Abs")]
    public void A_spelling_drops_trivia_and_writes_the_canonical_spaces_parentheses_and_literals(string written, string spelled)
    {
        var source = $"module M\n\npure F(a: Integer, b: Integer, c: Integer): Integer {{\n  return {written};\n}}\n";
        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);
        Assert.True(module is not null, string.Join("\n", diagnostics.Select(d => d.Message)));
        var value = tree.Root.DescendantNodes().First(n => n.Kind == SyntaxKind.ReturnStatement).ChildNodes().First();

        Assert.Equal(spelled, SyntaxSpelling.Spell(value));
    }

    [Fact]
    public void A_tree_with_parse_errors_spells_the_parts_that_were_written()
    {
        var tree = TrulicParser.ParseSyntaxTree("module M\n\npure F(a: Integer): Integer {\n  return F(a, ) + a.;\n}\n");
        Assert.NotEmpty(tree.Diagnostics);

        // The call drops its missing argument; recovery skips `+ a.` as an error.
        Assert.Equal(
            ["Integer", "Integer", "F(a)", "F", "a"],
            tree.Root.DescendantNodes().Where(n => SyntaxSpelling.Spells(n.Kind)).Select(SyntaxSpelling.Spell));
    }
}
