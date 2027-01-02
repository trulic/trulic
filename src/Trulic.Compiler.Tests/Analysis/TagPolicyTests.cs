using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class TagPolicyTests
{
    [Theory]
    [InlineData("Tree", "Log(s)")]
    [InlineData("List<Tree>", "s.sum(n => Log(n))")]
    [InlineData("Option<Tree>", "match s { Some(n) => Log(n), None => 0 }")]
    public void StructuralFoldKeepsTheTagOnAChildField(string slot, string result)
    {
        AssertProhibited($$"""
            module App
            tag Analytics
            tag Contact propagates blocks [Analytics]
            union Tree { Leaf(Size: Integer), More(@Contact Child: {{slot}}) }
            private pure Log(n: @Analytics Integer): Integer { return n }
            pure Track(t: Tree): Integer {
              return fold t { Leaf(n) => n, More(s) => {{result}} }
            }
            """, (7, "Log.n"));
    }

    [Theory]
    [InlineData("Tree", "More(leaf)")]
    [InlineData("List<Tree>", "More([leaf])")]
    [InlineData("Option<Tree>", "More(Some(leaf))")]
    public void StructuralFoldKeepsLeafFieldsSeparateAtEveryDepth(string slot, string tree)
    {
        AssertProhibited($$"""
            module App
            tag Analytics
            tag Contact propagates blocks [Analytics]
            union Tree { Leaf(Size: Integer, Code: Integer), More(Child: {{slot}}) }
            private pure Log(n: @Analytics Integer): Integer { return n }
            pure Track(secret: @Contact Integer): Integer {
              let leaf = Leaf { Size: secret, Code: 1 }
              return fold {{tree}} {
                Leaf { Size: n, Code: c } =>
                  Log(n) +
                  Log(c)
                More(_) => 0
              }
            }
            """, (10, "Log.n"));
    }

    [Theory]
    [InlineData("Tree")]
    [InlineData("List<Tree>")]
    [InlineData("Option<Tree>")]
    public void StructuralFoldProtectsLeafReadsBelowAnAnnotatedField(string slot)
    {
        AssertProhibited($$"""
            module App
            tag Analytics
            tag Contact propagates blocks [Analytics]
            union Tree { Leaf(Size: Integer), More(@Contact Child: {{slot}}) }
            private pure Log(n: @Analytics Integer): Integer { return n }
            pure Track(t: Tree): Integer {
              return fold t { Leaf(n) => Log(n), More(_) => 1 }
            }
            pure Single(n: Integer): Integer {
              let leaf = Leaf(n)
              return fold leaf { Leaf(s) => Log(s), More(_) => 1 }
            }
            """, (7, "Log.n"));
    }

    [Fact]
    public void StructuralFoldOnlyInheritsTagsFromCasesThatCanReachTheLeaf()
    {
        AssertProhibited("""
            module App
            tag Analytics
            tag Contact propagates blocks [Analytics]
            union Tree { Leaf(Size: Integer), Wrap(Child: Tree), More(@Contact Child: Tree) }
            private pure Log(n: @Analytics Integer): Integer { return n }
            pure Single(n: Integer): Integer {
              let leaf = Leaf(n)
              let tree = Wrap(leaf)
              return fold tree { Leaf(s) => Log(s), Wrap(j) => j, More(_) => 1 }
            }
            pure Protected(n: Integer): Integer {
              let leaf = Leaf(n)
              let tree = Wrap(More(leaf))
              return fold tree { Leaf(s) => Log(s), Wrap(j) => j, More(_) => 1 }
            }
            """, (14, "Log.n"));
    }

    [Fact]
    public void StructuralFoldDistinguishesTheSameFieldInDifferentCases()
    {
        AssertProhibited("""
            module App
            tag Analytics
            tag Contact propagates blocks [Analytics]
            union Tree { Leaf(Value: Integer), Other(Value: Integer), More(Value: Tree) }
            private pure Log(n: @Analytics Integer): Integer { return n }
            pure Track(secret: @Contact Integer): Integer {
              return fold More(Leaf(secret)) {
                Leaf(_) => 0
                Other(n) => Log(n)
                More(s) => Log(s)
              }
            }
            """);
    }

    [Fact]
    public void StructuralFoldTracksAValueInANestedConstructor()
    {
        AssertProhibited("""
            module App
            tag Analytics
            tag Contact propagates blocks [Analytics]
            union Tree { Leaf(Size: Integer), More(Child: Tree) }
            private pure Log(n: @Analytics Integer): Integer { return n }
            pure Track(secret: @Contact Integer): Integer {
              return fold More(Leaf(secret)) { Leaf(n) => n, More(s) => Log(s) }
            }
            pure Count(secret: @Contact Integer): Integer {
              return fold More(Leaf(secret)) { Leaf(_) => 1, More(s) => Log(s) }
            }
            """, (7, "Log.n"));
    }

    [Fact]
    public void StructuralFoldReadsTheSameFieldBelowTheRoot()
    {
        AssertProhibited("""
            module App
            tag Analytics
            tag Contact propagates blocks [Analytics]
            union Tree { Leaf(Size: Integer), More(Child: Tree) }
            private pure Log(n: @Analytics Integer): Integer { return n }
            pure Track(secret: @Contact Integer): Integer {
              return fold More(Leaf(secret)) { Leaf(n) => Log(n), More(s) => s }
            }
            pure Local(secret: @Contact Integer): Integer {
              let tree = More(Leaf(secret))
              return fold tree { Leaf(n) => Log(n), More(s) => s }
            }
            pure Read(t: Tree): Integer {
              return fold t { Leaf(n) => n, More(s) => s }
            }
            pure Call(secret: @Contact Integer): Integer { return Log(Read(More(Leaf(secret)))) }
            shape Folder { @Contact Parts: List<Folder> }
            pure Count(t: Folder): Integer {
              return fold t { Folder { Parts: ps } => 1 + Log(ps.sum(p => p)) }
            }
            """, (7, "Log.n"), (11, "Log.n"), (16, "Log.n"), (19, "Log.n"));
    }

    [Fact]
    public void StructuralFoldReadsAnUpdatedRootAndItsNewChildren()
    {
        AssertProhibited("""
            module App
            tag Analytics
            tag Contact propagates blocks [Analytics]
            shape Tree { Label: String, Parts: List<Tree> }
            private pure Log(label: @Analytics String): String { return label }
            pure Direct(tree: Tree, email: @Contact String): String {
              return fold (tree with { Label: email }) { Tree { Label: s } => Log(s) }
            }
            pure Update(tree: Tree, email: @Contact String): String {
              return fold (tree with { Parts: [Tree { Label: email, Parts: [] }] }) { Tree { Label: s } => Log(s) }
            }
            pure Index(tree: Tree, email: @Contact String): String {
              return fold (tree with { Parts[0].Parts[1].Label: email }) { Tree { Label: s } => Log(s) }
            }
            shape Box { Root: Tree }
            pure Nested(box: Box, email: @Contact String): String {
              return fold (box with { Root.Label: email }).Root { Tree { Label: s } => Log(s) }
            }
            pure Keep(email: @Contact String): String {
              let box = Box { Root: Tree { Label: "", Parts: [Tree { Label: email, Parts: [] }] } }
              return fold (box with { Root.Label: "new" }).Root { Tree { Label: s } => Log(s) }
            }
            """, (7, "Log.label"), (10, "Log.label"), (13, "Log.label"), (17, "Log.label"), (21, "Log.label"));
    }

    [Fact]
    public void StructuralFoldTracksTheFieldsOfAUnionPayload()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module App
            tag Contact propagates
            shape Box { @Contact Email: String }
            union Tree { Leaf(Data: Box), More(Child: Tree) }
            shape Out { Val: Box }
            pure Read(t: Tree): Out {
              return fold t {
                Leaf(b) => Out { Val: b }
                More(o) => o
              }
              verify "read" { (More(Leaf(Box { Email: "a" }))) == Out { Val: Box { Email: "a" } } }
            }
            """)]);
        Assert.Equal([("TRULIC2023", 8)], analysis.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .Select(d => (d.Code, d.Location.Line)));
    }

    [Theory]
    [InlineData("[ps].Flatten.sum(_ => 1)")]
    [InlineData("ps.sum(_ => 1)")]
    [InlineData("ps.map(_ => 1).Length")]
    [InlineData("ps.fold(0, (a, _) => a + 1)")]
    [InlineData("ps.fold(Box { N: 0 }, (a, _) => Box { N: a.N + 1 }).N")]
    public void StructuralFoldProtectsACountEvenWhenTheCallbackIgnoresEachChild(string count)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module App
            tag Secret propagates
            tag Public
            shape Tree { @Secret Parts: List<Tree> }
            shape Box { N: Integer }
            pure Read(t: Tree): @Public Integer {
              return fold t { Tree { Parts: ps } => {{count}} }
              verify "read" { (Tree { Parts: [Tree { Parts: [] }] }) == 1 }
            }
            """)]);
        Assert.Equal([("TRULIC2046", 7)], analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Location.Line)));
    }

    [Theory]
    [InlineData("Set<Integer> { n, 0 }.Values.Length")]
    [InlineData("Set<Integer> { 0 }.add(n).Values.Length")]
    [InlineData("Set<Integer> { 0 }.remove(n).Values.Length")]
    [InlineData("Set<Integer> { 0 }.union(Set<Integer> { n }).Values.Length")]
    [InlineData("Set<Integer> { 0 }.intersect(Set<Integer> { n }).Values.Length")]
    [InlineData("Set<Integer> { 0 }.except(Set<Integer> { n }).Values.Length")]
    [InlineData("[1, 2].take(n).sum(_ => 1)")]
    [InlineData("[1, 2].drop(n).Length")]
    [InlineData("[n, 0].Distinct.map(_ => 1).Length")]
    [InlineData("[n, 0].groupBy(x => x).Values.fold(0, (a, _) => a + 1)")]
    [InlineData("[1, 2].filter(x => x == n).sum(_ => 1)")]
    public void StructuralFoldTracksTheValuesThatDetermineACount(string count)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Tree { Parts: List<Tree> }
            private pure Show(x: @Analytics Integer): Integer { return x }
            pure Count(t: Tree, n: @Contact Integer): Integer {
              return fold t { Tree { Parts: _ } => Show({{count}}) }
            }
            pure Fixed(t: Tree, n: @Contact Integer): Integer {
              return fold t { Tree { Parts: _ } => Show([n, 0].map(x => x).Length) + Show(Set<Integer> { n }.Values.Length) }
            }
            """, (7, "Show.x"));
    }

    [Theory]
    [InlineData("Set<Key> { k, k with { Id: ps.Length } }.Values.Length")]
    [InlineData("Set<Key> { k, Key { Id: ps.Length } }.Length")]
    [InlineData("Map<Integer, Integer> { ps.Length: 1, 0: 2 }.Length")]
    [InlineData("(bag with { Named[ps.Length]: 1 }).Named.Length")]
    [InlineData("match [ps.Length, 0].groupBy(x => x).get(0) { Some(g) => g.Length, None => 0 }")]
    [InlineData("match [ps.Length, 0].groupBy(x => x).Values.get(0) { Some(g) => g.Length, None => 0 }")]
    [InlineData("match [ps.Length, 0].groupBy(x => x).Entries.get(0) { Some(e) => e.Value.Length, None => 0 }")]
    [InlineData("[1, 2].take(ps.Length).count(_ => true)")]
    [InlineData("[0, 1].set([0].take(ps.Length).Length, 0).count(x => x == 0)")]
    [InlineData("[Map<Integer, Integer> { ps.Length: 0, 0: 1 }.Values, [1]].Distinct.Length")]
    [InlineData("[[1, 2].take(ps.Length), [1]].Distinct.Length")]
    public void StructuralFoldKeepsTheChildCountThroughKeysAndNestedLists(string count)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Tree { @Contact Parts: List<Tree> }
            shape Bag { Named: Map<Integer, Integer> }
            private pure Show(x: @Analytics Integer): Integer { return x }
            shape Key { Id: Integer }
            pure Count(t: Tree, bag: Bag, k: Key): Integer {
              return fold t { Tree { Parts: ps } => Show({{count}}) }
            }
            pure Fixed(t: Tree, bag: Bag): Integer {
              return fold t { Tree { Parts: ps } =>
                Show(Map<Integer, Integer> { 0: ps.Length, 1: 1 }.Length) +
                Show((bag with { Named[0]: ps.Length }).Named.Length) +
                Show([0, 1].set([0].take(ps.Length).Length, 0).Length)
              }
            }
            """, (9, "Show.x"));
    }

    [Theory]
    [InlineData("[0, 1].set([0].take(ps.Length).Length, 0).any(x => x == 1)")]
    [InlineData("[0, 1].set([0].take(ps.Length).Length, 0).all(x => x == 0)")]
    [InlineData("[0, 1].groupBy(x => x * ps.Length).get(0) == Some([0])")]
    public void StructuralFoldKeepsTheChildCountWhenComparingTheElements(string comparison)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Tree { @Contact Parts: List<Tree> }
            private pure Show(x: @Analytics Boolean): Integer { return x ? 1 : 0 }
            pure Count(t: Tree): Integer {
              return fold t { Tree { Parts: ps } => Show({{comparison}}) }
            }
            """, (7, "Show.x"));
    }

    [Fact]
    public void StructuralFoldKeepsTheCountWhenAPredicateIgnoresEachElement()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Tree { @Contact Parts: List<Tree> }
            private pure Show(x: @Analytics Boolean): Integer { return x ? 1 : 0 }
            pure Count(t: Tree): Integer {
              return fold t { Tree { Parts: ps } =>
                Show([1].take(ps.Length).any(_ => true)) +
                Show([1].take(ps.Length).all(_ => false))
              }
            }
            """, (8, "Show.x"), (9, "Show.x"));
    }

    [Fact]
    public void StructuralFoldCountsTheListThatSuppliedTheChildren()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Tree { Parts: List<Tree> }
            private pure Show(x: @Analytics Integer): Integer { return x }
            private pure Build(xs: List<Integer>): Tree {
              return Tree { Parts: xs.map(_ => Tree { Parts: [] }) }
            }
            pure Count(xs: @Contact List<Integer>): Integer {
              return fold Build(xs) { Tree { Parts: ps } => Show(ps.sum(_ => 1)) }
            }
            pure Update(t: Tree, xs: @Contact List<Integer>): Integer {
              return fold (t with { Parts: xs.map(_ => t) }) { Tree { Parts: ps } => Show(ps.sum(_ => 1)) }
            }
            pure Fixed(n: @Contact Integer): Integer {
              return fold Build([n]) { Tree { Parts: ps } => Show(ps.sum(_ => 1)) }
            }
            """, (10, "Show.x"), (13, "Show.x"));
    }

    [Fact]
    public void StructuralFoldProjectsTheSelectedFieldAcrossCollectionFolds()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module App
            tag Contact propagates
            tag Public
            shape Tree { Label: String, Other: String, Parts: List<Tree> }
            pure Read(email: @Contact String): @Public String {
              let tree = [1].fold(Tree { Label: "", Other: email, Parts: [] },
                (a, _) => Tree { Label: a.Other, Other: "", Parts: [] })
              return fold tree { Tree { Label: s } => s }
              verify "read" { ("private") == "private" }
            }
            shape Box { @Contact Email: String, Id: String }
            union Group { Leaf(Data: Box), More(Child: Group) }
            pure Id(t: Group): @Public String {
              return fold t { Leaf(b) => b.Id, More(o) => o }
              verify "read" { (More(Leaf(Box { Email: "a", Id: "b" }))) == "b" }
            }
            """)]);
        Assert.Equal([("TRULIC2046", 8)], analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Location.Line)));
    }

    [Fact]
    public void StructuralFoldChecksTheReturnContractOnFieldsOfALocalTree()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module App
            tag Contact propagates
            tag Public
            shape Tree { Label: String, Parts: List<Tree> }
            pure Read(email: @Contact String): @Public String {
              let tree = Tree { Label: email, Parts: [] }
              return fold tree { Tree { Label: s } => s }
              verify "read" { ("private") == "private" }
            }
            pure Count(email: @Contact String): @Public Integer {
              let tree = Tree { Label: email, Parts: [] }
              return fold tree { Tree { Parts: ps } => 1 + ps.sum(n => n) }
              verify "count" { ("private") == 1 }
            }
            """)]);
        Assert.Equal([("TRULIC2046", 7)], analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Location.Line)));
    }

    [Fact]
    public void StructuralFoldDoesNotWarnAboutAnUnreadField()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module App
            tag Contact propagates
            shape Folder { @Contact Owner: String, Parts: List<Folder> }
            shape Out { Depth: Integer }
            pure Count(t: Folder): Out {
              return fold t { Folder { Parts: ps } => Out { Depth: 1 + ps.sum(p => p.Depth) } }
              verify "empty" { (Folder { Owner: "root", Parts: [] }) == Out { Depth: 1 } }
            }
            """)]);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
    }

    [Fact]
    public void StructuralFoldChildResultsCarryOnlyTheTagsThatReachThem()
    {
        AssertProhibited("""
            module App
            tag Analytics
            tag Contact propagates blocks [Analytics]
            union Tree { Leaf(@Contact Email: String), More(Child: Tree) }
            shape Folder { @Contact Owner: String, Parts: List<Folder> }
            private pure Log(label: @Analytics String): String { return label }
            private pure Metric(n: @Analytics Integer): Integer { return n }
            pure Track(t: Tree): String {
              return fold t { Leaf(e) => e, More(s) => Log(s) }
            }
            pure Count(t: Folder): Integer {
              return fold t { Folder { Parts: ps } => 1 + Metric(ps.sum(p => p)) }
            }
            shape Pair { Left: String, Right: String }
            pure Shift(t: Tree): Pair {
              return fold t {
                Leaf(e) => Pair { Left: e, Right: "" }
                More(p) => Pair { Left: Log(p.Right), Right: p.Left }
              }
            }
            pure Separate(t: Tree): Pair {
              return fold t {
                Leaf(e) => Pair { Left: e, Right: "" }
                More(p) => Pair { Left: p.Left, Right: Log(p.Right) }
              }
            }
            """, (9, "Log.label"), (18, "Log.label"));
    }

    [Fact]
    public void ProtectionFollowsTheDeclaration()
    {
        var modules = new[] { "Secret", "Contact", "Contact", "Other" }.Select((name, i) =>
            TrulicParser.Parse($$"""
                module Test.M{{i}}
                tag {{name}} {{(i == 2 ? "redacts" : "")}}
                @{{name}}
                pure Check(x: Integer): Boolean { return x > 42 }
                """)).ToArray();
        var bound = HirBinder.Bind(modules);
        Assert.Equal(["Test.M2.Check"], DocRedaction.ForBoundModules(bound).Implementations.Order());
    }

    [Fact]
    public void AnImportedTagProtectsADecision()
    {
        var result = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Policy\ntag PrivateRule redacts"),
            TrulicParser.Parse("""
                module Orders [#Fee]
                import Policy { PrivateRule }
                @PrivateRule
                [#Fee]: "Charge?"
                """)]);
        Assert.Empty(result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.True(Assert.Single(result.Decisions.Entries).Restricted);
    }

    [Theory]
    [InlineData("", "TRULIC2047")]
    [InlineData("tag Secret", "TRULIC2233")]
    public void InvalidDecisionTagsKeepTheQuestionPrivate(string declaration, string code)
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Policy [#Fee]
            {{declaration}}
            @Secret
            [#Fee]: "Charge?"
            """)]);
        var failure = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal((code, 3), (failure.Code, failure.Location.Line));
        Assert.True(Assert.Single(result.Decisions.Entries).Restricted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PropagationAndRedactionAreIndependent(bool import)
    {
        const string tags = """
            tag Secret
            tag PII propagates
            tag Local redacts
            tag Contact propagates redacts
            """;
        var module = TrulicParser.Parse($$"""
            module App
            {{(import ? "import Policy" : tags)}}
            shape Log { Label: String }
            pure Show(s: @Secret String, p: @PII String, l: @Local String, c: @Contact String): Log {
                return Log { Label: s + p + l + c }
            }
            """);
        ParsedModule[] modules = import ? [TrulicParser.Parse("module Policy\n" + tags), module] : [module];
        var bound = HirBinder.Bind(modules);
        var app = bound.Single(m => m.Name == "App");
        var function = app.DeclarationsOf<BoundFunctionDecl>().Single();
        Assert.Equal(["c", "l"], DocRowDisclosure.RedactingParameters(function, DocRedaction.ForBoundModules(bound).Tags).Order());
        Assert.Equal([
            "Propagating tag '@Contact' on data flows into field 'Label' of 'Log' which is not tagged with '@Contact'",
            "Propagating tag '@PII' on data flows into field 'Label' of 'Log' which is not tagged with '@PII'"
        ], TaintAnalyzer.Analyze(app).Select(d => d.Message));
    }

    [Fact]
    public void CheckEventPayloadsAndNestedHelperArguments()
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Analytics
            tag Contact propagates blocks [Public]
            tag Public
            union Metric { Viewed(@Public Label: String) }
            shape Pair { Left: String, Right: String }
            pure Forward(p: Pair): Metric { return Metric.Viewed(p.Left) }
            pure Read(x: @Contact String): Metric { return Forward(Pair { Left: x, Right: "ok" }) }
            pure Skip(x: @Contact String): Metric { return Forward(Pair { Left: "ok", Right: x }) }
            pure Named(x: @Contact String): Metric { return Metric.Viewed { Label: x } }
            pure Emit(x: @Contact String): Boolean {
                emit Metric.Viewed(x)
                return true
            }
            """)]);
        Assert.Equal([7, 9, 11], result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3001")
            .Select(d =>
            {
                Assert.Equal(("TRULIC2235", "Tag '@Contact' blocks flow to '@Public' on 'Metric.Viewed.Label'."), (d.Code, d.Message));
                return d.Location.Line;
            }).Order());
    }

    [Theory]
    [InlineData("let q = _c with { Email: x }", "q")]
    [InlineData("let q = Build(x)", "q")]
    [InlineData("", "Build(x)")]
    [InlineData("let q = match x == \"\" { true => _c, false => Build(x) }", "q")]
    public void ProjectedRecordsKeepIndependentFieldsApart(string setup, string value)
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Customer { @Contact Email: String, Name: String }
            union Metric { Viewed(@Analytics Label: String) }
            pure Build(x: @Contact String): Customer { return Customer { Name: "label", Email: x } }
            pure Track(x: @Contact String, _c: Customer): Metric {
                {{setup}}
                return Metric.Viewed({{value}}.Email)
            }
            pure Safe(x: @Contact String, _c: Customer): Metric {
                {{setup}}
                return Metric.Viewed({{value}}.Name)
            }
            """)]);
        var failure = Assert.Single(result.Diagnostics, d => d.Code.StartsWith("TRULIC2", StringComparison.Ordinal));
        Assert.Equal(("TRULIC2235", 9, "Tag '@Contact' blocks flow to '@Analytics' on 'Metric.Viewed.Label'."),
            (failure.Code, failure.Location.Line, failure.Message));
    }

    [Fact]
    public void AListElementKeepsItsOwnFieldTags()
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Customer { @Contact Email: String, Name: String }
            union Metric { Viewed(@Analytics Label: String) }
            pure Track(cs: List<Customer>): List<Metric> { return cs.map(c => Metric.Viewed(c.Email)) }
            pure Safe(cs: List<Customer>): List<Metric> { return cs.map(c => Metric.Viewed(c.Name)) }
            pure ListNames(cs: List<Customer>): @Analytics List<String> { return cs.map(c => c.Name) }
            pure ListMail(cs: List<Customer>): @Analytics List<String> { return cs.map(c => c.Email) }
            """)]);
        Assert.Equal([("TRULIC2235", 6), ("TRULIC2235", 9)], result.Diagnostics
            .Where(d => d.Code.StartsWith("TRULIC2", StringComparison.Ordinal)).Select(d => (d.Code, d.Location.Line)));
    }

    [Theory]
    [InlineData("Mail(x)")]
    [InlineData("Mail { Address: x }")]
    public void FactPayloadReachesTheReadModelAndTheEvent(string pattern)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            union Seen { Mail(@Contact Address: String) }
            union Metric { Viewed(@Analytics Label: String) }
            shape Board {
                @Analytics Label: String
                transitions {
                    init { Label: "" }
                    Seen {
                        {{pattern}}: _ => with { Label: x }
                            emits Metric.Viewed(x)
                    }
                }
            }
            """, (11, "Board.Label"), (12, "Metric.Viewed.Label"));
    }

    [Fact]
    public void CommandsCheckTheGovernedFieldAndFallbackRejection()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            union Status { Draft, Published(@Contact Label: String), Done }
            error Reason { Bad(@Analytics Label: String) }
            shape Report {
                @Analytics State: Status
                transitions on State {
                    init Draft
                    Publish(x: @Contact String): Draft => Published(x)
                    Finish(x: @Contact String) {
                        Draft => Done when x == ""
                        otherwise rejects Reason.Bad(x)
                    }
                }
            }
            """, (10, "Report.State"), (13, "Reason.Bad.Label"));
    }

    [Fact]
    public void TraitReadsAndTextFollowTheFieldsTheyUse()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            trait HasEmail { Address: String }
            trait Tagged { @Contact Email: String }
            shape Customer : HasEmail {
                @Contact Email: String
                Name: String
                implement HasEmail { Address = Email }
            }
            shape Person : Tagged { @Contact Email: String }
            pure Send(x: @Analytics String): String { return x }
            pure Read(c: HasEmail): String { return Send(c.Address) }
            pure Post(c: Customer): String { return Read(c) }
            pure Safe(c: Customer): String { return Send(c.Name) }
            pure FromTrait(c: Tagged): String { return Send(c.Email) }
            pure Show(c: Customer): String { return Send(c.Text) }
            pure Alias(c: Customer): String {
                let x: HasEmail = c
                return Read(x)
            }
            """, (14, "Send.x"), (16, "Send.x"), (17, "Send.x"), (20, "Send.x"));
    }

    [Fact]
    public void AliasesAndIndexedWritesKeepTheSourceField()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Pair { Left: String, Right: String }
            shape Batch { Items: List<String> }
            pure Send(x: @Analytics String): String { return x }
            pure Post(x: @Analytics List<String>): List<String> { return x }
            pure Relay(x: @Contact String): String {
                let a: Pair = Pair { Left: x, Right: "ok" }
                let b = a
                return Send(b.Left)
            }
            pure Copy(b: Batch, x: @Contact String): List<String> {
                return Post((b with { Items[0]: x }).Items)
            }
            """, (11, "Send.x"), (14, "Post.x"));
    }

    [Fact]
    public void MatchBindingsAndNestedReadsDependOnTheSelectedField()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Pair { Left: String, Right: String }
            shape Pack { Item: Pair }
            union Profile { Read(@Contact Email: String, Name: String) }
            pure Send(x: @Analytics String): String { return x }
            pure Select(p: Pair): String {
                match p { { Left: name } => return Send(name) }
            }
            pure Name(c: Profile): String {
                match c { Profile.Read { Email: _, Name: name } => return Send(name) }
            }
            pure Mail(c: Profile): String {
                match c { Profile.Read { Email: email, Name: _ } => return Send(email) }
            }
            pure Read(p: Pack): String { return p.Item.Left }
            pure Track(x: @Contact String): String { return Select(Pair { Left: x, Right: "" }) }
            pure Safe(x: @Contact String): String { return Select(Pair { Left: "", Right: x }) }
            pure Post(x: @Contact String): String { return Send(Read(Pack { Item: Pair { Left: x, Right: "" } })) }
            pure Skip(x: @Contact String): String {
                let pack = Pack { Item: Pair { Left: "", Right: x } }
                return Send(Read(pack))
            }
            """, (15, "Send.x"), (18, "Send.x"), (20, "Send.x"));
    }

    [Fact]
    public void CollectionReadsKeepTheElementAndTheAccumulatorSeparate()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Customer { @Contact Email: String }
            pure Send(x: @Analytics String): String { return x }
            pure Post(xs: @Analytics Option<Customer>): Option<Customer> { return xs }
            pure Head(xs: List<Customer>): Option<Customer> { return xs.get(0) }
            pure Track(xs: List<Customer>): Option<Customer> { return Post(Head(xs)) }
            pure Read(x: @Contact String): String {
                let m = Map<String, String> { "a": x }
                return match m.get("a") { Some(v) => Send(v), None => "" }
            }
            pure Seed(xs: List<String>, x: @Contact String): String {
                return xs.fold(x, (acc, _n) => Send(acc))
            }
            pure Later(xs: List<String>, x: @Contact String): String {
                return xs.fold("", (acc, _n) => Send(acc) + x)
            }
            pure Safe(xs: List<String>, x: @Contact String): String {
                return xs.fold(x, (acc, n) => Send(n) + acc)
            }
            """, (8, "Post.xs"), (11, "Send.x"), (14, "Send.x"), (17, "Send.x"));
    }

    [Fact]
    public void ChecksAndTraitParametersCarryTheWholeValue()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            trait HasEmail { @Contact Email: String }
            shape Customer { @Contact Email: String, Name: String }
            pure Send(c: @Analytics HasEmail): HasEmail { return c }
            pure Track(c: HasEmail): HasEmail { return Send(c) }
            pure Check(x: @Analytics Customer): Boolean { return x.Name != "" }
            type Full: Customer
                check Check(value) rejects Empty
            """, (7, "Send.c"), (10, "Check.x"));
    }

    [Fact]
    public void PatternsKeepBothTheSelectedTagAndTheContents()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Pair { @Contact Left: String, Right: String }
            shape Pack { Item: Pair }
            union Seen { Data(Item: Pair), Entire(@Contact Item: Pair), Loaded(Item: Pair) }
            pure Send(x: @Analytics String): String { return x }
            pure Post(x: @Analytics Pair): String { return x.Right }
            pure Track(p: Pack): String {
                match p { { Item: a } => return Post(a) }
            }
            pure Emit(p: Seen): String {
                match p {
                    Seen.Data(a) => return Post(a)
                    Seen.Entire(a) => return Send(a.Right)
                    Seen.Loaded(a) => return Send(a.Text)
                }
            }
            shape Board {
                Label: String
                transitions {
                    init { Label: "" }
                    Seen {
                        Data(a): _ => with { Label: Post(a) }
                        Entire(a): _ => with { Label: Send(a.Right) }
                        Loaded evt: _ => with { Label: Post(evt.Item) }
                    }
                }
            }
            """, (10, "Post.x"), (14, "Post.x"), (15, "Send.x"), (16, "Send.x"), (24, "Post.x"), (25, "Send.x"), (26, "Post.x"));
    }

    [Fact]
    public void PathsUseTheConcreteFieldAndCanRepeatAName()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            trait HasEmail { Address: String }
            shape Detail { @Contact Email: String, Item: String }
            shape Customer : HasEmail {
                Item: Detail
                implement HasEmail { Address = Item.Email }
            }
            pure Send(x: @Analytics String): String { return x }
            pure Read(c: HasEmail): String { return Send(c.Address) }
            pure Post(c: Customer): String { return Read(c) }
            pure Pick(c: Customer): String { return Send(c.Item.Item) }
            pure Safe(x: @Contact String): String {
                return Pick(Customer { Item: Detail { Item: "ok", Email: x } })
            }
            pure Update(c: Customer, x: @Contact String): String {
                let b = c with { Item.Email: x }
                return Send(b.Item.Item)
            }
            pure Track(c: Customer, x: @Contact String): String {
                let b = c with { Item.Item: x }
                return Send(b.Item.Item)
            }
            """, (12, "Send.x"), (23, "Send.x"));
    }

    [Fact]
    public void ListInitializersKeepFieldsSeparateInsideCallbacks()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Pair { Left: String, Right: String }
            pure Send(x: @Analytics String): String { return x }
            pure Names(x: @Contact String): List<String> {
                let cs = [Pair { Left: x, Right: "ok" }]
                return cs.map(c => Send(c.Right))
            }
            pure Labels(cs: List<Pair>): List<String> { return cs.map(c => Send(c.Right)) }
            pure Safe(x: @Contact String): List<String> { return Labels([Pair { Left: x, Right: "ok" }]) }
            pure Track(x: @Contact String): List<String> { return Labels([Pair { Left: "ok", Right: x }]) }
            """, (12, "Send.x"));
    }

    [Fact]
    public void ContainersAndReturnTypesPreserveTheTraitMapping()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            trait HasEmail { Address: String }
            shape Customer : HasEmail {
                @Contact Email: String
                implement HasEmail { Address = Email }
            }
            shape Pack { Owner: HasEmail }
            pure Send(x: @Analytics String): String { return x }
            pure Go(cs: List<HasEmail>): List<String> { return cs.map(c => Send(c.Address)) }
            pure Track(cs: List<Customer>): List<String> { return Go(cs) }
            pure AsMail(c: Customer): HasEmail { return c }
            pure Post(c: Customer): String { return Send(AsMail(c).Address) }
            pure Try(m: Option<HasEmail>): String {
                return match m { Some(c) => Send(c.Address), None => "" }
            }
            pure Relay(m: Option<Customer>): String { return Try(m) }
            pure Read(p: Pack): String { return Send(p.Owner.Address) }
            pure Open(c: Customer): String { return Read(Pack { Owner: c }) }
            pure Choose(c: Customer, h: HasEmail, flag: Boolean): String {
                return Send((flag ? c : h).Address)
            }
            pure Pick(c: Customer, h: HasEmail, flag: Boolean): String {
                return Send((match flag { true => c, false => h }).Address)
            }
            pure PostWhole(c: @Analytics HasEmail): String { return c.Address }
            pure ListWhole(cs: List<HasEmail>): List<String> { return cs.map(c => PostWhole(c)) }
            pure Mail(cs: List<Customer>): List<String> { return ListWhole(cs) }
            pure OptionWhole(cs: Option<HasEmail>): String {
                return match cs { Some(c) => PostWhole(c), None => "" }
            }
            pure Forward(cs: Option<Customer>): String { return OptionWhole(cs) }
            """, (12, "Send.x"), (14, "Send.x"), (18, "Send.x"), (20, "Send.x"), (22, "Send.x"), (25, "Send.x"),
                (29, "PostWhole.c"), (33, "PostWhole.c"));
    }

    [Fact]
    public void ElementReadsExcludeSiblingsAndPredicates()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Customer { @Contact Email: String, Name: String, Total: Integer }
            pure Send(x: @Analytics String): String { return x }
            pure Post(x: @Analytics Integer): Integer { return x }
            pure Names(cs: List<Customer>): List<String> {
                return cs.filter(c => c.Email != "").map(c => Send(c.Name))
            }
            pure Pick(xs: List<String>, x: @Contact String): List<String> {
                return xs.filter(n => n == x).map(n => Send(n))
            }
            pure First(cs: List<Customer>): String {
                return match cs.get(0) { Some(c) => Send(c.Name), None => "" }
            }
            pure Find(cs: Map<String, Customer>): String {
                return match cs.get("a") { Some(c) => Send(c.Name), None => "" }
            }
            pure Total(cs: List<Customer>): Integer { return Post(cs.sum(c => c.Total)) }
            pure Leak(cs: List<Customer>): String {
                return match cs.get(0) { Some(c) => Send(c.Email), None => "" }
            }
            """, (21, "Send.x"));
    }

    [Fact]
    public void MapEntriesDistinguishTheKeyFromTheValue()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            pure Names(name: @Contact String): @Analytics List<String> {
                return Map { "a": name }.Entries.map(e => e.Value)
            }
            pure Codes(name: @Contact String): @Analytics List<String> {
                return Map { "a": name }.Entries.map(e => e.Key)
            }
            pure Labels(name: @Contact String): @Analytics List<String> {
                return Map<String, String> { name: "a" }.Entries.map(e => e.Key)
            }
            pure Prices(name: @Contact String): @Analytics List<String> {
                return Map<String, String> { name: "a" }.Entries.map(e => e.Value)
            }
            """, (5, "Names.return"), (11, "Labels.return"));
    }

    [Theory]
    [InlineData("\"tea\": name", "Key", "Value")]
    [InlineData("name: \"tea\"", "Value", "Key")]
    public void MapEntryAliasesKeepKeyAndValueTagsSeparate(string entry, string safe, string blocked)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            type Line: MapEntry<String, String>
            pure Safe(name: @Contact String): @Analytics String {
                let row = Line(Map<String, String> { {{entry}} }.reduce((first, _) => first))
                return row.{{safe}}
            }
            pure Blocked(name: @Contact String): @Analytics String {
                let row = Line(Map<String, String> { {{entry}} }.reduce((first, _) => first))
                return row.{{blocked}}
            }
            """, (11, "Blocked.return"));
    }

    [Fact]
    public void SetEqualityRetainsTagsFromBindingsAndTraitFields()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            trait HasId { Number: Integer }
            shape Tree : HasId {
                @Contact Id: Integer
                Parts: List<Tree>
                implement HasId { Number = Id }
            }
            private pure Show(n: @Analytics Integer): Integer { return n }
            pure Count(t: Tree): Integer {
                return fold t { Tree { Id: n, Parts: ps } => Show(Set<Integer> { n, 0 }.Length) + ps.Length }
            }
            pure Direct(t: Tree): Integer {
                return match t { Tree { Id: n } => Show(Set<Integer> { n, 0 }.Length) }
            }
            private pure Size(t: HasId): Integer { return Set<Integer> { t.Number, 0 }.Length }
            pure Read(t: Tree): Integer { return Show(Size(t)) }
            """, (12, "Show.n"), (15, "Show.n"), (18, "Show.n"));
    }

    [Theory]
    [InlineData("Sent(Users: Set<User>)", "Sent(xs)", "xs", "Sent(Set<User> { user })")]
    [InlineData("Sent(Users: Set<User>)", "Sent s", "s.Users", "Sent(Set<User> { user })")]
    [InlineData("Sent(Users: Set<User>)", "Sent s(xs)", "xs", "Sent(Set<User> { user })")]
    [InlineData("Sent(Users: Set<User>, Code: Integer)", "Sent { Users: xs, Code: _ }", "xs", "Sent { Users: Set<User> { user }, Code: 0 }")]
    public void ASetFromAUnionKeepsItsOwnEqualityFieldsAcrossACall(string declaration, string arm, string read, string known)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape User { @Contact Email: String }
            union Batch { {{declaration}}, Other(Users: Set<Integer>) }
            shape Tree { Data: Batch, Parts: List<Tree> }
            private pure Echo(xs: Set<User>): Set<User> { return xs }
            private pure Show(n: @Analytics Integer): Integer { return n }
            pure Count(t: Tree): Integer {
                return fold t { Tree { Data: b, Parts: ps } =>
                    (match b { {{arm}} => Show(Echo({{read}}).Length), Other(ys) => Show(ys.Length) }) + ps.sum(n => n)
                }
            }
            pure Known(user: User): Integer {
                let b: Batch = {{known}}
                return match b { {{arm}} => Show(Echo({{read}}).Length), Other(_) => 0 }
            }
            """, (11, "Show.n"));
    }

    [Fact]
    public void ASetCountReadsOnlyTheMatchingCaseAndItsLastUpdate()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape User { @Contact Email: String }
            union Batch { Sent(Users: Set<User>), Other(Users: Set<Integer>) }
            private pure Show(n: @Analytics Integer): Integer { return n }
            pure Known(users: Set<User>): Integer {
                let b: Batch = Sent(users)
                return match b { Sent(_) => 0, Other(xs) => Show(xs.Length) }
            }
            pure Changed(users: Set<User>): Integer {
                let b = Sent(Set<User> {})
                let c: Batch = match b { Sent s => s with { Users: users }, Other(_) => b }
                return match c { Sent(xs) => Show(xs.Length), Other(_) => 0 }
            }
            private pure Size(b: Batch): Integer {
                return match b { Sent(xs) => xs.Length, Other(_) => 0 }
            }
            pure Count(b: Batch): Integer {
                return match b { Sent s => Show(Size(s)), Other(_) => 0 }
            }
            """, (14, "Show.n"), (20, "Show.n"));
    }

    [Fact]
    public void AnExternSetHasNoKnownSize()
    {
        var result = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("""
                module Policy
                tag Contact propagates blocks [Analytics]
                tag Analytics
                shape User { Name: String, @Contact Email: String }
                """),
            TrulicParser.Parse("""
                extern module Source impl "Source.impl.cs"
                import Policy
                extern Load(x: Integer): Set<User>
                """),
            TrulicParser.Parse("""
                module App
                import Policy
                import Source
                pure Count(x: Integer): @Analytics Integer rejects ExternFault {
                    let users = Load(x)
                    return users.Length
                }
                pure Listed(x: Integer): @Analytics Integer rejects ExternFault {
                    let users = Load(x)
                    return users.Values.Length
                }
                """)]);
        Assert.Equal([("TRULIC2235", 6), ("TRULIC2235", 10)],
            result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && d.Code.StartsWith("TRULIC2", StringComparison.Ordinal))
                .Select(d => (d.Code, d.Location.Line)));
    }

    [Fact]
    public void SetMembershipReadsOnlyTheEqualityFieldsLeftAfterAnUpdate()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Tree { @Contact Parts: List<Tree> }
            shape Key { Id: Integer, Code: Integer }
            shape Pair { Left: Key, Right: Key }
            private pure Make(n: Integer): Key { return Key { Id: n, Code: 0 } }
            private pure Show(n: @Analytics Integer): Integer { return n }
            pure Count(t: Tree, k: Key, p: Pair): Integer {
                return fold t { Tree { Parts: ps } =>
                    Show(Set<Key> { k, Make(ps.Length) with { Code: 1 } }.Length) +
                    Show(Set<Key> { k, Make(ps.Length) with { Id: 1 } }.Length) +
                    Show(Set<Pair> { p, Pair { Left: Make(ps.Length), Right: k } with { Left.Code: 1 } }.Length) +
                    Show(Set<Pair> { p, Pair { Left: Make(ps.Length), Right: k } with { Left.Id: 1 } }.Length)
                }
            }
            """, (11, "Show.n"), (13, "Show.n"));
    }

    [Theory]
    [InlineData("Set<User> {}")]
    [InlineData("Set<User> { user }")]
    public void FixedSetSizeStaysPublicThroughLocalNames(string set)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape User { Name: String, @Contact Email: String }
            private pure Built(user: User): Set<User> { return {{set}} }
            private pure Echo(xs: Set<User>): Set<User> { return xs }
            pure Size(user: User): @Analytics Integer {
                let xs = {{set}}
                let ys = xs
                return xs.Length + ys.Values.Length + Built(user).Length + Echo(xs).Length
            }
            """);
    }

    [Theory]
    [InlineData("Set<String> { a.Email, b.Name }.Length")]
    [InlineData("Set<User> { a, b }.Length")]
    [InlineData("Set<User> { a, b }.Values.Length")]
    [InlineData("users.add(a).Values.sum(_ => 1)")]
    [InlineData("users.intersect(Set<User> { a }).Values.map(u => u.Name).Length")]
    public void SetCountsDependOnTheFieldsComparedForEquality(string count)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape User { Name: String, @Contact Email: String }
            pure Count(users: Set<User>, a: User, b: User): @Analytics Integer {
                return {{count}}
            }
            """, (6, "Count.return"));
    }

    [Theory]
    [InlineData("users.Values")]
    [InlineData("Set<User> { user }.Values")]
    [InlineData("Set<User> {}.union(users).Values")]
    [InlineData("users.intersect(Set<User> { user }).Values")]
    [InlineData("users.intersect(Set<User> { user with { Name: \"ok\" } }).Values")]
    [InlineData("users.intersect(Set<User> { user }).Values.take(2).map(u => u)")]
    [InlineData("users.except(Set<User> {}).Values")]
    public void SetValuesPreserveTheSelectedField(string values)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape User { Name: String, @Contact Email: String }
            pure Safe(users: Set<User>, user: User): @Analytics List<String> {
                return {{values}}.map(u => u.Name)
            }
            pure Blocked(users: Set<User>, user: User): @Analytics List<String> {
                return {{values}}.map(u => u.Email)
            }
            """, (9, "Blocked.return"));
    }

    [Theory]
    [InlineData("users.Entries.map(e => e.Value.Name)", "users.Entries.map(e => e.Value.Email)")]
    [InlineData("users.map(e => Code(e))", "users.map(e => Email(e))")]
    [InlineData("people.groupBy(u => u.Name).Keys", "people.groupBy(u => u.Email).Keys")]
    [InlineData("people.groupBy(u => u.Name).Values.Flatten.map(u => u.Name)", "people.groupBy(u => u.Name).Values.Flatten.map(u => u.Email)")]
    [InlineData("match people.zip(ns, (u, n) => u) { Some(us) => us.map(u => u.Name), None => [] }",
        "match people.zip(ns, (u, n) => u) { Some(us) => us.map(u => u.Email), None => [] }")]
    public void CollectionResultsCarryOnlyTheSelectedField(string safe, string blocked)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape User { @Contact Email: String, Name: String }
            pure Code(row: MapEntry<String, User>): String { return row.Key }
            pure Email(row: MapEntry<String, User>): String { return row.Value.Email }
            pure Safe(users: Map<String, User>, people: List<User>, ns: List<Integer>): @Analytics List<String> {
                return {{safe}}
            }
            pure Blocked(users: Map<String, User>, people: List<User>, ns: List<Integer>): @Analytics List<String> {
                return {{blocked}}
            }
            """, (11, "Blocked.return"));
    }

    [Fact]
    public void MapCallbacksDistinguishTheKeyFromTheValue()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            pure Send(x: @Analytics String): String { return x }
            pure Keys(x: @Contact String): List<String> {
                let m = Map<String, String> { x: "public" }
                return m.map(e => Send(e.Key))
            }
            pure Safe(x: @Contact String): List<String> {
                let m = Map<String, String> { x: "public" }
                return m.map(e => Send(e.Value))
            }
            pure Values(x: @Contact String): List<String> {
                let m = Map<String, String> { "key": x }
                return m.filter(e => Send(e.Value) != "").map(e => Send(e.Key))
            }
            pure Combine(x: @Contact String): @Analytics String {
                let m = Map<String, String> { "key": x }
                return m.fold("", (acc, e) => acc + e.Value)
            }
            pure Insert(m: Map<String, String>, x: @Contact String): List<String> {
                return m.set("key", x).map(e => Send(e.Value))
            }
            pure Public(m: Map<String, String>, x: @Contact String): List<String> {
                return m.set("key", x).map(e => Send(e.Key))
            }
            """, (7, "Send.x"), (15, "Send.x"), (19, "Combine.return"), (22, "Send.x"));
    }

    [Theory]
    [InlineData("Reverse")]
    [InlineData("Distinct")]
    [InlineData("FirstOrNone")]
    [InlineData("LastOrNone")]
    public void DeclaredFieldsCanShareANameWithAListOperation(string name)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Bag { @Contact {{name}}: List<String> }
            pure Send(x: @Analytics String): String { return x }
            pure Read(b: Bag): List<String> { return b.{{name}}.map(e => Send(e)) }
            """, (6, "Send.x"));
    }

    [Fact]
    public void IndexedMapWritesKeepKeysAndValuesSeparate()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Bag { Named: Map<String, String> }
            shape Target { @Analytics Named: Map<String, String> }
            pure Send(x: @Analytics String): String { return x }
            pure Update(b: Bag, x: @Contact String): List<String> {
                let v = b with { Named["a"]: x }
                return v.Named.map(e => Send(e.Value))
            }
            pure Index(b: Bag, x: @Contact String): List<String> {
                let v = b with { Named[x]: "ok" }
                return v.Named.map(e => Send(e.Key))
            }
            pure Names(b: Bag, x: @Contact String): List<String> {
                let v = b with { Named["a"]: x }
                return v.Named.Values.map(e => Send(e))
            }
            pure Safe(b: Bag, x: @Contact String): List<String> {
                let v = b with { Named[x]: "ok" }
                return v.Named.Values.map(e => Send(e))
            }
            pure Direct(b: Target, x: @Contact String): Target { return b with { Named[x]: "ok" } }
            """, (9, "Send.x"), (13, "Send.x"), (17, "Send.x"), (23, "Target.Named"));
    }

    [Fact]
    public void PatternsFollowTraitPathsThroughRecordsAndContainers()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            trait HasEmail { Address: String }
            shape Customer : HasEmail { @Contact Email: String, implement HasEmail { Address = Email } }
            shape Pack { Owner: HasEmail }
            union Wrapped { Hold(Owner: HasEmail) }
            type MaybeCustomer: Option<Customer>
            pure Send(x: @Analytics String): String { return x }
            pure Nest(p: Pack): String { return match p { { Owner: { Address: a } } => Send(a), _ => "" } }
            pure Dotted(p: Pack): String { return match p { { Owner.Address: a } => Send(a), _ => "" } }
            pure Opt(m: Option<HasEmail>): String { return match m { Some({ Address: a }) => Send(a), _ => "" } }
            pure Box(u: Wrapped): String { return match u { Wrapped.Hold({ Address: a }) => Send(a), _ => "" } }
            pure Try(m: Option<HasEmail>): String { return match m { Some(c) => Send(c.Address), None => "" } }
            pure Track(c: Customer): String { return Nest(Pack { Owner: c }) }
            pure Path(c: Customer): String { return Dotted(Pack { Owner: c }) }
            pure Read(m: Option<Customer>): String { return Opt(m) }
            pure Inspect(c: Customer): String { return Box(Wrapped.Hold(c)) }
            pure Relay(m: MaybeCustomer): String { return Try(m) }
            """, (15, "Send.x"), (16, "Send.x"), (17, "Send.x"), (18, "Send.x"), (19, "Send.x"));
    }

    [Fact]
    public void AliasedContainersKeepTheirElementSelectors()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Pair { Left: String, Right: String }
            type Pairs: List<Pair>
            type MaybePair: Option<Pair>
            type Lookup: Map<String, Pair>
            pure Send(x: @Analytics String): String { return x }
            pure Names(x: @Contact String): List<String> {
                let cs: Pairs = [Pair { Left: x, Right: "ok" }]
                return cs.map(c => Send(c.Right))
            }
            pure TryName(x: @Contact String): String {
                let item: MaybePair = Some(Pair { Left: x, Right: "ok" })
                return match item { Some(c) => Send(c.Right), None => "" }
            }
            pure Find(x: @Contact String): String {
                let items: Lookup = Map<String, Pair> { "key": Pair { Left: x, Right: "ok" } }
                return match items.get("key") { Some(c) => Send(c.Left), None => "" }
            }
            """, (19, "Send.x"));
    }

    [Fact]
    public void CollectionTransformsKeepTheSelectedField()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Customer { @Contact Email: String, Name: String }
            shape Organization { People: List<Customer> }
            shape Pair { Left: String, Right: String }
            pure Send(x: @Analytics String): String { return x }
            pure Names(os: List<Organization>): List<String> { return os.map(o => o.People).Flatten.map(c => Send(c.Name)) }
            pure Emails(os: List<Organization>): List<String> { return os.map(o => o.People).Flatten.map(c => Send(c.Email)) }
            pure Added(xs: List<Pair>, p: Pair): List<String> { return xs.add(p).map(c => Send(c.Right)) }
            pure Safe(x: @Contact String): List<String> { return Added([], Pair { Left: x, Right: "" }) }
            pure Bad(x: @Contact String): List<String> { return Added([], Pair { Left: "", Right: x }) }
            pure Last(cs: List<Customer>): Pair {
                return cs.fold(Pair { Left: "", Right: "" }, (_a, c) => Pair { Left: c.Email, Right: c.Name })
            }
            pure Name(cs: List<Customer>): String { return Send(Last(cs).Right) }
            pure Mail(cs: List<Customer>): String { return Send(Last(cs).Left) }
            pure Select(cs: List<Customer>): String { return Send(cs.reduce((_a, b) => b).Name) }
            pure Track(cs: List<Customer>): String { return Send(cs.reduce((_a, b) => b).Email) }
            """, (9, "Send.x"), (12, "Send.x"), (17, "Send.x"), (19, "Send.x"));
    }

    [Fact]
    public void RecursiveCallsStopAtTheRecursionDiagnostic()
    {
        var module = TrulicParser.Parse("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            pure Send(x: @Analytics String): String { return x }
            shape Tree { Label: String, Left: Option<Tree>, Right: Option<Tree> }
            pure Walk(t: Tree): String {
                let l = match t.Left { Some(a) => Walk(a), None => "" }
                let r = match t.Right { Some(b) => Walk(b), None => "" }
                return Send(t.Label) + l + r
            }
            """ + string.Concat(Enumerable.Range(0, 12).Select(i => $"\npure Other{i}(x: String): String {{ return x }}")));
        var result = SemanticAnalyzer.Analyze([module]);
        var failure = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3001");
        Assert.Equal(("TRULIC2038", 6), (failure.Code, failure.Location.Line));
    }

    [Fact]
    public void AccumulatorFieldsCanTransferValuesOnLaterIterations()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            pure Send(x: @Analytics String): String { return x }
            shape Box { Value: String }
            shape Row { Left: Box, Middle: Box, Right: Box }
            pure Shift(ps: List<Row>): String {
                let b = Box { Value: "" }
                let v = ps.fold(Row { Left: b, Middle: b, Right: b },
                    (a, p) => Row { Left: p.Left, Middle: a.Left, Right: a.Middle })
                return Send(v.Right.Value)
            }
            pure Pass(x: @Contact String): String {
                let b = Box { Value: "" }
                let p = Row { Left: Box { Value: x }, Middle: b, Right: b }
                return Shift([p, p, p])
            }
            pure Safe(x: @Contact String): String {
                let b = Box { Value: "" }
                let p = Row { Left: Box { Value: x }, Middle: b, Right: b }
                return Send([p, p].reduce((a, _p) => a).Right.Value)
            }
            """, (16, "Send.x"));
    }

    [Fact]
    public async Task FoldCanAdvanceThroughARecursiveUnion()
    {
        var module = TrulicParser.Parse("""
            module App
            tag Analytics
            tag Contact propagates blocks [Analytics]
            shape Step { Label: String, Next: Chain }
            union Chain { End, Link(Item: Step) }
            pure Advance(days: List<Integer>, start: Chain): Chain {
                return days.fold(start, (a, _) => match a { Link(x) => x.Next, End => a })
                verify "one" {
                    ([1], Chain.End) == Chain.End
                    ([1], Chain.Link(Step { Label: "a", Next: Chain.End })) == Chain.End
                }
            }
            """);
        var analysis = Task.Run(() => SemanticAnalyzer.Analyze([module]));
        var result = await analysis.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public async Task FoldStopsWhenAnInvalidRecursiveTypeKeepsGrowing()
    {
        var module = TrulicParser.Parse("""
            module App
            tag Analytics
            tag Contact propagates blocks [Analytics]
            shape Wrap<T> { Item: T }
            shape Tree<A, B> { Value: B, Child: Option<Tree<Wrap<B>, Wrap<B>>> }
            pure Walk(days: List<Integer>, start: Tree<String, String>): Tree<String, String> {
                return days.fold(start, (a, _) => match a.Child { Some(t) => t, None => a })
            }
            """);
        var analysis = Task.Run(() => SemanticAnalyzer.Analyze([module]));
        var result = await analysis.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([("TRULIC2193", 5), ("TRULIC2146", 7)], result.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3001")
            .OrderBy(d => d.Location.Line).Select(d => (d.Code, d.Location.Line)));
    }

    [Fact]
    public void FoldDistinguishesCollectionsWithDifferentElementTypes()
    {
        AssertProhibited("""
            module App
            tag Analytics
            tag Contact propagates blocks [Analytics]
            shape Customer { @Contact Email: String, Name: String }
            shape Group { Names: List<String> }
            shape Groups { Previous: List<String>, Current: List<String>, All: List<Group> }
            pure Shift(cs: List<Customer>, start: Groups): @Analytics Option<String> {
                return cs.fold(start, (a, _) => match a.All.get(0) {
                    Some(g) => a with { Previous: a.Current, Current: g.Names },
                    None => a
                }).Previous.get(0)
            }
            pure Track(cs: List<Customer>, x: @Contact String, start: Groups): Option<String> {
                return Shift(cs, start with { All: [Group { Names: [x] }] })
            }
            """, (14, "Shift.return"));
    }

    [Fact]
    public void AccumulatorReadsThroughPayloadsAndNestedContainersAreFinite()
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Customer { @Contact Email: String, Name: String }
            shape Box<T> { Item: T }
            shape Holder { Right: Box<Box<String>> }
            shape Pair { Left: Box<Box<String>>, Extra: Holder }
            union State { Idle, Active(Data: Pair) }
            pure Update(cs: List<Customer>, start: State): @Analytics State {
                return cs.fold(start, (a, c) => match a {
                    Active(x) => State.Active(x with { Left.Item.Item: x.Left.Item.Item + c.Name }),
                    Idle => a
                })
            }
            pure Swap(cs: List<Customer>, start: State): @Analytics String {
                let result = cs.fold(start, (a, c) => match a {
                    Active(x) => State.Active(x with { Left: x.Extra.Right, Extra.Right: x.Left }),
                    Idle => a
                })
                return match result { Active(x) => x.Extra.Right.Item.Item, Idle => "" }
            }
            type Counts: Map<String, Map<String, Integer>>
            pure Count(cs: List<Customer>, start: Counts): @Analytics Counts {
                return cs.fold(start, (a, c) => match a.get("region") {
                    Some(m) => match m.get("city") {
                        Some(n) => a.set("region", m.set("city", n + 1)),
                        None => a
                    },
                    None => a
                })
            }
            """)]);
        Assert.Empty(result.Diagnostics.Where(d => d.Code != "TRULIC3001"));
    }

    [Theory]
    [InlineData("book.ByCode.remove(\"a\").map(e => e.Value.Name)")]
    [InlineData("book.ByCode.remove(\"a\").Values.map(c => c.Name)")]
    [InlineData("match book.ByCode.remove(\"a\").get(\"b\") { Some(c) => [c.Name], None => [] }")]
    public void MapRemovalKeepsTheSelectedField(string read)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Customer { Email: String, Name: String }
            shape Book { ByCode: Map<String, Customer> }
            pure Names(book: Book): @Analytics List<String> { return {{read}} }
            pure Safe(x: @Contact String): List<String> {
                return Names(Book { ByCode: Map<String, Customer> { "b": Customer { Email: x, Name: "ok" } } })
            }
            pure Leak(x: @Contact String): List<String> {
                return Names(Book { ByCode: Map<String, Customer> { "b": Customer { Email: "ok", Name: x } } })
            }
            """, (11, "Names.return"));
    }

    [Fact]
    public void RemovalKeysAndSeparatorsDoNotBecomeResultValues()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            pure Remove(m: Map<String, String>, k: @Contact String): @Analytics Map<String, String> {
                return m.remove(k)
            }
            pure Split(x: @Contact String): @Analytics List<String> { return "fixed".split(x) }
            pure Keep(x: @Contact String): @Analytics List<String> { return x.split(",") }
            """, (8, "Keep.return"));
    }

    [Fact]
    public void SplitElementsCarryTheInputText()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Row { Labels: String }
            pure Labels(r: Row): @Analytics List<String> { return r.Labels.split(",").map(s => s) }
            pure First(r: Row): @Analytics Option<String> { return r.Labels.split(",").get(0) }
            pure All(x: @Contact String): List<String> { return Labels(Row { Labels: x }) }
            pure One(x: @Contact String): Option<String> { return First(Row { Labels: x }) }
            """, (7, "Labels.return"), (8, "First.return"));
    }

    [Theory]
    [InlineData("g.Maybe.Value.Name")]
    [InlineData("g.Maybe.Name")]
    public void GuardedOptionReadsKeepTheSelectedField(string read)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Customer { Email: String, Name: String }
            shape Group { Maybe: Option<Customer> }
            pure Label(g: Group): @Analytics Option<String> {
                if (g.Maybe == None) { return None }
                return Some({{read}})
            }
            pure Safe(x: @Contact String): Option<String> {
                return Label(Group { Maybe: Some(Customer { Email: x, Name: "ok" }) })
            }
            pure Leak(x: @Contact String): Option<String> {
                return Label(Group { Maybe: Some(Customer { Email: "ok", Name: x }) })
            }
            """, (14, "Label.return"));
    }

    [Fact]
    public void AGuardedOptionCanSupplyATraitParameter()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            trait HasEmail { Address: String, Name: String }
            shape Customer : HasEmail { @Contact Email: String, Name: String, implement HasEmail { Address = Email } }
            shape Group { Maybe: Option<Customer> }
            pure Name(c: HasEmail): String { return c.Name }
            pure Email(c: HasEmail): String { return c.Address }
            pure Public(g: Group): @Analytics String {
                if (g.Maybe == None) { return "" }
                return Name(g.Maybe)
            }
            pure Leak(g: Group): @Analytics String {
                if (g.Maybe == None) { return "" }
                return Email(g.Maybe)
            }
            pure Track(c: Customer): String { return Public(Group { Maybe: Some(c) }) }
            """, (15, "Leak.return"));
    }

    [Fact]
    public void AMapLookupReadsTheValueIndependentlyOfTheKey()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Bag { Named: Map<String, String> }
            pure Safe(b: Bag, x: @Contact String): @Analytics Option<String> {
                let v = b with { Named[x]: "ok" }
                return v.Named.get("a")
            }
            pure Leak(b: Bag, x: @Contact String): @Analytics Option<String> {
                let v = b with { Named["a"]: x }
                return v.Named.get("a")
            }
            """, (11, "Leak.return"));
    }

    [Fact]
    public void AccumulatorReadsPreserveIndependentFields()
    {
        AssertProhibited("""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Customer { @Contact Email: String, Name: String }
            shape Pair { Left: String, Right: String }
            pure Send(x: @Analytics String): String { return x }
            pure Fix(cs: List<Customer>): Pair {
                return cs.fold(Pair { Left: "", Right: "fixed" }, (a, c) => a with { Left: a.Left + c.Email })
            }
            pure Public(cs: List<Customer>): String { return Send(Fix(cs).Right) }
            pure Leak(cs: List<Customer>): String { return Send(Fix(cs).Left) }
            pure Inside(cs: List<Customer>): Pair {
                return cs.fold(Pair { Left: "", Right: "" }, (a, c) => Pair { Left: c.Email, Right: Send(a.Right) })
            }
            pure Names(cs: List<Customer>): @Analytics List<String> {
                return cs.fold(Map<String, String> {}, (a, c) => a.set(c.Name, c.Email)).Keys
            }
            """, (11, "Send.x"));
    }

    [Theory]
    [InlineData("union Person(Customer, Guest)")]
    [InlineData("union Person { Member(Value: Customer), Visitor(Value: Guest) }")]
    public void WholeUnionsCarryTheContentsOfTheirCases(string declaration)
    {
        AssertProhibited($$"""
            module App
            tag Contact propagates blocks [Analytics]
            tag Analytics
            shape Customer { @Contact Email: String, Name: String }
            shape Guest { Name: String }
            {{declaration}}
            shape Holder { Who: Person }
            pure Send(p: @Analytics Person): Person { return p }
            pure Direct(p: Person): Person { return Send(p) }
            pure Read(h: Holder): Person { return Send(h.Who) }
            pure Each(ps: List<Person>): List<Person> { return ps.map(p => Send(p)) }
            pure Maybe(m: Option<Person>): Option<Person> {
                return match m { Some(p) => Some(Send(p)), None => None }
            }
            pure Find(m: Map<String, Person>): List<Person> { return m.map(e => Send(e.Value)) }
            """, (9, "Send.p"), (10, "Send.p"), (11, "Send.p"), (13, "Send.p"), (15, "Send.p"));
    }

    private static void AssertProhibited(string source, params (int Line, string Path)[] writes)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var failures = analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error
            && d.Code != "TRULIC3001").OrderBy(d => d.Location.Line);
        Assert.Equal(writes.Select(write => ("TRULIC2235", write.Line,
            $"Tag '@Contact' blocks flow to '@Analytics' on '{write.Path}'.")),
            failures.Select(d => (d.Code, d.Location.Line, d.Message)));
    }

    [Fact]
    public void DestinationContractAppliesInsideHelpersAndAtACall()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Review.Blocks
            tag Home propagates blocks [Away]
            tag Away
            union Metric { Viewed(@Away @Home Label: String) }
            pure Destination(x: @Away String): String { return x }
            pure Build(label: String): Metric { return Metric.Viewed(label.Trim) }
            pure Route(x: @Home String): String { return Destination(x) }
            pure Track(x: @Home String): Metric { return Build(x) }
            pure Fixed(x: @Home String): Metric { return Build(x == "" ? "a" : "b") }
            """)]);
        Assert.Equal([
            ("TRULIC2235", 7, "Tag '@Home' blocks flow to '@Away' on 'Destination.x'."),
            ("TRULIC2235", 8, "Tag '@Home' blocks flow to '@Away' on 'Metric.Viewed.Label'.")
        ], analysis.Diagnostics.Where(d => d.Code.StartsWith("TRULIC2", StringComparison.Ordinal))
            .OrderBy(d => d.Location.Line).Select(d => (d.Code, d.Location.Line, d.Message)));
    }

    [Fact]
    public void DestinationsUseTheDeclarationInTheSourceModule()
    {
        var result = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Tags\ntag Analytics"),
            TrulicParser.Parse("""
                module Data
                import Tags { Analytics }
                tag Contact propagates redacts blocks [Analytics]
                shape Customer { @Contact Email: String, Name: String }
                shape Envelope { Names: List<String>, Customers: List<Customer> }
                shape Log { @Analytics @Contact Label: String }
                union Metric { Viewed(@Analytics Label: String) }
                pure Send(data: @Analytics Envelope): Envelope { return data }
                """),
            TrulicParser.Parse("""
                module App
                import Data { Customer, Envelope, Log, Metric, Send }
                tag Analytics
                pure Track(c: Customer): Metric { return Metric.Viewed(c.Email.Trim) }
                pure Update(c: Customer, log: Log): Log { return log with { Label: c.Email } }
                pure Store(e: Envelope): Envelope { return Send(e) }
                pure Name(c: Customer): Metric { return Metric.Viewed(c.Name) }
                pure Other(c: Customer): String { return Local(c.Email) }
                pure Local(x: @Analytics String): String { return x }
                """)]);
        Assert.Equal([
            ("TRULIC2235", 4, "Tag '@Contact' blocks flow to '@Analytics' on 'Metric.Viewed.Label'."),
            ("TRULIC2235", 5, "Tag '@Contact' blocks flow to '@Analytics' on 'Log.Label'."),
            ("TRULIC2235", 6, "Tag '@Contact' blocks flow to '@Analytics' on 'Send.data'.")
        ], result.Diagnostics.Where(d => d.Code.StartsWith("TRULIC2", StringComparison.Ordinal))
            .OrderBy(d => d.Location.Line).Select(d => (d.Code, d.Location.Line, d.Message)));
    }

    [Fact]
    public void RestrictionsApplyToReturnsAndDeepUpdates()
    {
        var input = TrulicParser.Parse("""
            module Test
            tag Contact propagates blocks [Analytics, Export]
            tag Analytics
            tag Export
            shape Item { @Analytics Label: String }
            shape Batch { Items: List<Item> }
            pure Publish(email: @Contact String): @Export @Contact String { return email }
            pure Update(b: Batch, email: @Contact String): Batch {
                return b with { Items[0].Label: email }
            }
            """);
        var symbols = new SymbolTable(input.Name);
        symbols.Register(input);
        Assert.Equal([
            ("TRULIC2235", 7, "Tag '@Contact' blocks flow to '@Export' on 'Publish.return'."),
            ("TRULIC2235", 9, "Tag '@Contact' blocks flow to '@Analytics' on 'Item.Label'.")
        ], TaintAnalyzer.Analyze(input, symbols).Select(d => (d.Code, d.Location.Line, d.Message)));
    }

    [Fact]
    public void OnlyAnExternWithADeclaredContractCanRemoveARestriction()
    {
        var result = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("""
                module Policy
                tag Contact propagates blocks [Analytics]
                tag Analytics
                tag Public
                """),
            TrulicParser.Parse("""
                extern module Privacy impl "Privacy.impl.cs"
                import Policy
                extern Mask(x: @Contact String): @Public String
                extern Opaque(x: String): String
                """),
            TrulicParser.Parse("""
                module App
                import Policy
                import Privacy
                pure Send(x: @Analytics String): String { return x }
                pure Safe(x: @Contact String): String rejects ExternFault { return Send(Mask(x)) }
                pure Unknown(x: @Contact String): String rejects ExternFault { return Send(Opaque(x)) }
                """)]);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Code.StartsWith("TRULIC2", StringComparison.Ordinal));
        Assert.Equal(("TRULIC2236", 6, "Cannot check flow from '@Contact' to '@Analytics' on 'Send.x'."),
            (error.Code, error.Location.Line, error.Message));
    }

    [Fact]
    public void InvalidDestinationsPointToEachName()
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test
            tag Home propagates blocks [Away, Moment, Away, Missing]
            tag Away
            """)]);
        Assert.Equal([("TRULIC2047", 35, "Unknown destination tag '@Moment'. Declare or import a tag. A capability cannot be a destination."),
            ("TRULIC2003", 43, "Destination tag '@Away' occurs twice in `blocks`."),
            ("TRULIC2047", 49, "Unknown destination tag '@Missing'. Declare or import a tag. A capability cannot be a destination.")],
            result.Diagnostics.Select(d => (d.Code, d.Location.Column, d.Message)));
    }
}
