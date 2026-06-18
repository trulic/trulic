using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Coverage for <see cref="ModuleAnalysis"/>'s member-projection typing (#364).
/// The declared field type drives the SMT projection sort; if it isn't resolved
/// across module boundaries, a proof projecting a field on an imported
/// shape/entity falls back to the unsound name heuristic.
/// </summary>
public class ModuleAnalysisTests
{
    [Fact]
    public void MemberBaseTypeName_ResolvesLocalDecimalField()
    {
        var module = TrulicParser.Parse("module M\nshape Order {\n  Rate: Decimal\n}");
        var analysis = ModuleAnalysis.Build(module);
        Assert.Equal("Decimal", analysis.MemberBaseTypeName("Order", "Rate"));
    }

    [Fact]
    public void MemberBaseTypeName_ResolvesImportedField_WhenBuiltWithAllModules()
    {
        // #364 cross-module: a field on an imported shape must still type to its
        // declared base, or the projection sort silently degrades to the name
        // heuristic across the module boundary.
        var lib = TrulicParser.Parse("module Lib\nshape Order {\n  Rate: Decimal\n}");
        var main = TrulicParser.Parse("module Main\nimport Lib\npure F(o: Order): Decimal { return o.Rate; }");

        var crossModule = ModuleAnalysis.Build(main, new[] { main, lib });
        Assert.Equal("Decimal", crossModule.MemberBaseTypeName("Order", "Rate"));

        // The single-module build cannot see the imported shape (documents why
        // the dispatcher passes the full module set).
        var single = ModuleAnalysis.Build(main);
        Assert.Null(single.MemberBaseTypeName("Order", "Rate"));
    }

    [Fact]
    public void MemberBaseTypeName_ResolvesImportedAliasFieldThroughChain()
    {
        // A field typed as an alias defined in another module resolves through
        // the cross-module alias chain to its primitive base.
        var lib = TrulicParser.Parse("module Lib\ntype Money: Decimal\nshape Invoice {\n  Total: Money\n}");
        var main = TrulicParser.Parse("module Main\nimport Lib\npure F(i: Invoice): Decimal { return i.Total; }");

        var crossModule = ModuleAnalysis.Build(main, new[] { main, lib });
        Assert.Equal("Decimal", crossModule.MemberBaseTypeName("Invoice", "Total"));
    }

    [Fact]
    public void MemberBaseTypeName_ReturnsNull_ForUnknownMember()
    {
        var module = TrulicParser.Parse("module M\nshape Order {\n  Rate: Decimal\n}");
        var analysis = ModuleAnalysis.Build(module);
        Assert.Null(analysis.MemberBaseTypeName("Order", "Nope"));
        Assert.Null(analysis.MemberBaseTypeName("Ghost", "Rate"));
    }
}
