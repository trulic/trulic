using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Docs;

/// <summary>The rule a function body documents as, for each way the statement grammar writes a decision.</summary>
public sealed class DocRuleShapeTests
{
    private const string Source = """
        module Probe.Shapes

        error E {
          Off
        }

        pure IfElse(flag: Boolean): Integer
        {
          if (flag) {
            return 1
          } else {
            return 2
          }

          verify "v" {
            (true) == 1
            (false) == 2
          }
        }

        pure IfThenReturn(flag: Boolean): Integer
        {
          if (flag) {
            return 1
          }
          return 2

          verify "v" {
            (true) == 1
            (false) == 2
          }
        }

        pure MatchWithReject(flag: Boolean): Integer
          rejects E
        {
          match flag {
            true => return 1
            false => reject E.Off
          }

          verify "v" {
            (true) == 1
            (false) rejects E.Off
          }
        }

        pure Add(flag: Boolean): Integer
          rejects E
        {
          let value = MatchWithReject(flag)
          return value + 1

          verify "v" {
            (true) == 2
            (false) rejects E.Off
          }
        }

        pure Chain(n: Integer): Integer
        {
          if (n == 1) {
            return 1
          } else if (n == 2) {
            return 2
          }
          return 3

          verify "v" {
            (1) == 1
            (2) == 2
            (3) == 3
          }
        }

        union Tree { Leaf, More(Child: Tree) }
        pure Depth(tree: Tree): Integer {
          return fold tree { Leaf => 1, More(n) => n + 1 }
          verify "one" { (Leaf) == 1 }
        }
        """;

    [Fact]
    public void DocumentedOperations_DescribeOnlyTheOperationsInTheRule()
    {
        var module = TrulicParser.Parse("""
            module Test.Orders
            pure Orders(prices: Map<String, Integer>): List<Option<Integer>> {
              return prices.Entries.map(row => Integer.tryParse(row.Key))

              verify "numeric code" { (Map { "3": 5 }) == [Some(3)] }
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics);
        var system = DocSystemBuilder.Build([module], analysis,
            config: TrulicProjectConfig.Empty with { Docs = DocsConfig.Default with { Source = DocsConfig.Embedded } }).System;
        var orders = Assert.Single(system.Modules);
        var notes = Assert.Single(orders.Functions).Operations;
        Assert.Equal(["Integer.tryParse", "Map.Entries"], notes.Select(note => note.Name));
        var markdown = Trulic.Compiler.CodeGen.DocumentationMarkdownEmitter.Emit(system, orders);
        Assert.Equal(["`Integer.tryParse` An optional sign and ASCII digits must fit an Integer. Other inputs give None.",
            "`Map.Entries` Each MapEntry holds its Key and Value. Entries follow ascending key order."],
            markdown.Split('\n').Where(line => line.StartsWith("`Integer.tryParse`", StringComparison.Ordinal)
                || line.StartsWith("`Map.Entries`", StringComparison.Ordinal)));
    }

    private static DocRule? RuleOf(string name)
    {
        var module = TrulicParser.Parse(Source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return DocSystemBuilder.Build([module], analysis, config: TrulicProjectConfig.Empty with { Docs = DocsConfig.Default with { Source = DocsConfig.Embedded } }).System.Modules.Single().Functions.Single(f => f.Name == name).Rule;
    }

    [Theory]
    [InlineData("IfElse", 9)]
    [InlineData("IfThenReturn", 23)]
    public void AnIfThatReturnsOneOfTwoValues_IsAConditional(string name, int ifLine)
    {
        var rule = Assert.IsType<DocRule.Conditional>(RuleOf(name));

        Assert.Equal(new DocValue.Shown("flag", null), rule.Condition);
        Assert.Equal(new DocValue.Shown("1", null), rule.Then);
        Assert.Equal(new DocValue.Shown("2", null), rule.Else);
        Assert.Equal((ifLine, 3, BranchSiteKind.If, 1), (rule.ThenOutcome.Line, rule.ThenOutcome.Column, rule.ThenOutcome.Kind, rule.ThenOutcome.Ordinal));
        Assert.Equal((ifLine, 3, BranchSiteKind.If, 0), (rule.ElseOutcome.Line, rule.ElseOutcome.Column, rule.ElseOutcome.Kind, rule.ElseOutcome.Ordinal));
    }

    [Fact]
    public void AStatementMatch_IsCases_WithEachReturnedValueAndEachOtherArmAsWritten()
    {
        var rule = Assert.IsType<DocRule.Cases>(RuleOf("MatchWithReject"));

        Assert.False(rule.IsFold);
        Assert.Equal(["1", "reject E.Off"], rule.Arms.Select(arm => Assert.IsType<DocValue.Shown>(arm.Result).Text));
    }

    [Fact]
    public void AStructuralFoldDescribesChildResults()
    {
        var rule = Assert.IsType<DocRule.Cases>(RuleOf("Depth"));
        Assert.True(rule.IsFold);
        Assert.Equal(new DocValue.Shown("tree", null), rule.Subject);
        Assert.Equal(["1", "n + 1"], rule.Arms.Select(arm => Assert.IsType<DocValue.Shown>(arm.Result).Text));
    }

    [Fact]
    public void ACalculationThatCanReject_KeepsTheWholeSource()
    {
        var rule = Assert.IsType<DocRule.Source>(RuleOf("Add"));
        Assert.Empty(rule.Steps);
        Assert.Equal("""
            {
                let value = MatchWithReject(flag)
                return value + 1
            }
            """, Assert.IsType<DocValue.Shown>(rule.Body).Text);
    }

    [Fact]
    public void AnElseIfChain_IsSource()
    {
        Assert.IsType<DocRule.Source>(RuleOf("Chain"));
    }
}
