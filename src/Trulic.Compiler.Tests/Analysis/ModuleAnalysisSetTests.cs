using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

public class ModuleAnalysisSetTests
{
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
                import Shared.Types { Box, Count, State }
                pure Read(box: Box): Count { return box.Value; }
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
        Assert.Equal("Integer", app.ResolveBaseTypeName("Count"));
        Assert.Equal("Integer", app.MemberBaseTypeName("Box", "Value"));
        Assert.Equal("Count", app.VariantPayloadTypeName("State", "Ready", 0));
        Assert.Throws<ArgumentException>(() => owner.For(original[1]));
        Assert.Throws<ArgumentException>(() => owner.For(
            TrulicParser.Parse("module App.Use")));
    }
}
