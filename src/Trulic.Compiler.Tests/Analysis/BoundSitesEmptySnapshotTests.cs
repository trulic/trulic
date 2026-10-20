using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

public class BoundSitesEmptySnapshotTests
{
    [Fact]
    public void EmptyLetSnapshots_ShareOneImmutableMapAcrossSitesAndWalks()
    {
        var module = TrulicParser.Parse("module Empty pure Use(input: Integer): Integer { return input + input; }");
        var root = Assert.Single(CodeRootEnumerator.Enumerate(module));
        var analysis = ModuleAnalysis.Build(module);
        var first = BoundSites.Collect(root, analysis, static node => node is IdentifierExpr);
        var second = BoundSites.Collect(root, analysis, static node => node is IdentifierExpr);

        Assert.Equal(2, first.Count);
        Assert.Equal(2, second.Count);
        Assert.All(first.Concat(second), site =>
        {
            Assert.Same(first[0].Lets, site.Lets);
            Assert.Empty(site.Lets);
            Assert.Empty(site.Lets.Keys);
            Assert.Empty(site.Lets.Values);
            Assert.False(site.Lets.ContainsKey("missing"));
            Assert.False(site.Lets.TryGetValue("missing", out _));
            Assert.Throws<KeyNotFoundException>(() => site.Lets["missing"]);
            Assert.Same(root.Node, site.Root);
            Assert.Equal("Integer", site.Scope["input"]);
        });
    }

    [Fact]
    public void EmptyLetSnapshots_RejectGenericAndNonGenericMutation()
    {
        var module = TrulicParser.Parse("module Empty pure Use(): Integer { return 1; }");
        var root = Assert.Single(CodeRootEnumerator.Enumerate(module));
        var site = Assert.Single(BoundSites.Collect(root, ModuleAnalysis.Build(module), static node => node is LiteralExpr));
        if (site.Lets is IDictionary<string, AstNode> generic)
        {
            Assert.Throws<NotSupportedException>(() => generic.Add("injected", site.Node));
            Assert.Throws<NotSupportedException>(() => generic["injected"] = site.Node);
            Assert.Throws<NotSupportedException>(() => generic.Remove("injected"));
            Assert.Throws<NotSupportedException>(() => generic.Clear());
        }
        if (site.Lets is ICollection<KeyValuePair<string, AstNode>> collection)
        {
            Assert.Throws<NotSupportedException>(() => collection.Add(new("injected", site.Node)));
            Assert.Throws<NotSupportedException>(() => collection.Remove(new("injected", site.Node)));
        }
        if (site.Lets is IDictionary untyped)
        {
            Assert.Throws<NotSupportedException>(() => untyped.Add("injected", site.Node));
            Assert.Throws<NotSupportedException>(() => untyped["injected"] = site.Node);
            Assert.Throws<NotSupportedException>(() => untyped.Remove("injected"));
            Assert.Throws<NotSupportedException>(() => untyped.Clear());
        }
        Assert.Empty(site.Lets);
        var repeated = Assert.Single(BoundSites.Collect(root, ModuleAnalysis.Build(module), static node => node is LiteralExpr));
        Assert.Same(site.Lets, repeated.Lets);
        Assert.Empty(repeated.Lets);
    }

    [Fact]
    public void NonEmptyLetSnapshots_PreserveEachSequentialInitializer()
    {
        var module = TrulicParser.Parse("""
            module Snapshot
            pure Use(input: Integer): Integer {
              let first: Integer = input;
              let second: Integer = first;
              return second + second;
            }
            """);
        var root = Assert.Single(CodeRootEnumerator.Enumerate(module));
        var declarations = Assert.IsType<Block>(root.Node).Statements.OfType<LetStatement>().ToArray();
        var sites = BoundSites.Collect(root, ModuleAnalysis.Build(module), static node => node is IdentifierExpr);

        Assert.Equal(2, declarations.Length);
        Assert.Equal(new[] { "input", "first", "second", "second" }, sites.Select(site => Assert.IsType<IdentifierExpr>(site.Node).Name));
        Assert.Equal(new[] { 0, 1, 2, 2 }, sites.Select(site => site.Lets.Count));
        for (var index = 1; index < sites.Count; index++)
        {
            Assert.Equal(Enumerable.Range(0, Math.Min(index, 2)).Select(value => declarations[value].Name).Order(StringComparer.Ordinal), sites[index].Lets.Keys.Order(StringComparer.Ordinal));
            foreach (var declaration in declarations.Take(Math.Min(index, 2)))
                Assert.Same(declaration.Value, sites[index].Lets[declaration.Name]);
        }
        AssertMutationStaysLocal(sites[2], sites[3], sites[0]);
        Assert.Empty(sites[0].Lets);
    }

    [Fact]
    public void ShadowedLetSnapshots_DropInvalidEquationsAndRetainCapturedValues()
    {
        var module = TrulicParser.Parse("""
            module Shadowing
            pure Use(input: Integer): Integer {
              let value: Integer = input;
              let captured: Integer = value;
              let value: Integer = 1;
              return captured + value;
            }
            """);
        var root = Assert.Single(CodeRootEnumerator.Enumerate(module));
        var declarations = Assert.IsType<Block>(root.Node).Statements.OfType<LetStatement>().ToArray();
        var sites = BoundSites.Collect(root, ModuleAnalysis.Build(module),
            static node => node is IdentifierExpr { Name: "captured" or "value" });

        Assert.Equal(3, sites.Count);
        Assert.Equal("value", Assert.IsType<IdentifierExpr>(sites[0].Node).Name);
        Assert.Same(declarations[0].Value, Assert.Single(sites[0].Lets).Value);
        Assert.Equal(new[] { "captured", "value" }, sites.Skip(1).Select(site => Assert.IsType<IdentifierExpr>(site.Node).Name));
        foreach (var site in sites.Skip(1))
        {
            var equation = Assert.Single(site.Lets);
            Assert.Equal("value", equation.Key);
            Assert.Same(declarations[2].Value, equation.Value);
            Assert.Equal(new[] { "captured", "value" }, site.BindingInitializers.Keys.Order(StringComparer.Ordinal));
            Assert.Same(declarations[0].Value, site.BindingInitializers["captured"]);
            Assert.Same(declarations[2].Value, site.BindingInitializers["value"]);
        }
        AssertMutationStaysLocal(sites[1], sites[2], sites[0]);
    }

    [Fact]
    public void UntypedLetFiltering_PreservesOnlyCapturedInitializer()
    {
        var module = TrulicParser.Parse("""
            module Filtering
            pure Use(flag: Boolean, input: Integer): Integer {
              let unknown = if (flag) { 1 } else { "text" };
              return input + input;
            }
            """);
        var root = Assert.Single(CodeRootEnumerator.Enumerate(module));
        var sites = BoundSites.Collect(root, ModuleAnalysis.Build(module),
            static node => node is IdentifierExpr { Name: "input" });

        Assert.Equal(2, sites.Count);
        Assert.All(sites, site =>
        {
            Assert.Empty(site.Lets);
            Assert.Equal("unknown", Assert.Single(site.BindingInitializers).Key);
            Assert.Contains("unknown", site.Binders);
        });
        AssertMutationStaysLocal(sites[0], sites[1]);
    }

    private static void AssertMutationStaysLocal(BoundSite changed, params BoundSite[] others)
    {
        if (changed.Lets is not IDictionary<string, AstNode> { IsReadOnly: false } mutable) return;
        var expected = others.Select(site => site.Lets.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray()).ToArray();
        mutable.Add("injected", changed.Node);
        for (var index = 0; index < others.Length; index++)
            Assert.Equal(expected[index], others[index].Lets.OrderBy(pair => pair.Key, StringComparer.Ordinal));
        Assert.True(mutable.Remove("injected"));
    }

}
