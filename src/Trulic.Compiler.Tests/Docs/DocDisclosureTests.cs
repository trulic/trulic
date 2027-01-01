using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Docs;

public sealed class DocDisclosureTests
{
    [Fact]
    public void StructuralFoldCanCountWithoutDisclosingItsInput()
    {
        var function = Build("""
            module Probe.Trees
            tag Secret redacts
            union Tree { Leaf(Email: String), More(Child: Tree) }
            pure Depth(email: @Secret String): Integer {
              return fold More(Leaf(email)) { Leaf(_) => 1, More(s) => s + 1 }
              verify "depth" { ("private") == 2 }
            }
            """).Functions.Single();
        var example = Assert.Single(Assert.Single(function.Verifications).Assertions);
        Assert.Equal("2", Assert.IsType<DocValue.Shown>(Assert.IsType<DocExpected.Compares>(example.Expected).Value).Text);
        var rule = Assert.IsType<DocRule.Cases>(function.Rule);
        Assert.IsType<DocValue.Redacted>(rule.Subject);
        Assert.Equal(["1", "s + 1"], rule.Arms.Select(arm => Assert.IsType<DocValue.Shown>(arm.Result).Text));
    }

    [Fact]
    public void StructuralFoldHidesTheFieldTheAccumulatorMoved()
    {
        var function = Build("""
            module Probe.Trees
            tag Contact redacts
            shape Tree { Label: String, Other: String, Parts: List<Tree> }
            pure Read(email: @Contact String): String {
              let tree = [1].fold(Tree { Label: "", Other: email, Parts: [] },
                (a, _) => Tree { Label: a.Other, Other: "", Parts: [] })
              return fold tree { Tree { Label: s } => s }
              verify "read" { ("private") == "private" }
            }
            """).Functions.Single();
        var example = Assert.Single(Assert.Single(function.Verifications).Assertions);
        Assert.IsType<DocValue.Redacted>(Assert.IsType<DocExpected.Compares>(example.Expected).Value);
    }

    [Fact]
    public void StructuralFoldShowsAReadOfAPublicSibling()
    {
        var function = Build("""
            module Probe.Trees
            tag Contact redacts
            shape Box { @Contact Email: String, Id: String }
            union Tree { Leaf(Data: Box), More(Child: Tree) }
            pure Read(t: Tree): String {
              return fold t { Leaf(b) => b.Id, More(o) => o }
              verify "read" { (More(Leaf(Box { Email: "a", Id: "b" }))) == "b" }
            }
            """).Functions.Single();
        var example = Assert.Single(Assert.Single(function.Verifications).Assertions);
        Assert.Equal(new DocValue.Shown("\"b\"", "String"), Assert.IsType<DocExpected.Compares>(example.Expected).Value);
        var rule = Assert.IsType<DocRule.Cases>(function.Rule);
        Assert.Equal(["b.Id", "o"], rule.Arms.Select(arm => Assert.IsType<DocValue.Shown>(arm.Result).Text));
    }

    [Theory]
    [InlineData("(flag ? More(Leaf(1)) : Leaf(1))")]
    [InlineData("Build(flag)")]
    public void StructuralFoldHidesAComparisonWhenASecretSelectsTheCase(string input)
    {
        var function = Build($$"""
            module Probe.Trees
            tag Secret redacts
            union Tree { Leaf(Size: Integer), More(Child: Tree) }
            private pure Build(flag: Boolean): Tree { return flag ? More(Leaf(1)) : Leaf(1) }
            pure Depth(flag: @Secret Boolean): Integer {
              return fold {{input}} { Leaf(_) => 1, More(s) => s > 10 ? 100 : s + 1 }
              verify "depth" { (true) == 2 }
            }
            """).Functions.Single(f => f.Name == "Depth");
        var rule = Assert.IsType<DocRule.Cases>(function.Rule);
        Assert.Equal<DocValue>([new DocValue.Shown("1", null), new DocValue.Redacted()], rule.Arms.Select(arm => arm.Result));
    }

    [Fact]
    public void StructuralFoldHidesAProtectedReadInsideAMemberReceiver()
    {
        var function = Build("""
            module Probe.Trees
            tag Secret redacts
            shape Box { Size: Integer }
            union Tree { Leaf(Size: Integer), Wrap(@Secret Child: Tree) }
            private pure Make(n: Integer): Box { return Box { Size: n } }
            pure Read(t: Tree): Integer {
              return fold t { Leaf(n) => Make(n).Size == 123456 ? 2 : 1, Wrap(s) => s }
              verify "read" { (Wrap(Leaf(1))) == 1 }
            }
            """).Functions.Single(f => f.Name == "Read");
        var rule = Assert.IsType<DocRule.Cases>(function.Rule);
        Assert.Equal<DocValue>([new DocValue.Redacted(), new DocValue.Redacted()], rule.Arms.Select(arm => arm.Result));
    }

    [Fact]
    public void StructuralFoldHidesAFieldComparisonWhenASecretSelectsTheCase()
    {
        var function = Build("""
            module Probe.Trees
            tag Secret redacts
            shape Summary { @Secret Email: String, Total: Integer }
            union Tree { Leaf(Size: Integer), Wrap(Child: Tree) }
            pure Read(flag: @Secret Boolean, info: @Secret String): Summary {
              return fold (flag ? Wrap(Leaf(1)) : Leaf(1)) {
                Leaf(_) => Summary { Email: info, Total: 1 }
                Wrap(s) => Summary { Email: "test", Total: s.Total == 123456 ? 2 : 1 }
              }
              verify "read" { (true, "secret") == Summary { Email: "test", Total: 1 } }
            }
            """).Functions.Single();
        var rule = Assert.IsType<DocRule.Cases>(function.Rule);
        Assert.Equal<DocValue>([new DocValue.Redacted(), new DocValue.Redacted()], rule.Arms.Select(arm => arm.Result));
    }

    [Fact]
    public void StructuralFoldHidesTheLengthOfAListFromAProtectedInput()
    {
        var function = Build("""
            module Probe.Trees
            tag Secret redacts
            shape Tree { Parts: List<Tree> }
            pure Count(xs: @Secret List<Integer>): Integer {
              let root = Tree { Parts: xs.map(_ => Tree { Parts: [] }) }
              return fold root { Tree { Parts: ps } => ps.Length == 123456 ? 0 : 1 }
              verify "count" { ([1]) == 1 }
            }
            """).Functions.Single();
        var rule = Assert.IsType<DocRule.Cases>(function.Rule);
        Assert.IsType<DocValue.Redacted>(Assert.Single(rule.Arms).Result);
    }

    [Theory]
    [InlineData("ps.sum(_ => 1)")]
    [InlineData("[ps].Flatten.sum(_ => 1)")]
    [InlineData("Map<Integer, Integer> { ps.Length: 1, 1: 2 }.Length")]
    [InlineData("match [ps.Length, 0].groupBy(x => x).get(0) { Some(g) => g.Length, None => 0 }")]
    public void StructuralFoldHidesTheCountOfProtectedChildren(string count)
    {
        var function = Build($$"""
            module Probe.Trees
            tag Secret redacts
            shape Tree { Parts: List<Tree> }
            pure Read(t: @Secret Tree): Integer {
              return fold t { Tree { Parts: ps } => {{count}} }
              verify "read" { (Tree { Parts: [Tree { Parts: [] }] }) == 1 }
            }
            """).Functions.Single();
        var example = Assert.Single(Assert.Single(function.Verifications).Assertions);
        Assert.IsType<DocValue.Redacted>(Assert.IsType<DocExpected.Compares>(example.Expected).Value);
    }

    [Fact]
    public void StructuralFoldHidesAComparisonAfterALocalDecisionSelectsTheCase()
    {
        var function = Build("""
            module Probe.Trees
            tag Secret redacts
            shape Config { @Secret Pin: Integer }
            union Tree { Leaf, More(Child: Tree) }
            private pure Choose(c: Config): Boolean { return c.Pin == 4711 ? true : false }
            pure Depth(c: Config): Integer {
              let choice = Choose(c)
              let flag = choice
              return fold More(flag ? More(Leaf) : Leaf) {
                Leaf => 1
                More(s) => s == 2 ? 42 : s + 1
              }
              verify "depth" { (Config { Pin: 4711 }) == 42 }
            }
            """).Functions.Single(f => f.Name == "Depth");
        var rule = Assert.IsType<DocRule.Cases>(function.Rule);
        Assert.Equal<DocValue>([new DocValue.Shown("1", null), new DocValue.Redacted()], rule.Arms.Select(arm => arm.Result));
    }

    [Fact]
    public void StructuralFoldHidesAComparisonWithAProtectedChildCount()
    {
        var function = Build("""
            module Probe.Trees
            tag Secret redacts
            shape Tree { Parts: List<Tree> }
            pure Read(tree: @Secret Tree): Integer {
              return fold tree { Tree { Parts: ps } => ps.Length == 123456 ? 0 : 1 }
              verify "read" { (Tree { Parts: [Tree { Parts: [] }] }) == 1 }
            }
            """).Functions.Single();
        var rule = Assert.IsType<DocRule.Cases>(function.Rule);
        Assert.IsType<DocValue.Redacted>(Assert.Single(rule.Arms).Result);
    }

    [Theory]
    [InlineData("t: @Secret Tree", "t", "More(Leaf(5))")]
    [InlineData("box: Box", "box.Root", "Box { Root: More(Leaf(5)) }")]
    [InlineData("t: @Secret Tree", "More(t)", "Leaf(5)")]
    public void StructuralFoldHidesAComparisonWithAProtectedChild(string parameter, string tree, string input)
    {
        var function = Build($$"""
            module Probe.Trees
            tag Secret redacts
            union Tree { Leaf(Size: Integer), More(Child: Tree) }
            shape Box { @Secret Root: Tree }
            pure Depth({{parameter}}): Integer {
              let root = {{tree}}
              return fold root { Leaf(_) => 1, More(s) => s > 10 ? 100 : s + 1 }
              verify "depth" { ({{input}}) == 2 }
            }
            """).Functions.Single();
        var example = Assert.Single(Assert.Single(function.Verifications).Assertions);
        Assert.IsType<DocValue.Redacted>(Assert.IsType<DocExpected.Compares>(example.Expected).Value);
        var rule = Assert.IsType<DocRule.Cases>(function.Rule);
        Assert.Equal<DocValue>([new DocValue.Shown("1", null), new DocValue.Redacted()], rule.Arms.Select(arm => arm.Result));
    }

    [Fact]
    public void StructuralFoldHidesAResultFromAProtectedChild()
    {
        var function = Build("""
            module Probe.Trees
            tag Secret redacts
            union Tree { Leaf(Email: String), More(@Secret Child: Tree) }
            pure Label(tree: Tree): String {
              return fold tree { Leaf(e) => e, More(s) => s + "!" }
              verify "nested" { (More(Leaf("private"))) == "private!" }
            }
            """).Functions.Single();
        var example = Assert.Single(Assert.Single(function.Verifications).Assertions);
        Assert.IsType<DocValue.Redacted>(Assert.IsType<DocExpected.Compares>(example.Expected).Value);
        var rule = Assert.IsType<DocRule.Cases>(function.Rule);
        Assert.Equal<DocValue>([new DocValue.Redacted(), new DocValue.Redacted()], rule.Arms.Select(arm => arm.Result));
    }

    [Fact]
    public void StructuralFoldHidesAProtectedResultInEveryParent()
    {
        var function = Build("""
            module Probe.Trees
            tag Secret redacts
            shape Box { @Secret Email: String }
            union Tree { Leaf, More(Child: Tree), Other }
            pure Label(tree: Tree, box: Box): String {
              return fold tree {
                Leaf => box.Email
                More(s) => s + "!"
                Other => "public"
              }
              verify "nested" { (More(Leaf), Box { Email: "e" }) == "e!" }
            }
            """).Functions.Single();
        var rule = Assert.IsType<DocRule.Cases>(function.Rule);
        Assert.Equal<DocValue>([new DocValue.Redacted(), new DocValue.Redacted(), new DocValue.Shown("\"public\"", null)],
            rule.Arms.Select(arm => arm.Result));
    }

    [Fact]
    public void SameNamedFieldsUseTheirOwnProtection()
    {
        var functions = Build("""
            module Probe.Fees
            tag Secret redacts
            shape Order {
              Zip: String
              Total: Integer
            }
            shape SealedOrder {
              @Secret Zip: String
              Total: Integer
            }
            pure Fee(order: Order): Integer {
              return match order.Zip {
                "00000" => 1
                _ => 5
              }
              verify "rows" {
                (Order { Zip: "00000", Total: 5 }) == 1
                (Order { Zip: "10001", Total: 2 }) == 5
              }
            }
            pure SealedFee(order: SealedOrder): Integer {
              return match order.Zip {
                "94731" => 1
                _ => 5
              }
              verify "rows" {
                (SealedOrder { Zip: "94731", Total: 5 }) == 1
                (SealedOrder { Zip: "10001", Total: 2 }) == 5
              }
            }
            """).Functions;
        Assert.Equal<DocValue>([new DocValue.Shown("\"00000\"", null), new DocValue.Redacted()],
            functions.Select(f => Assert.IsType<DocRule.Cases>(f.Rule).Arms[0].Pattern));
    }

    [Fact]
    public void TheDefaultOmitsTheWholeBody()
    {
        var function = Build("""
            module Probe.Default
            pure Limit(n: Integer): Integer {
              if (n == 1) { return 1 }
              if (n == 2) { return 2 }
              return 3
              verify "cases" {
                (1) == 1
                (2) == 2
                (3) == 3
              }
            }
            """).Functions.Single();
        Assert.Null(function.Rule);
        Assert.Single(function.Verifications);
    }

    [Theory]
    [InlineData("none", false)]
    [InlineData("links", false)]
    [InlineData("embedded", true)]
    public void NestedCaseBlocksNeedEmbeddedSource(string mode, bool show)
    {
        var function = Build("""
            module Probe.Cases
            pure Price(n: Integer): Integer {
              match n {
                1 => {
                  let fee = 567811
                  return fee + n
                }
                _ => return 0
              }
              verify "prices" {
                (1) == 567812
                (0) == 0
              }
            }
            """, mode).Functions.Single();
        var cases = Assert.IsType<DocRule.Cases>(function.Rule);
        Assert.Equal(2, cases.Arms.Count);
        if (show)
            Assert.Contains("567811", Assert.IsType<DocValue.Shown>(cases.Arms[0].Result).Text, StringComparison.Ordinal);
        else
            Assert.IsType<DocValue.Redacted>(cases.Arms[0].Result);
        Assert.Equal(new DocValue.Shown("0", null), cases.Arms[1].Result);
    }

    private static DocModule Build(string source, string? mode = null)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(module.SyntaxTree.Diagnostics);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var config = mode is null ? null : TrulicProjectConfig.Empty with { Docs = DocsConfig.Default with { Source = mode } };
        return DocSystemBuilder.Build([module], analysis, config).System.Modules.Single();
    }
}
