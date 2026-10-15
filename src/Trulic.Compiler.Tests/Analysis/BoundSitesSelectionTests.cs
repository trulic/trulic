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
    public void LetSnapshots_FilterUntypedNamesAndPreserveSequentialBindings()
    {
        var module = TrulicParser.Parse("""
            module Selection
            pure Use(): Integer {
              let kept = 1;
              let kEpt = 2;
              let unknown = Missing();
              let before = kept;
              let kept = "text";
              return 7;
            }
            """);
        var function = Assert.IsType<FunctionDecl>(Assert.Single(module.Declarations));
        var statements = function.Body!.Statements;
        var first = Assert.IsType<LetStatement>(statements[0]);
        var distinct = Assert.IsType<LetStatement>(statements[1]);
        var dependent = Assert.IsType<LetStatement>(statements[3]);
        var replacement = Assert.IsType<LetStatement>(statements[4]);
        var root = Assert.Single(CodeRootEnumerator.Enumerate(module));
        var analysis = ModuleAnalysis.Build(module);
        var sites = BoundSites.Collect(root, analysis, static node => node is LiteralExpr);

        Assert.Equal(4, sites.Count);
        Assert.Same(first.Value, sites[0].Node);
        Assert.Same(distinct.Value, sites[1].Node);
        Assert.Same(replacement.Value, sites[2].Node);
        Assert.Same(Assert.IsType<ReturnStatement>(statements[5]).Value, sites[3].Node);
        Assert.Empty(sites[0].Lets);
        AssertSnapshot(sites[1], ("kept", first.Value));
        AssertSnapshot(sites[2], ("kept", first.Value), ("kEpt", distinct.Value), ("before", dependent.Value));
        AssertSnapshot(sites[3], ("kept", replacement.Value), ("kEpt", distinct.Value));
        Assert.Contains("unknown", sites[3].Binders);
        Assert.False(sites[3].Types.ContainsKey("unknown"));
        Assert.All(sites, site => Assert.Same(root.Node, site.Root));

        static void AssertSnapshot(BoundSite site, params (string Name, AstNode Value)[] expected)
        {
            Assert.Equal(expected.Select(pair => pair.Name).Order(StringComparer.Ordinal),
                site.Lets.Keys.Order(StringComparer.Ordinal));
            foreach (var pair in expected) Assert.Same(pair.Value, site.Lets[pair.Name]);
        }
    }

    [Fact]
    public void LetSnapshots_EmptyMapsStayStableAcrossWalks()
    {
        var module = TrulicParser.Parse("module Selection pure Use(): Integer { return 1 + 2; }");
        var root = Assert.Single(CodeRootEnumerator.Enumerate(module));
        var analysis = ModuleAnalysis.Build(module);
        var sites = BoundSites.Collect(root, analysis, static node => node is LiteralExpr);
        Assert.Equal(2, sites.Count);
        Assert.All(sites, site => Assert.Empty(site.Lets));
        if (sites[0].Lets is IDictionary<string, AstNode> { IsReadOnly: false } mutable)
        {
            mutable.Add("injected", sites[0].Node);
            Assert.Equal("injected", Assert.Single(sites[0].Lets).Key);
            Assert.Empty(sites[1].Lets);
            Assert.True(mutable.Remove("injected"));
        }
        var later = TrulicParser.Parse("module Selection pure Later(): Integer { let value = 3; return value; }");
        var laterRoot = Assert.Single(CodeRootEnumerator.Enumerate(later));
        var laterSite = Assert.Single(BoundSites.Collect(laterRoot, ModuleAnalysis.Build(later),
            static node => node is IdentifierExpr));
        Assert.Equal("value", Assert.Single(laterSite.Lets).Key);
        Assert.All(sites, site => Assert.Empty(site.Lets));
        var repeated = BoundSites.Collect(root, analysis, static node => node is LiteralExpr);
        Assert.Equal(2, repeated.Count);
        Assert.All(repeated, site => Assert.Empty(site.Lets));
    }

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
