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
