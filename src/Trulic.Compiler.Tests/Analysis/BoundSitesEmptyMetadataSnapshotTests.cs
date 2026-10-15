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

public sealed class BoundSitesEmptyMetadataSnapshotTests
{
    private const string EmptySource =
        "module Empty pure Use(input: Integer): Integer { return input + input; }";

    [Fact]
    public void EmptyBindingInitializerSnapshots_ShareAcrossSitesAndWalks()
    {
        var first = Collect(EmptySource);
        var second = Collect(EmptySource);
        Assert.Equal(2, first.Sites.Count);
        Assert.Equal(2, second.Sites.Count);
        foreach (var site in first.Sites.Concat(second.Sites))
        {
            Assert.Same(first.Sites[0].BindingInitializers, site.BindingInitializers);
            Assert.Empty(site.BindingInitializers);
            Assert.Empty(site.BindingInitializers.Keys);
            Assert.Empty(site.BindingInitializers.Values);
            Assert.False(site.BindingInitializers.ContainsKey("missing"));
            Assert.False(site.BindingInitializers.TryGetValue("missing", out _));
            Assert.Throws<KeyNotFoundException>(() => site.BindingInitializers["missing"]);
        }
        Assert.All(first.Sites, site => Assert.Same(first.Root.Node, site.Root));
        Assert.All(second.Sites, site => Assert.Same(second.Root.Node, site.Root));
    }

    [Fact]
    public void EmptyBindingInitializerSnapshots_RejectMutation()
    {
        var site = Collect(EmptySource).Sites[0];
        var map = site.BindingInitializers;
        try
        {
            if (map is IDictionary<string, AstNode> generic)
            {
                Assert.Throws<NotSupportedException>(() => generic.Add("injected", site.Node));
                Assert.Throws<NotSupportedException>(() => generic["injected"] = site.Node);
                Assert.Throws<NotSupportedException>(() => generic.Remove("missing"));
                Assert.Throws<NotSupportedException>(() => generic.Clear());
            }
            if (map is ICollection<KeyValuePair<string, AstNode>> collection)
            {
                Assert.Throws<NotSupportedException>(() => collection.Add(new("injected", site.Node)));
                Assert.Throws<NotSupportedException>(() => collection.Remove(new("missing", site.Node)));
                Assert.Throws<NotSupportedException>(() => collection.Clear());
            }
            if (map is IDictionary untyped)
            {
                Assert.Throws<NotSupportedException>(() => untyped.Add("injected", site.Node));
                Assert.Throws<NotSupportedException>(() => untyped["injected"] = site.Node);
                Assert.Throws<NotSupportedException>(() => untyped.Remove("missing"));
                Assert.Throws<NotSupportedException>(() => untyped.Clear());
            }
            Assert.Empty(map);
            Assert.Empty(Collect(EmptySource).Sites[0].BindingInitializers);
        }
        finally
        {
            if (map is IDictionary<string, AstNode> { IsReadOnly: false } mutable)
                mutable.Clear();
        }
    }

    [Fact]
    public void EmptyUntypedCallbackSnapshots_ShareAcrossSitesAndWalks()
    {
        var first = Collect(EmptySource);
        var second = Collect(EmptySource);
        Assert.Equal(2, first.Sites.Count);
        Assert.Equal(2, second.Sites.Count);
        foreach (var site in first.Sites.Concat(second.Sites))
        {
            var set = site.UntypedCallbacks;
            Assert.Same(first.Sites[0].UntypedCallbacks, set);
            Assert.Empty(set);
            Assert.False(set.Contains("item"));
            Assert.False(set.Contains(null!));
            Assert.True(set.SetEquals(Array.Empty<string>()));
            Assert.False(set.SetEquals(new[] { "item" }));
            Assert.True(set.IsSubsetOf(Array.Empty<string>()));
            Assert.True(set.IsProperSubsetOf(new[] { "item", "Item" }));
            Assert.True(set.IsSupersetOf(Array.Empty<string>()));
            Assert.False(set.IsSupersetOf(new[] { "item" }));
            Assert.False(set.IsProperSupersetOf(Array.Empty<string>()));
            Assert.False(set.Overlaps(new[] { "item", "Item" }));
            var target = new[] { "sentinel" };
            set.CopyTo(target, 1);
            Assert.Equal(new[] { "sentinel" }, target);
        }
    }

    [Fact]
    public void EmptyUntypedCallbackSnapshots_RejectAllMutationRoutes()
    {
        var set = Collect(EmptySource).Sites[0].UntypedCallbacks;
        Action[] mutations =
        [
            () => set.Add("injected"),
            () => set.Remove("missing"),
            () => set.Clear(),
            () => set.UnionWith(new[] { "injected" }),
            () => set.ExceptWith(Array.Empty<string>()),
            () => set.IntersectWith(Array.Empty<string>()),
            () => set.SymmetricExceptWith(new[] { "injected" }),
            () => ((ICollection<string>)set).Add("injected"),
            () => ((ICollection<string>)set).Remove("missing"),
            () => ((ICollection<string>)set).Clear(),
        ];
        try
        {
            Assert.Equal(10, mutations.Length);
            Assert.All(mutations, mutation => Assert.Throws<NotSupportedException>(mutation));
            Assert.Empty(set);
            Assert.Empty(Collect(EmptySource).Sites[0].UntypedCallbacks);
        }
        finally
        {
            if (!set.IsReadOnly) set.Clear();
        }
    }

    [Fact]
    public void BindingInitializerSnapshots_PreserveOrdinalCapturedValuesAndIsolation()
    {
        var (root, sites) = Collect("""
            module Initializers
            pure Use(input: Integer): Integer {
              let item: Integer = input;
              let iTem: Integer = item;
              let captured: Integer = item;
              let item: Integer = 1;
              return captured + item + iTem;
            }
            """);
        var declarations = Assert.IsType<Block>(root.Node).Statements.OfType<LetStatement>().ToArray();
        Assert.Equal(4, declarations.Length);
        Assert.Equal(new[] { "input", "item", "item", "captured", "item", "iTem" },
            sites.Select(site => Assert.IsType<IdentifierExpr>(site.Node).Name));
        Assert.Equal(new[] { 0, 1, 2, 3, 3, 3 }, sites.Select(site => site.BindingInitializers.Count));
        AssertInitializers(sites[0].BindingInitializers);
        AssertInitializers(sites[1].BindingInitializers, ("item", declarations[0].Value));
        AssertInitializers(sites[2].BindingInitializers,
            ("item", declarations[0].Value), ("iTem", declarations[0].Value));
        foreach (var site in sites.Skip(3))
        {
            AssertInitializers(site.BindingInitializers, ("item", declarations[3].Value),
                ("iTem", declarations[0].Value), ("captured", declarations[0].Value));
            Assert.False(site.BindingInitializers.ContainsKey("ITEM"));
            Assert.NotSame(site.Lets, site.BindingInitializers);
        }
        if (sites[3].BindingInitializers is IDictionary<string, AstNode> { IsReadOnly: false } mutable)
        {
            try
            {
                mutable.Add("injected", root.Node);
                Assert.False(sites[4].BindingInitializers.ContainsKey("injected"));
                Assert.Empty(sites[0].BindingInitializers);
                AssertInitializers(sites[1].BindingInitializers, ("item", declarations[0].Value));
            }
            finally { mutable.Remove("injected"); }
        }
    }

    [Fact]
    public void UntypedCallbackSnapshots_PreserveOrdinalAndShadowedScope()
    {
        var (_, sites) = Collect("""
            module Callbacks
            pure Use(unknown: Integer, other: Integer, known: List<Integer>): Boolean {
              return unknown.any(item => other.any(Item => item == Item) || known.any(item => item == 0) || item == 0);
            }
            """);
        Assert.Equal(new[] { "unknown", "other", "item", "Item", "known", "item", "item" },
            sites.Select(site => Assert.IsType<IdentifierExpr>(site.Node).Name));
        string[][] expected = [[], ["item"], ["Item", "item"], ["Item", "item"], ["item"], [], ["item"]];
        Assert.Equal(7, sites.Count);
        for (var index = 0; index < expected.Length; index++)
            Assert.Equal(expected[index], sites[index].UntypedCallbacks.Order(StringComparer.Ordinal));
        Assert.True(sites[2].UntypedCallbacks.SetEquals(new[] { "Item", "item" }));
        Assert.False(sites[2].UntypedCallbacks.Contains("ITEM"));
        Assert.True(sites[2].UntypedCallbacks.IsProperSupersetOf(new[] { "item" }));
        Assert.True(sites[2].UntypedCallbacks.Overlaps(new[] { "Item" }));
        Assert.False(sites[2].UntypedCallbacks.Overlaps(new[] { "ITEM" }));
        Assert.Empty(sites[5].UntypedCallbacks);
        var changed = sites[2].UntypedCallbacks;
        if (!changed.IsReadOnly)
        {
            try
            {
                Assert.True(changed.Add("injected"));
                Assert.Equal(expected[3], sites[3].UntypedCallbacks.Order(StringComparer.Ordinal));
                Assert.Equal(expected[4], sites[4].UntypedCallbacks.Order(StringComparer.Ordinal));
                Assert.Empty(sites[0].UntypedCallbacks);
                Assert.Empty(sites[5].UntypedCallbacks);
            }
            finally { changed.Remove("injected"); }
        }
    }

    private static (CodeRoot Root, IReadOnlyList<BoundSite> Sites) Collect(string source)
    {
        var module = TrulicParser.Parse(source);
        var root = Assert.Single(CodeRootEnumerator.Enumerate(module));
        return (root, BoundSites.Collect(root, ModuleAnalysis.Build(module), static node => node is IdentifierExpr));
    }

    private static void AssertInitializers(IReadOnlyDictionary<string, AstNode> actual,
        params (string Name, AstNode Value)[] expected)
    {
        Assert.Equal(expected.Select(pair => pair.Name).Order(StringComparer.Ordinal), actual.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, value) in expected) Assert.Same(value, actual[name]);
    }
}
