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
        // The printer spells each kind that a formatted Ast type is written as, and each kind is compared.
        Assert.Equal(PrintableKinds(), Enum.GetValues<SyntaxKind>().Where(SyntaxSpelling.Spells));
        Assert.Equal(PrintableKinds(), parity.Kinds.Keys);
        // A node of a printable kind that no Ast node, written or made up, maps to, by the kind of its parent.
        Assert.Equal(
            [
                // A transition source that names a case: the Ast keeps the name.
                "CasePattern in TransitionArrow",
                "CasePattern in TransitionSourceList",
                // `B: > 0` or `B: { … }` inside `A: { … }`: the Ast keeps only the predicate.
                "FieldExpectation in NestedFieldExpectation",
                // The parts of `-(1)`, which the Ast folds into one literal.
                "LiteralPattern in ParenthesizedPattern",
                // `A: { B: v }` with one item: the Ast keeps only the item.
                "NestedFieldExpectation in FieldExpectation",
                // The parentheses of `-(1)`.
                "ParenthesizedPattern in UnaryPattern",
                // `Box<Integer> b { … }`: the Ast keeps only the type.
                "TypeCasePattern in BoundCasePattern",
                // The type arguments of `Wrap<Integer>.Held h { … }`, which the made-up type drops.
                "TypeReference in TypeArgumentList",
                // The head `Account` of a `rejects Account.Bad` channel, which the Ast joins into one name.
                "TypeReference in TypeReference",
            ],
            parity.Uncompared.Keys);
        // A part that the parser made up maps to the written node around it, which spells the whole; the
        // spelling of each is pinned in Each_made_up_part_spells_apart_from_the_node_it_maps_to.
        Assert.Equal(MadeUpParts.Keys, parity.Desugared.Keys);
    }

    // The Ast types the formatter spells; it spells an `if`, a `match` and a `table` as a placeholder.
    private static readonly Type[] Formatted =
    [
        typeof(LiteralExpr), typeof(IdentifierExpr), typeof(ItExpr), typeof(QualifiedIdentifierExpr), typeof(BinaryExpr),
        typeof(UnaryExpr), typeof(RoundedExpr), typeof(CallExpr), typeof(MemberAccessExpr), typeof(IndexExpr),
        typeof(WithExpr), typeof(ConstructExpr), typeof(SomeExpr), typeof(NoneExpr), typeof(BindingPattern),
        typeof(TypeCasePattern), typeof(LambdaExpr), typeof(ListExpr), typeof(FieldAssignment),
        typeof(IndexedFieldAssignment), typeof(IfExpr), typeof(MatchExpr), typeof(TableExpr), typeof(TypeRef),
        typeof(TagApplication),
    ];

    private static IEnumerable<SyntaxKind> PrintableKinds()
    {
        Assert.All(Formatted, type => Assert.NotEmpty(AstSyntaxKinds.KindsOf(type)));
        return Formatted.SelectMany(AstSyntaxKinds.KindsOf)
            .Concat(
            [
                // Parentheses have no Ast record: they spell as what they hold.
                SyntaxKind.ParenthesizedExpression, SyntaxKind.ParenthesizedPattern,
                // The predicate of an `is { … }` item, which the parser builds from these.
                SyntaxKind.FieldExpectation, SyntaxKind.NestedFieldExpectation, SyntaxKind.FieldComparisonExpectation,
            ])
            .Distinct().Order();
    }

    // Each part that the parser made up and that spells apart from its node: the formatter's spelling, then the
    // printer's spelling of the node it maps to. A reader that holds such a part keeps the formatter until the
    // Ast goes.
    private static readonly SortedDictionary<string, string> MadeUpParts = new(StringComparer.Ordinal)
    {
        // The inner conjunctions of `F: { … }` with three items or more.
        ["BinaryExpr at NestedFieldExpectation"] = "`Home.Zip > \"0\" && Home.Zip == \"1\"` | `Home.Zip > \"0\" && Home.Zip == \"1\" && Home.Zip == \"2\"`",
        // The case rebuilt around the payload after the binder of `Circle c(r)` and `Box b { W: x }`.
        ["CallExpr at BoundCasePattern"] = "`Circle(r)` | `Circle c(r)`",
        ["ConstructExpr at BoundCasePattern"] = "`Box { W: x }` | `Box b { W: x }`, `Wrap.Held { Value: v }` | `Wrap.Held h { Value: v }`",
        // The binder name of a bound case.
        ["IdentifierExpr at BoundCasePattern"] = "`b` | `Box b { W: x }`, `c` | `Circle c(r)`, `h` | `Wrap.Held h { Value: v }`",
        // The `_` subject of `> 0`.
        ["IdentifierExpr at ComparisonPattern"] = "`_` | `_ > 0`",
        // The read of the field in `Total: > 0`.
        ["IdentifierExpr at FieldComparisonExpectation"] = "`Total` | `Total > 0`",
        // The `_` case of a bare binder `m` in a match arm.
        ["IdentifierExpr at NamePattern"] = "`_` | `m`",
        // The `_` payload of `Some` without one.
        ["IdentifierExpr at SomePattern"] = "`_` | `Some`",
        // The read of the field in `Home: { Zip: > "0" }`.
        ["QualifiedIdentifierExpr at FieldComparisonExpectation"] = "`Home.Zip` | `Home.Zip > \"0\"`",
        // The type of `Wrap<Integer>.Held h { Value: v }`, which drops the type arguments.
        ["TypeRef at CasePattern"] = "`Wrap.Held` | `Wrap<Integer>.Held`",
    };

    [Fact]
    public void Each_made_up_part_spells_apart_from_the_node_it_maps_to()
    {
        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(MadeUpSource);
        Assert.True(module is not null, string.Join("\n", diagnostics.Select(d => d.Message)));
        var parity = new Parity();
        parity.Compare("made up", module, tree);

        Assert.Empty(parity.Mismatches);
        Assert.Equal(MadeUpParts, parity.Desugared);
    }

    private const string MadeUpSource = """
        module M

        union Shape {
          Circle(Radius: Integer),
          Box(W: Integer),
        }

        union Wrap<T> {
          Held(Value: T),
        }

        pure Pick(s: Shape, w: Wrap<Integer>, n: Integer, o: Option<Integer>): Integer {
          let a = match s {
            Circle c(r) => r,
            Box b { W: x } => x,
            _ => 0,
          };
          let b = match w {
            Wrap<Integer>.Held h { Value: v } => v,
          };
          let c = match n {
            > 0 => 1,
            m => m,
          };
          return match o {
            Some => a + b + c,
            None => 0,
          };
        }

        pure Same(o: Order): Order
          verify "fields" {
            (o) is { Total: > 0, Home: { Zip: > "0", Zip: "1", Zip: "2" } }
          }
        {
          return o;
        }
        """;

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

    /// <summary>Compares the printer with the formatter, and counts what it compares and what differs.</summary>
    private sealed class Parity
    {
        public int Written { get; private set; }

        public SortedDictionary<SyntaxKind, int> Kinds { get; } = [];

        public SortedDictionary<string, string> Desugared { get; } = new(StringComparer.Ordinal);

        public SortedDictionary<string, int> Uncompared { get; } = new(StringComparer.Ordinal);

        public List<string> Mismatches { get; } = [];

        private readonly SortedDictionary<string, SortedSet<string>> _desugared = new(StringComparer.Ordinal);

        public void Compare(string name, ModuleDecl module, SyntaxTree tree)
        {
            var map = tree.AstMap!;
            var compared = new HashSet<SyntaxNode>();
            foreach (var node in tree.Root.DescendantNodes())
            {
                if (!SyntaxSpelling.Spells(node.Kind) || map.AstOf(Inner(node)) is not { } ast)
                    continue;
                compared.Add(node);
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
                compared.Add(node);
                var (expected, actual) = (Formatted(ast), SyntaxSpelling.Spell(node));
                if (string.Equals(expected, actual, StringComparison.Ordinal))
                {
                    Count(node.Kind);
                    continue;
                }
                var key = $"{ast.GetType().Name} at {node.Kind}";
                if (!_desugared.TryGetValue(key, out var spellings))
                    _desugared[key] = spellings = new(StringComparer.Ordinal);
                spellings.Add($"`{expected}` | `{actual}`");
                Desugared[key] = string.Join(", ", spellings);
            }

            foreach (var node in tree.Root.DescendantNodes())
            {
                if (SyntaxSpelling.Spells(node.Kind) && !compared.Contains(node))
                {
                    var key = $"{node.Kind} in {node.Parent?.Kind}";
                    Uncompared[key] = Uncompared.TryGetValue(key, out var count) ? count + 1 : 1;
                }
            }
        }

        private void Count(SyntaxKind kind) => Kinds[kind] = Kinds.TryGetValue(kind, out var count) ? count + 1 : 1;

        private static string Formatted(AstNode ast) => ast switch
        {
            TypeRef type => type.Format(),
            TagApplication tag => TrulicExpressionFormatter.FormatTag(tag),
            // A reader of an `is { … }` item quotes what it checks.
            VerifyPatternItem item => TrulicExpressionFormatter.Format(item.Predicate ?? item.Field),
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
        yield return ("made up", MadeUpSource);
        yield return ("expectations", """
            module M

            pure Same(o: Order): Order
              verify "fields" {
                (o) is { Home: { Zip: "0", City: "x" }, Home: { Zip: "0" }, Total: 0, Total: > 0 }
                (o) is { Home: { Zip: > "0" && < "9", City: "x" }, Home: { City: "x", Zip: > "0" || < "9" } }
                (o) is { A: { E: 3, B.C: { D: 1, F: 2 } }, A: { B: { D: 1, F: 2 }, E: 3 }, (Total > 0) }
                (o) is { Home: { Zip: > 9 || < 0 }, Home: { Addr: { Zip: > 9 || < 0 } } }
              }
            {
              return o;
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
