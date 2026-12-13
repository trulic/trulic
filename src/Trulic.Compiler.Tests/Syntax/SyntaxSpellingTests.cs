using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>The printer over the lossless tree spells each node as the formatter spells the Ast node of the
/// same syntax, so a reader that moves off the Ast quotes code the same way.</summary>
public class SyntaxSpellingTests
{
    [Fact]
    public void Every_written_node_spells_as_the_formatter_spells_its_ast_node()
    {
        var parity = new Parity();
        var modules = 0;
        foreach (var (name, source) in SyntaxTreeTests.Corpus())
        {
            var (module, _, tree) = TrulicParser.TryParseWithTree(source);
            if (module is null)
                continue;
            modules++;
            parity.Compare(name, module, tree);
        }
        Assert.True(modules > 200, $"only {modules} valid modules");
        foreach (var (name, source) in SyntaxViewTests.Constructs().Concat(Sources()))
        {
            var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);
            Assert.True(module is not null, name + ": " + string.Join("\n", diagnostics.Select(d => d.Message)));
            parity.Compare(name, module, tree);
        }

        Assert.True(parity.Mismatches.Count == 0, string.Join("\n", parity.Mismatches));
        Assert.True(parity.Written > 18000, $"only {parity.Written} written nodes compared");
        // Every kind the printer spells is compared.
        Assert.Equal(Enum.GetValues<SyntaxKind>().Where(SyntaxSpelling.Spells), parity.Kinds.Keys);
        // A part that the parser made up has no node of its own: it maps to the written node around it, which
        // spells the whole. A reader that holds such a part keeps the formatter until the Ast goes.
        Assert.Equal(
            [
                // `Circle c(r)` and `Box b { W: w }`: the case rebuilt around the payload after the binder.
                "CallExpr at BoundCasePattern",
                "ConstructExpr at BoundCasePattern",
                // The binder name of `Circle c`.
                "IdentifierExpr at BoundCasePattern",
                // The `_` subject of `> 0`.
                "IdentifierExpr at ComparisonPattern",
                // The read of `Zip` in `Zip: > "0"`.
                "IdentifierExpr at FieldComparisonExpectation",
                // The `_` case of a bare binder `n` in a match arm.
                "IdentifierExpr at NamePattern",
                // The `_` payload of `Some` without one.
                "IdentifierExpr at SomePattern",
                // The read of `Home.Zip` in `Home: { Zip: > "0" }`.
                "QualifiedIdentifierExpr at FieldComparisonExpectation",
            ],
            parity.Desugared.Keys);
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

    /// <summary>Compares the printer with the formatter, and counts what it compares and what differs.</summary>
    private sealed class Parity
    {
        public int Written { get; private set; }

        public SortedDictionary<SyntaxKind, int> Kinds { get; } = [];

        public SortedDictionary<string, string> Desugared { get; } = new(StringComparer.Ordinal);

        public List<string> Mismatches { get; } = [];

        public void Compare(string name, ModuleDecl module, SyntaxTree tree)
        {
            var map = tree.AstMap!;
            foreach (var node in tree.Root.DescendantNodes())
            {
                if (!SyntaxSpelling.Spells(node.Kind) || map.AstOf(Inner(node)) is not { } ast)
                    continue;
                Written++;
                Count(node.Kind);
                var (expected, actual) = (Formatted(ast), SyntaxSpelling.Spell(node));
                if (!string.Equals(expected, actual, StringComparison.Ordinal) && Mismatches.Count < 60)
                    Mismatches.Add($"{name}: {node.Kind} at {node.Location.Line}:{node.Location.Column} ({ast.GetType().Name}): expected `{expected}`, got `{actual}`");
            }

            foreach (var ast in SyntaxViewTests.Reachable(module))
            {
                if (!map.IsDesugared(ast) || map.NodeOf(ast) is not { } node || !SyntaxSpelling.Spells(node.Kind))
                    continue;
                var (expected, actual) = (Formatted(ast), SyntaxSpelling.Spell(node));
                if (string.Equals(expected, actual, StringComparison.Ordinal))
                    Count(node.Kind);
                else
                    Desugared.TryAdd($"{ast.GetType().Name} at {node.Kind}", $"{name}: `{expected}` / `{actual}`");
            }
        }

        private void Count(SyntaxKind kind) => Kinds[kind] = Kinds.TryGetValue(kind, out var count) ? count + 1 : 1;

        private static string Formatted(AstNode ast) => ast switch
        {
            TypeRef type => type.Format(),
            TagApplication tag => TrulicExpressionFormatter.FormatTag(tag),
            _ => TrulicExpressionFormatter.Format(ast),
        };

        // The Ast holds the node inside the parentheses.
        private static SyntaxNode Inner(SyntaxNode node)
        {
            while (node.Kind is SyntaxKind.ParenthesizedExpression or SyntaxKind.ParenthesizedPattern
                   && node.ChildNodes().FirstOrDefault() is { } inner)
                node = inner;
            return node;
        }
    }

    // Spellings that the corpus writes in one way only: trivia, extra parentheses and literal forms.
    private static IEnumerable<(string Name, string Source)> Sources()
    {
        yield return ("spacing", """
            module M

            shape Money {
              Amount: Decimal
            }

            union Wrap<T> {
              Held(Value: T),
            }

            pure Spaced(a: Integer, b: Integer, d: Decimal, s: String, xs: List<Integer>): Decimal {
              let x = ((a))+  b*(a -b) ;
              let y = - ( a + b ) ;
              let z = ! ( a > b ) && !(!(a == b));
              let t = a /* inline */ + /* more */ b; // trailing
              let u = (d * 2.50) rounded HalfUp to 02;
              let v = (d + 1.0) rounded HalfEven by 0.05;
              let w = ((d rounded Floor to 0)) rounded Ceiling to 1;
              let n = 1_000_000 + 0xFF + (1_0);
              let q = "say \"hi\"\n" + s;
              let l = xs.Select( e => (e + 1) * 2 ).Sum();
              let m = ( Money { Amount: d } ).Amount;
              let o = (Money {Amount: 1.0}) with {Amount: (d)};
              let p = [ 1 , ( 2 ) , 3 ];
              let k = Map<String, Integer> { ("a"): 1, ("b"): (2) };
              return (u + v + w) * (d - (d - 1.0));
            }

            pure Rounding(d: Decimal, m: Money): Decimal {
              let a = -(d rounded HalfUp to 2);
              let b = (-d) rounded HalfUp to 2;
              let c = (d rounded Floor to 0).Abs + (m with { Amount: d }).Amount;
              let e = d * 2.0 rounded Away to 1;
              let f = "tab\there" + "back\\slash";
              return Wrap<Decimal>.Held(a + b + c + e).Value;
            }
            """);
        yield return ("patterns", """
            module M

            union Shape {
              Circle(Radius: Integer),
              Box(W: Integer),
            }

            pure Pick(s: Shape): Integer {
              return match s {
                Circle(r) c => r,
                Box { W: w } b => w,
                Shape.Circle( /* r */ r ) => r,
                _ => 0,
              };
            }

            pure Sign(n: Integer, o: Option<Integer>): Integer {
              let a = match n {
                -1 => 1,
                - ( 2 ) => 2,
                >= 10 && < 20 || > 30 => 3,
                _ => 0,
              };
              return match o {
                Some ( x ) => x,
                Some => 1,
                None => a,
              };
            }
            """);
    }
}
