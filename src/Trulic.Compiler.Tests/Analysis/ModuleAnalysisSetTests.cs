using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

public class ModuleAnalysisSetTests
{
    [Theory]
    [InlineData("Box", "T")]
    [InlineData("Probe.Box", "T")]
    [InlineData("Box", "Item")]
    [InlineData("Probe.Box", "Item")]
    public void UninstantiatedGenericField_PreservesItsTypeParameter(string owner, string parameter)
    {
        var module = TrulicParser.Parse($"module Probe\nshape Box<{parameter}> {{ Value: {parameter}\nNumber: Integer }}");
        Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics);
        var analysis = ModuleAnalysis.Build(module, [module]);
        Assert.Equal(parameter, analysis.MemberBaseTypeName(owner, "Value"));
        Assert.Equal("Integer", analysis.MemberBaseTypeName(owner, "Number"));
        Assert.Null(analysis.MemberBaseTypeName(owner, "Missing"));
    }

    [Fact]
    public void Build_OwnsOneAnalysisPerRewrittenModuleAndTheCompleteClosure()
    {
        var original = new[]
        {
            TrulicParser.Parse("""
                module Shared.Types
                type Count: Integer
                shape Box { Value: Count }
                union State { Ready(Value: Count) }
                pure Make(): Count { return 1; }
                """),
            TrulicParser.Parse("""
                module App.Use
                import Shared.Types { Box, Count, State, Make }
                pure Read(box: Box): Count { return Make(); }
                """),
        };
        var lookup = UfcsRewriter.BuildModuleLookup(original);
        var emits = UfcsRewriter.BuildCalleeEmits(original);
        var rewritten = original.Select(module => UfcsRewriter.RewriteModule(
            module, allModules: original, moduleLookup: lookup, calleeEmits: emits)).ToList();

        var owner = ModuleAnalysisSet.Build(rewritten);
        var shared = owner.For(rewritten[0]);
        var app = owner.For(rewritten[1]);

        Assert.Same(app, owner.For(rewritten[1]));
        Assert.NotSame(shared, app);
        Assert.Equal("Integer", app.BaseTypeName("Count"));
        Assert.Equal("Integer", app.MemberBaseTypeName("Box", "Value"));
        Assert.Equal("Count", app.VariantPayloadTypeName("State", "Ready", 0));
        var call = rewritten[1].Declarations.OfType<FunctionDecl>()
            .SelectMany(function => Descendants(function.Body!))
            .OfType<CallExpr>()
            .Single();
        Assert.Equal("Count", app.CallReturnTypeName(call.Target));
        Assert.Throws<ArgumentException>(() => owner.For(original[1]));
        Assert.Throws<ArgumentException>(() => owner.For(
            TrulicParser.Parse("module App.Use")));
    }

    private static System.Collections.Generic.IEnumerable<AstNode> Descendants(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var descendant in Descendants(child))
                yield return descendant;
    }
}
