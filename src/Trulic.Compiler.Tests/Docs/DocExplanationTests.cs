using System.Text.Json.Nodes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Docs;

public sealed class DocExplanationTests
{
    private static DocBuild Build(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return DocSystemBuilder.Build([module], analysis);
    }

    [Theory]
    [InlineData(">", "<", "greater than", "at most")]
    [InlineData(">=", "<=", "at least", "less than")]
    [InlineData("<", ">", "less than", "at least")]
    [InlineData("<=", ">=", "at most", "greater than")]
    [InlineData("==", "==", "equal to", "different from")]
    [InlineData("!=", "!=", "different from", "equal to")]
    public void EachSideOfTheBoundaryHasAnExactCondition(string op, string reversed, string yes, string no)
    {
        var atLimit = op is "==" or "<=" or ">=" ? 12 : 5;
        var docs = Build($$"""
            module Shop.Fees
            /// The price always changes above 99.
            pure Fee(weightKg: Integer): Integer
            {
              return weightKg {{op}} 20 ? 12 : 5

              verify "over 99" { (20) == {{atLimit}} }
            }
            pure Reversed(weightKg: Integer): Integer
            {
              if (20 {{reversed}} weightKg) { return 12 } return 5

              verify "over 99" { (20) == {{atLimit}} }
            }
            """).System;
        var module = Assert.Single(docs.Modules);
        var layer = Assert.IsType<DocExplanations>(docs.Explanations);
        Assert.Equal("en", layer.Language);
        Assert.Equal(new[] { "Shop.Fees.Fee", "Shop.Fees.Reversed" }, layer.Items.Keys);
        var markdown = DocumentationMarkdownEmitter.Emit(docs, module);
        foreach (var function in module.Functions)
        {
            var rule = Assert.IsType<DocRule.Conditional>(function.Rule);
            var test = Assert.IsType<DocParameterTest>(rule.Test);
            Assert.Equal(("weightKg", op, "20"), (test.Parameter, test.Operator.Text(), test.Literal));
            Assert.Equal(new DocBranchLabels($"weightKg is {yes} 20", $"weightKg is {no} 20"), layer.Items[rule.ThenOutcome.Owner]);
        }
        Assert.Equal(new[]
        {
            $"| weightKg is {yes} 20 (`weightKg {op} 20`) | `12` |",
            $"| weightKg is {no} 20 | `5` |",
            $"| weightKg is {yes} 20 (`20 {reversed} weightKg`) | `12` |",
            $"| weightKg is {no} 20 | `5` |",
        }, markdown.Split('\n').Where(line => line.StartsWith("| weightKg is ", StringComparison.Ordinal)));
        var plain = docs with { Explanations = null };
        var json = JsonNode.Parse(DocumentationJsonEmitter.Emit(docs))!.AsObject();
        Assert.True(json.Remove("explanations"));
        Assert.True(JsonNode.DeepEquals(json, JsonNode.Parse(DocumentationJsonEmitter.Emit(plain))));
        Assert.DoesNotContain("weightKg is", DocumentationMarkdownEmitter.Emit(plain, module));
    }

    [Theory]
    [InlineData("n <= 0xFF", "0xFF")]
    [InlineData("0xFF >= n", "0xFF")]
    [InlineData("n <= -20", "-20")]
    [InlineData("-20 >= n", "-20")]
    public void SignedAndHexadecimalLimitsKeepTheirValue(string condition, string limit)
    {
        var docs = Build($$"""
            module Shop.Limits
            pure Fee(n: Integer): Integer
            {
              return {{condition}} ? 1 : 0

              verify "low" { (-30) == 1 }
            }
            """).System;
        var rule = Assert.IsType<DocRule.Conditional>(docs.Modules.Single().Functions.Single().Rule);
        Assert.Equal(new DocParameterTest("n", DocComparison.LessOrEqual, limit), rule.Test);
        Assert.Equal(new DocBranchLabels($"n is at most {limit}", $"n is greater than {limit}"),
            Assert.Single(docs.Explanations!.Items).Value);
    }

    [Fact]
    public void MarkdownCannotChangeWhichParameterControlsTheBranch()
    {
        var docs = Build("""
            module Shop.Flags
            pure Fee(_vip_: Boolean, vip: Boolean): Boolean
            {
              return _vip_ ? vip : false

              verify "standard" { (false, true) == false }
            }
            pure Cost(_vip_: Boolean, vip: Boolean): Boolean
            { return _vip_ ? match vip {
                true => true
                false => false
              } : false

              verify "standard" { (false, true) == false }
            }
            """).System;
        var module = Assert.Single(docs.Modules);
        var markdown = DocumentationMarkdownEmitter.Emit(docs, module);
        var html = DocumentationHtmlEmitter.Emit(docs, [new("flags", module.Name, markdown, module.Name)], "");
        foreach (var value in new[] { "true", "false" })
        {
            Assert.Equal(2, markdown.Split($@"\_vip\_ is {value}").Length - 1);
            Assert.Equal(2, html.Split($"_vip_ is {value}").Length - 1);
        }
        Assert.DoesNotContain("<em>vip</em>", html);
    }

    [Fact]
    public void TheWorkspaceSeparatesSameNamedRulesAndKeepsDecimalPrecision()
    {
        var first = Build("""
            module Accounts.Limits
            pure Fee(rate: Decimal): Integer
            {
              return rate >= 0.50_00 ? 1 : 0

              verify "fee" { (0.50) == 1 }
            }
            """);
        var second = Build("""
            module Shop.Limits
            pure Fee(member: Boolean): Integer
            {
              return !member ? 1 : 0

              verify "fee" { (true) == 0 }
            }
            pure Waive(member: Boolean): Integer
            {
              return member ? 1 : 0

              verify "fee" { (true) == 1 }
            }
            """);
        var docs = DocSystemBuilder.Merge([new("shop", second), new("accounts", first)], new Dictionary<string, string>());
        var items = Assert.IsType<DocExplanations>(docs.Explanations).Items;
        Assert.Equal(new[] { "Accounts.Limits.Fee", "Shop.Limits.Fee", "Shop.Limits.Waive" }, items.Keys);
        Assert.Equal(new DocBranchLabels("rate is at least 0.5000", "rate is less than 0.5000"), items["Accounts.Limits.Fee"]);
        Assert.Equal(new DocBranchLabels("member is false", "member is true"), items["Shop.Limits.Fee"]);
        Assert.Equal(new DocBranchLabels("member is true", "member is false"), items["Shop.Limits.Waive"]);
    }

    [Fact]
    public void HiddenAndCompoundConditionsHaveNoDerivedWording()
    {
        var docs = Build("""
            module Shop.Rules
            tag Secret propagates redacts
            pure Protected(pin: @Secret Integer): Integer
            {
              return pin > 78123456 ? 1 : 0

              verify "code" { (1) == 0 }
            }
            pure Inside(n: Integer): Integer
            {
              return n > 1 && n < 20 ? 1 : 0

              verify "range" { (1) == 0 }
            }
            """).System;
        var module = Assert.Single(docs.Modules);
        Assert.Null(docs.Explanations);
        var rules = module.Functions.Select(f => Assert.IsType<DocRule.Conditional>(f.Rule)).ToArray();
        Assert.All(rules, r => Assert.Null(r.Test));
        Assert.IsType<DocValue.Redacted>(rules[0].Condition);
        Assert.Equal("n > 1 && n < 20", Assert.IsType<DocValue.Shown>(rules[1].Condition).Text);
        var markdown = DocumentationMarkdownEmitter.Emit(docs, module);
        var html = DocumentationHtmlEmitter.Emit(docs, [new("rules", module.Name, markdown, module.Name)], "");
        foreach (var output in new[] { DocumentationJsonEmitter.Emit(docs), markdown, html })
            Assert.DoesNotContain("78123456", output);
    }
}
