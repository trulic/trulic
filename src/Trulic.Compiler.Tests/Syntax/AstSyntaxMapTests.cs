using System.Collections;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>The link between a module's Ast and its lossless tree: every Ast node of a valid module maps to
/// the syntax node it was parsed from, or to the node the parser derived it from when it has none of its
/// own.</summary>
public class AstSyntaxMapTests
{
    [Fact]
    public void Every_ast_node_of_a_valid_module_maps_to_its_syntax_at_its_location()
    {
        var failures = new List<string>();
        var modules = 0;
        var written = 0;
        foreach (var (name, source) in SyntaxTreeTests.Corpus())
        {
            var (module, _, tree) = TrulicParser.TryParseWithTree(source);
            if (module is null)
                continue;
            modules++;
            var map = tree.AstMap!;
            foreach (var (node, _) in Reachable(module))
            {
                var type = node.GetType().Name;
                var syntax = map.NodeOf(node);
                if (syntax is null)
                {
                    failures.Add($"{name}: {type} at {At(node.Location)} maps to no node");
                    continue;
                }
                if (map.IsDesugared(node))
                    continue;
                written++;
                if (!ReferenceEquals(map.AstOf(syntax), node))
                    failures.Add($"{name}: {type} at {At(node.Location)} does not round-trip");
                if (!AstSyntaxKinds.Allows(node, syntax.Kind))
                    failures.Add($"{name}: {type} at {At(node.Location)} maps to {syntax.Kind}");
                if (!Equals(WrittenStart(syntax), node.Location))
                    failures.Add($"{name}: {type} at {At(node.Location)}, its {syntax.Kind} at {At(syntax.Location)}");
                if (node.End is { } end && !Equals(WrittenEnd(syntax), end))
                    failures.Add($"{name}: {type} ends at {At(end)}, its {syntax.Kind} at {At(syntax.EndLocation)}");
            }
        }
        Assert.True(modules > 200, $"only {modules} valid modules");
        Assert.True(written > 25000, $"only {written} written nodes");
        Assert.Empty(failures);
    }

    [Fact]
    public void The_desugared_nodes_of_the_corpus_are_the_known_set()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (_, source) in SyntaxTreeTests.Corpus())
        {
            var (module, _, tree) = TrulicParser.TryParseWithTree(source);
            if (module is null)
                continue;
            var map = tree.AstMap!;
            foreach (var (node, parent) in Reachable(module))
                if (map.IsDesugared(node))
                    found.Add($"{node.GetType().Name} in {parent!.GetType().Name}, from {map.NodeOf(node)!.Kind}");
        }

        Assert.Equal(
        [
            "BinaryExpr in VerifyPatternItem, from FieldComparisonExpectation", // `is { F: > 0 }` compares the field
            "BindingPattern in MatchArm, from NamePattern", // a bare name in an arm binds through a made-up `_` case
            "Block in IfStatement, from IfStatement", // `else if` wraps the inner `if` in a block
            "Block in ProjectionDecl, from ProjectionInit", // `init { … }` builds a made-up `_Init` record
            "ConstructExpr in Block, from ProjectionInit",
            "FieldAssignment in VerifyPatternItem, from FieldExpectation", // `is { F: v }`: item and field share one node
            "IdentifierExpr in BinaryExpr, from ComparisonPattern", // the made-up subject of a pattern such as `> 0`
            "IdentifierExpr in BinaryExpr, from FieldComparisonExpectation", // the made-up read of `F` in `F: > 0`
            "IdentifierExpr in BindingPattern, from BoundCasePattern", // the binder of `Circle c` is a token
            "IdentifierExpr in BindingPattern, from NamePattern", // the made-up `_` case
            "TypeRef in ConstructExpr, from ConstructFieldList", // a bare `{ F: v }` has a made-up empty type
            "TypeRef in ConstructExpr, from ProjectionInit",
        ],
        found.ToList());
    }

    [Fact]
    public void The_desugarings_the_corpus_does_not_hold_map_to_the_syntax_they_come_from()
    {
        const string declarations = """
            module M

            shape Address {
              City: String
              Zip: String
            }

            shape Customer {
              Home: Address
              Nick: Option<String>
            }

            union Shape {
              Circle(Radius: Integer),
              Box(W: Integer, H: Integer),
            }

            """;
        (string Source, string[] Desugared)[] cases =
        [
            ("pure F(s: Shape): Integer {\n  return match s {\n    Circle c(r) => r,\n    Box b { W: w, H: h } => w,\n  };\n}\n",
            [
                "CallExpr from BoundCasePattern", "ConstructExpr from BoundCasePattern", "IdentifierExpr from BoundCasePattern",
                "IdentifierExpr from BoundCasePattern", "TypeRef from CasePattern",
            ]),
            ("pure F(c: Customer): Integer {\n  return match c.Nick {\n    Some => 1,\n    None => 0,\n  };\n}\n",
            ["IdentifierExpr from SomePattern"]),
            ("pure F(c: Customer): String {\n  return match c {\n    Customer { Home.City: x, Home.Zip: z } => x,\n  };\n}\n",
            [
                "ConstructExpr from FieldPath", "FieldAssignment from FieldPath", "FieldAssignment from FieldPath",
                "FieldAssignment from FieldPath", "TypeRef from FieldPath",
            ]),
            ("pure F(c: Customer): Customer\n  verify \"nested\" {\n    (Customer { Home: Address { City: \"Oslo\", Zip: \"1\" }, Nick: None }) is { Home: { City: \"Oslo\", Zip: > \"0\" } }\n  }\n{\n  return c;\n}\n",
            [
                "BinaryExpr from FieldComparisonExpectation", "BinaryExpr from FieldExpectation", "BinaryExpr from NestedFieldExpectation",
                "QualifiedIdentifierExpr from FieldComparisonExpectation", "QualifiedIdentifierExpr from FieldPath",
            ]),
        ];

        foreach (var (body, expected) in cases)
        {
            var (module, _, tree) = TrulicParser.TryParseWithTree(declarations + body);
            var map = tree.AstMap!;
            var nodes = Reachable(module!).Select(e => e.Node).ToList();
            Assert.All(nodes, node => Assert.NotNull(map.NodeOf(node)));
            Assert.Equal(
                expected,
                nodes.Where(map.IsDesugared).Select(n => $"{n.GetType().Name} from {map.NodeOf(n)!.Kind}").OrderBy(d => d, StringComparer.Ordinal));
        }
    }

    [Fact]
    public void Every_node_of_a_long_chain_maps_with_a_parenthesized_head_or_nested_field_expectations()
    {
        const int terms = 3200;
        var parenthesized = "module M\n\npure F(x: Boolean): Boolean {\n  return (x)" + string.Concat(Enumerable.Repeat(" || x", terms - 1)) + ";\n}\n";
        var nested = "module M\n\nshape A {\n  C: String\n}\n\nshape H {\n  Home: A\n}\n\npure F(h: H): H\n  verify \"v\" {\n    (H { Home: A { C: \"a\" } }) is { Home: { "
            + string.Join(", ", Enumerable.Repeat("C: \"a\"", terms)) + " } }\n  }\n{\n  return h;\n}\n";

        foreach (var (source, written, desugared) in new[] { (parenthesized, terms - 1, 0), (nested, 0, terms - 1) })
        {
            var (module, _, tree) = TrulicParser.TryParseWithTree(source);
            var map = tree.AstMap!;
            var chain = Reachable(module!).Select(e => e.Node).OfType<BinaryExpr>().Where(b => b.Operator is "||" or "&&").ToList();
            Assert.All(Reachable(module!), e => Assert.NotNull(map.NodeOf(e.Node)));
            Assert.Equal((written, desugared), (chain.Count(b => !map.IsDesugared(b)), chain.Count(map.IsDesugared)));
            Assert.All(chain.Where(b => !map.IsDesugared(b)), b => Assert.Same(b, map.AstOf(map.NodeOf(b)!)));
        }
    }

    [Fact]
    public void A_dotted_field_in_a_record_pattern_maps_as_written_and_its_split_is_desugared()
    {
        const string source = """
            module M

            shape Address {
              City: String
            }

            shape Customer {
              Home: Address
            }

            pure CityOf(c: Customer): String {
              return match c {
                Customer { Home.City: city } => city,
              };
            }
            """;
        var (module, _, tree) = TrulicParser.TryParseWithTree(source.Replace("\r\n", "\n"));
        var map = tree.AstMap!;

        var record = Reachable(module!).Select(e => e.Node).OfType<ConstructExpr>().Single(c => !c.FromPath);
        var dotted = Assert.Single(record.WrittenAssignments!);
        Assert.Equal(["Home", "City"], dotted.Path);
        Assert.False(map.IsDesugared(dotted));
        Assert.Equal(SyntaxKind.FieldPattern, map.NodeOf(dotted)!.Kind);
        Assert.Equal("Home.City: city", map.NodeOf(dotted)!.ToString());

        var split = Assert.Single(record.Assignments);
        Assert.Equal(["Home"], split.Path);
        var through = Assert.IsType<ConstructExpr>(split.Value);
        var tail = Assert.Single(through.Assignments);
        Assert.Equal(
            [(nameof(FieldAssignment), SyntaxKind.FieldPattern), (nameof(ConstructExpr), SyntaxKind.FieldPath), (nameof(FieldAssignment), SyntaxKind.FieldPath)],
            new AstNode[] { split, through, tail }.Select(n => (n.GetType().Name, map.NodeOf(n)!.Kind)));
        Assert.All(new AstNode[] { split, through, tail }, n => Assert.True(map.IsDesugared(n)));
        Assert.Same(tail.Value, dotted.Value);
        Assert.False(map.IsDesugared(tail.Value));
        Assert.Equal(SyntaxKind.NamePattern, map.NodeOf(tail.Value)!.Kind);
    }

    [Fact]
    public void A_source_with_a_parse_error_has_no_map()
    {
        var (module, _, tree) = TrulicParser.TryParseWithTree("module M\n\nshape A {\n  Id String\n}\n");

        Assert.Null(module);
        Assert.Null(tree.AstMap);
    }

    [Fact]
    public void A_tree_parsed_without_its_module_has_no_map()
    {
        Assert.Null(SyntaxTree.Parse("module M\n\npure F(): Integer {\n  return 1;\n}\n").AstMap);
    }

    [Fact]
    public void A_signed_literal_pattern_maps_as_written_with_or_without_parentheses()
    {
        const string source = "module M\n\npure F(n: Integer): Integer {\n  return match n {\n    -1 => 4,\n    -(1) => 5,\n    _ => 0,\n  };\n}\n";
        var (module, _, tree) = TrulicParser.TryParseWithTree(source);
        var map = tree.AstMap!;

        var signed = Reachable(module!).Select(e => e.Node).OfType<LiteralExpr>().Where(l => l.RawValue == "-1")
            .OrderBy(l => l.Location.Line).ToList();
        Assert.Equal(
            [("-1", SyntaxKind.LiteralPattern), ("-(1)", SyntaxKind.UnaryPattern)],
            signed.Select(l => (map.NodeOf(l)!.ToString(), map.NodeOf(l)!.Kind)));
        Assert.All(signed, l => Assert.Same(l, map.AstOf(map.NodeOf(l)!)));
    }

    [Fact]
    public void An_ast_node_that_matches_no_syntax_and_no_known_desugaring_is_unmapped()
    {
        var (module, _, tree) = TrulicParser.TryParseWithTree("module M\n\npure F(): Integer {\n  return 1;\n}\n");
        var function = (FunctionDecl)module!.Declarations[0];
        var moved = function with { Location = new SourceLocation(1, 8) };
        var map = AstSyntaxMap.Build(module with { Declarations = [moved] }, tree);

        Assert.Null(map.NodeOf(moved));
        Assert.False(map.IsDesugared(moved));
        Assert.Equal(SyntaxKind.Block, map.NodeOf(moved.Body!)!.Kind);
    }

    [Fact]
    public void Threads_that_walk_a_fresh_tree_and_read_its_map_see_the_same_nodes()
    {
        var source = "module M\n\n" + string.Concat(Enumerable.Range(0, 300).Select(i => $"pure F{i}(x: Integer): Integer {{\n  return x + {i};\n}}\n\n"));
        for (var round = 0; round < 20; round++)
        {
            var (module, _, tree) = TrulicParser.TryParseWithTree(source);
            using var start = new Barrier(8);
            var walks = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
            {
                start.SignalAndWait();
                return i % 2 == 0
                    ? tree.Root.DescendantNodes().Where(n => n.Kind == SyntaxKind.FunctionDeclaration).ToList()
                    : tree.AstMap!.NodeOf(module!.Declarations[^1]) is { } node ? [node] : [];
            })).ToArray();
            Task.WaitAll(walks);

            var map = tree.AstMap!;
            var declarations = tree.Root.DescendantNodes().Where(n => n.Kind == SyntaxKind.FunctionDeclaration).ToList();
            Assert.Equal(module!.Declarations, declarations.Select(map.AstOf));
            foreach (var walked in walks.Where((_, i) => i % 2 == 0))
                Assert.Equal(declarations, walked.Result);
        }
    }

    // Where the Ast puts a node's location: after the doc comment and the tags the node starts with, and
    // inside the parentheses on the left edge of an expression.
    private static SourceLocation WrittenStart(SyntaxNode syntax)
    {
        var children = syntax.Children;
        var i = 0;
        while (i < children.Count && children[i] is SyntaxNode { Kind: SyntaxKind.DocComment or SyntaxKind.TagApplication })
        {
            i++;
            while (i < children.Count && children[i] is SyntaxToken { Kind: TokenKind.Newline })
                i++;
        }
        var first = children[i];
        while (first is SyntaxNode node)
            first = node.Kind == SyntaxKind.ParenthesizedExpression ? node.Children[1] : node.Children[0];
        return first.Location;
    }

    // Where the Ast puts a node's end: before the `;` of a statement, and one column past the end of the
    // line that the closing line break of a declaration or a doc comment ends.
    private static SourceLocation WrittenEnd(SyntaxNode syntax)
    {
        var last = syntax.LastToken()!;
        if (last.Kind == TokenKind.Newline)
            return new SourceLocation(last.Location.Line, last.Location.Column + 1);
        if (last.Kind == TokenKind.Semicolon)
            return syntax.DescendantTokens().Reverse().Skip(1).First().EndLocation;
        return last.EndLocation;
    }

    private static string At(SourceLocation location) => $"{location.Line}:{location.Column}";

    /// <summary>Every Ast node reachable from <paramref name="root"/> through a property, with the node it
    /// was reached from.</summary>
    private static IEnumerable<(AstNode Node, AstNode? Parent)> Reachable(AstNode root)
    {
        var seen = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        var stack = new Stack<(AstNode, AstNode?)>();
        stack.Push((root, null));
        while (stack.Count > 0)
        {
            var (node, parent) = stack.Pop();
            if (!seen.Add(node))
                continue;
            yield return (node, parent);
            foreach (var property in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (!property.CanWrite || property.GetIndexParameters().Length > 0)
                    continue;
                switch (property.GetValue(node))
                {
                    case AstNode child:
                        stack.Push((child, node));
                        break;
                    case IEnumerable items and not string:
                        foreach (var item in items)
                            if (item is AstNode child)
                                stack.Push((child, node));
                        break;
                }
            }
        }
    }
}
