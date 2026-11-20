using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class ResultFlowTests
{
    public static IEnumerable<object[]> NestedBuildersAndContainers()
    {
        (string Value, string Other, string Names, string Container)[] builders =
        [
            ("[if (other) { left } else { right }]", "[last]", "left|right", "List"),
            ("Some(if (other) { left } else { right })", "Some(last)", "left|right", "Option"),
            ("List.Repeat(if (other) { left } else { right }, 2)", "[last]", "left|right", "List"),
            ("[if (other) { left } else { right }].add(extra)", "[last]", "left|right|extra", "List"),
            ("values.map(x => if (other) { left } else { right })", "[last]", "left|right", "List"),
        ];
        (string Format, string Prefix, string Whole)[] containers =
        [
            ("Some({0})", "Option/", "Option<{0}>"),
            ("[Some({0})]", "List/Option/", "List<Option<{0}>>"),
            ("Some([{0}])", "Option/List/", "Option<List<{0}>>"),
        ];
        foreach (var builder in builders)
            foreach (var container in containers)
                yield return
                [
                    string.Format(container.Format, $"if (flag) {{ {builder.Value} }} else {{ {builder.Other} }}"),
                    builder.Names + "|" + builder.Other, builder.Container, container.Prefix,
                    string.Format(container.Whole, builder.Container + "<Integer>"),
                ];
    }

    [Theory]
    [MemberData(nameof(NestedBuildersAndContainers))]
    public void NestedResults_PreserveContainerOrderAndDepthBelowTheOutermostBranch(
        string source, string names, string container, string prefix, string whole)
    {
        var value = TrulicParser.ParseExpression(source);
        var branch = Nodes(value).OfType<IfExpr>().First();
        var results = ResultFlow.Results(value);
        var expected = names.Split('|');
        Assert.Equal(expected, results.Select(result => TrulicExpressionFormatter.Format(result.Node)));
        Assert.Equal(Enumerable.Repeat(prefix + container + "/", expected.Length - 1).Append(prefix),
            results.Select(result => result.Containers));
        Assert.Equal(Enumerable.Repeat(container + "/", expected.Length - 1).Append(""),
            results.Select(result => result.Within));
        Assert.All(results, result => Assert.Same(branch, result.Branch));
        Assert.Same(branch, Assert.Single(ResultFlow.OutermostBranches(value)));

        var module = TrulicParser.Parse("module Test.ResultFlow");
        var analysis = ModuleAnalysis.Build(module, [module]);
        var integer = analysis.BuiltInType("Integer", value.Location);
        var branchType = analysis.BuiltInType(container, [integer], value.Location);
        var leafTypes = Enumerable.Repeat(integer, expected.Length - 1).Append(branchType).ToArray();
        for (var i = 0; i < leafTypes.Length; i++)
        {
            Assert.Equal(whole, results[i].Whole(leafTypes[i], analysis).Type.Format());
            Assert.Equal(container + "<Integer>", results[i].InBranch(leafTypes[i], analysis).Type.Format());
        }
    }

    [Theory]
    [InlineData("Some(value)")]
    [InlineData("[value]")]
    [InlineData("List.Repeat(value, 1)")]
    [InlineData("[value].add(value)")]
    [InlineData("[1].map(x => value)")]
    public void UnbranchedBuilders_DefaultResultsPreserveTheirWholeValue(string source)
    {
        var value = TrulicParser.ParseExpression(source);
        var result = Assert.Single(ResultFlow.Results(value));
        Assert.Same(value, result.Node);
        Assert.Equal("", result.Containers);
        Assert.Null(result.Branch);
        Assert.Equal("", result.Within);
    }

    [Fact]
    public void UnbranchedValue_IsItsOwnResultWithoutContainersOrBranchMetadata()
    {
        var value = TrulicParser.ParseExpression("value");
        var result = Assert.Single(ResultFlow.Results(value));
        Assert.Same(value, result.Node);
        Assert.Equal("", result.Containers);
        Assert.Null(result.Branch);
        Assert.Equal("", result.Within);
        Assert.Empty(ResultFlow.OutermostBranches(value));
    }

    [Theory]
    [InlineData("map", false)]
    [InlineData("values.map", true)]
    [InlineData("Lib.values.map", true)]
    [InlineData("values.filter", false)]
    public void QualifiedCallbackPath_RequiresAReceiverAndAResultCallback(string path, bool expected)
    {
        var call = Assert.IsType<CallExpr>(TrulicParser.ParseExpression("values.map(x => x)"));
        var qualified = call with { Target = new QualifiedIdentifierExpr(path.Split('.'), call.Location) };
        var body = ResultFlow.ElementCallbackBody(qualified);
        if (expected)
            Assert.Same(Assert.IsType<LambdaExpr>(call.Arguments[0]).Body, body);
        else
            Assert.Null(body);
    }

    [Theory]
    [InlineData("Some(if (flag) { left } else { right })", "left|right", "Option/", 1)]
    [InlineData("[if (flag) { left } else { right }, last]", "left|right|last", "List/", 1)]
    [InlineData("List.Repeat(if (flag) { left } else { right }, 2)", "left|right", "List/", 1)]
    [InlineData("[if (flag) { left } else { right }].add(if (other) { last } else { final })", "left|right|last|final", "List/", 2)]
    [InlineData("[left].add(if (flag) { right } else { last })", "[left]", "", 0)]
    [InlineData("[1].map(x => if (flag) { left } else { right })", "left|right", "List/", 1)]
    [InlineData("values.map(x => if (flag) { left } else { right })", "left|right", "List/", 1)]
    [InlineData("Lib.values.map(x => if (flag) { left } else { right })", "left|right", "List/", 1)]
    public void Builders_ExposeExactlyTheResultsThatSupplyTheirElements(
        string source, string expectedNames, string containers, int branchCount)
    {
        var value = TrulicParser.ParseExpression(source);
        var expected = expectedNames.Split('|');
        var results = ResultFlow.Results(value);
        Assert.Equal(expected, results.Select(result => TrulicExpressionFormatter.Format(result.Node)));
        Assert.Equal(Enumerable.Repeat(containers, expected.Length), results.Select(result => result.Containers));
        Assert.Equal(branchCount, ResultFlow.OutermostBranches(value).Count);
    }

    [Theory]
    [InlineData("1", false)]
    [InlineData("[]", false)]
    [InlineData("Some(left)", false)]
    [InlineData("if (flag) { left } else { right }", true)]
    [InlineData("Some(if (flag) { left } else { right })", true)]
    [InlineData("[left, if (flag) { right } else { last }]", true)]
    [InlineData("[if (flag) { left } else { right }, last]", true)]
    [InlineData("List.Repeat(left, 2)", false)]
    [InlineData("List.Repeat(if (flag) { left } else { right }, 2)", true)]
    [InlineData("values.map(x => if (flag) { left } else { right })", true)]
    [InlineData("values.filter(x => if (flag) { true } else { false })", false)]
    public void BranchesBelow_RequiresABranchInAResultPosition(string source, bool expected) =>
        Assert.Equal(expected, ResultFlow.BranchesBelow(TrulicParser.ParseExpression(source)));

    [Theory]
    [InlineData("[1].map(x => if (flag) { left } else { right })", true)]
    [InlineData("values.map(x => if (flag) { left } else { right })", true)]
    [InlineData("Lib.values.map(x => if (flag) { left } else { right })", true)]
    [InlineData("map(x => if (flag) { left } else { right })", false)]
    [InlineData("values.filter(x => if (flag) { true } else { false })", false)]
    [InlineData("values.map(1)", false)]
    [InlineData("values.map()", false)]
    [InlineData("value", false)]
    public void ElementCallbackBody_SelectsOnlyTheCallbackThatBuildsTheResult(string source, bool expected)
    {
        var value = TrulicParser.ParseExpression(source);
        var body = ResultFlow.ElementCallbackBody(value);
        if (expected)
            Assert.Same(Nodes(value).OfType<LambdaExpr>().Single().Body, body);
        else
            Assert.Null(body);
    }

    private static IEnumerable<AstNode> Nodes(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var descendant in Nodes(child))
                yield return descendant;
    }
}
