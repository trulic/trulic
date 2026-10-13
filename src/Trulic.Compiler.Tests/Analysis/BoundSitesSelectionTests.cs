using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

public class BoundSitesSelectionTests
{
    [Fact]
    public void Selection_UsesTheNormalizedRoot()
    {
        var module = TrulicParser.Parse("module Selection shape Box { Value: Integer }");
        var analysis = ModuleAnalysis.Build(module);
        var expression = TrulicParser.ParseExpression("self.Value");
        var scope = new Dictionary<string, string>(StringComparer.Ordinal) { ["Value"] = "Integer" };
        var root = new ExpressionRoot(expression, scope);

        var site = Assert.Single(BoundSites.Collect(root, analysis, static node => node is IdentifierExpr));

        Assert.Equal("Value", Assert.IsType<IdentifierExpr>(site.Node).Name);
        Assert.Same(site.Node, site.Root);
        Assert.Equal("Integer", site.Scope["Value"]);
        Assert.Empty(BoundSites.Collect(root, analysis, static node => node is MemberAccessExpr));
    }
    [Fact]
    public void EmptySelection_DoesNotAllocateBindingState()
    {
        var statements = string.Join("\n", Enumerable.Range(0, 60)
            .Select(index => $"let value{index}: Integer = input + {index};"));
        var module = TrulicParser.Parse($"module Selection pure Read(input: Integer): Integer {{ {statements} return input; }}");
        var root = CodeRootEnumerator.Enumerate(module).Single();
        var analysis = ModuleAnalysis.Build(module);
        var binders = new HashSet<string>(StringComparer.Ordinal);

        Collect();
        CollectBinders();
        var before = GC.GetAllocatedBytesForCurrentThread();
        Collect();
        var emptyBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        CollectBinders();
        var binderBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(60, binders.Count);
        Assert.True(emptyBytes < binderBytes * 0.8,
            $"Empty selection allocates {emptyBytes} bytes; the binding walk allocates {binderBytes} bytes.");

        void Collect() => Assert.Empty(BoundSites.Collect(root, analysis, static node => node is MatchExpr));
        void CollectBinders()
        {
            binders.Clear();
            Assert.Empty(BoundSites.Collect(root.Node, root.Scope, analysis, root.InitialGuards,
                static node => node is MatchExpr, binders, root.Types));
        }
    }
}
