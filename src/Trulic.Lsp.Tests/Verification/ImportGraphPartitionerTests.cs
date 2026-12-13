using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// Tests for the import-closure partitioner that underpins the multi-driver
/// pool (ADR-0004 §multi-driver): modules that don't reference each other land
/// in separate components (so they get independent drivers), and modules linked
/// by imports — directly or transitively — share one.
/// </summary>
public class ImportGraphPartitionerTests
{
    [Fact]
    public void Partition_DisjointModules_AreSeparateComponents()
    {
        var a = Parse("module A\n\npure F(n: Integer): Integer { return n; }");
        var b = Parse("module B\n\npure G(n: Integer): Integer { return n; }");

        var components = ImportGraphPartitioner.Partition(
            new[] { ("a.trulic", a), ("b.trulic", b) });

        Assert.Equal(2, components.Count);
        Assert.All(components, c => Assert.Single(c.Members));
    }

    [Fact]
    public void Partition_ImportedModule_SharesAComponent()
    {
        var lib = Parse("module Lib\n\npure Helper(n: Integer): Integer { return n; }");
        var app = Parse("module App\n\nimport Lib\n\npure F(n: Integer): Integer { return n; }");

        var components = ImportGraphPartitioner.Partition(
            new[] { ("lib.trulic", lib), ("app.trulic", app) });

        var single = Assert.Single(components);
        Assert.Equal(2, single.Members.Count);
    }

    [Fact]
    public void Partition_TransitiveImports_AreOneComponentDisjointFromUnrelated()
    {
        // A -> B -> C is one closure; D stands alone.
        var c = Parse("module C\n\npure H(n: Integer): Integer { return n; }");
        var b = Parse("module B\n\nimport C\n\npure G(n: Integer): Integer { return n; }");
        var a = Parse("module A\n\nimport B\n\npure F(n: Integer): Integer { return n; }");
        var d = Parse("module D\n\npure K(n: Integer): Integer { return n; }");

        var components = ImportGraphPartitioner.Partition(new[]
        {
            ("a.trulic", a), ("b.trulic", b), ("c.trulic", c), ("d.trulic", d),
        });

        Assert.Equal(2, components.Count);
        var abc = components.Single(comp => comp.Members.Count == 3);
        Assert.Contains(abc.Members, m => m.FilePath == "a.trulic");
        Assert.Contains(abc.Members, m => m.FilePath == "b.trulic");
        Assert.Contains(abc.Members, m => m.FilePath == "c.trulic");
        var d_only = components.Single(comp => comp.Members.Count == 1);
        Assert.Equal("d.trulic", d_only.Members[0].FilePath);
    }

    [Fact]
    public void Partition_DiamondImports_DedupCommonIntoOneComponent()
    {
        // #401 (d): Top -> Left -> Common and Top -> Right -> Common. Two paths
        // reach Common; the closure must contain Common exactly once, and the
        // whole diamond is a single component.
        var common = Parse("module Common\n\npure Base(n: Integer): Integer { return n; }");
        var left = Parse("module Left\n\nimport Common\n\npure L(n: Integer): Integer { return n; }");
        var right = Parse("module Right\n\nimport Common\n\npure R(n: Integer): Integer { return n; }");
        var top = Parse("module Top\n\nimport Left\nimport Right\n\npure T(n: Integer): Integer { return n; }");

        var components = ImportGraphPartitioner.Partition(new[]
        {
            ("common.trulic", common), ("left.trulic", left),
            ("right.trulic", right), ("top.trulic", top),
        });

        var single = Assert.Single(components);
        Assert.Equal(4, single.Members.Count);
        // Common appears once despite two import paths reaching it.
        Assert.Single(single.Members, m => m.FilePath == "common.trulic");
    }

    [Fact]
    public void Partition_UnknownImport_AddsNoEdge()
    {
        // App imports a module that isn't in the workspace; it stays alone.
        var app = Parse("module App\n\nimport Missing\n\npure F(n: Integer): Integer { return n; }");
        var other = Parse("module Other\n\npure G(n: Integer): Integer { return n; }");

        var components = ImportGraphPartitioner.Partition(
            new[] { ("app.trulic", app), ("other.trulic", other) });

        Assert.Equal(2, components.Count);
    }

    [Fact]
    public void Partition_IsStable_AcrossReorderedInput()
    {
        var lib = Parse("module Lib\n\npure Helper(n: Integer): Integer { return n; }");
        var app = Parse("module App\n\nimport Lib\n\npure F(n: Integer): Integer { return n; }");
        var lone = Parse("module Lone\n\npure G(n: Integer): Integer { return n; }");

        var first = ImportGraphPartitioner.Partition(
            new[] { ("app.trulic", app), ("lib.trulic", lib), ("lone.trulic", lone) });
        var second = ImportGraphPartitioner.Partition(
            new[] { ("lone.trulic", lone), ("lib.trulic", lib), ("app.trulic", app) });

        // Same component identity (ordinal-min member path) regardless of order.
        Assert.Equal(
            first.Select(c => c.Members[0].FilePath).OrderBy(p => p, System.StringComparer.Ordinal),
            second.Select(c => c.Members[0].FilePath).OrderBy(p => p, System.StringComparer.Ordinal));
    }

    private static SourceModule Parse(string source)
    {
        var (module, diagnostics, _) = SourceModule.TryParse(source);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        return module;
    }
}
