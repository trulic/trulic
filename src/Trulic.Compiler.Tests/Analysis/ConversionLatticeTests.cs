using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The C# adapter of <c>ConversionLatticePolicy.trulic</c> (#1241): it relates
/// a value's type to a slot's and maps the policy's step to the conversion the
/// typed table records. The policy's own verify rows pin the rule; these pin
/// the adapter's reading of real types.
/// </summary>
public class ConversionLatticeTests
{
    private static readonly ModuleAnalysis Analysis = Build();

    private static ModuleAnalysis Build()
    {
        var module = TrulicParser.Parse("""
            module Test.Lattice

            type Age: Integer
            type Adult: Age
            type Money: Decimal
            type Names: List<String>
            type Roster: Names

            trait Totalled {
              Total: Integer
            }

            shape Bill : Totalled {
              Total: Integer
            }

            shape Note {
              Total: Integer
            }
            """);
        var analyses = SemanticAnalyzer.Analyze([module]).Analyses!;
        return analyses.For(analyses.Modules[0]);
    }

    private static BoundType Type(string name) =>
        Analysis.BindType(TypeRef.Simple(name)) ?? throw new InvalidOperationException(name);

    [Fact]
    public void AnInteger_WidensToADecimal()
    {
        Assert.Equal(new Conversion.Widen("Integer", "Decimal"), ConversionLattice.Between(Type("Integer"), Type("Decimal"), Analysis));
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("Decimal")]
    [InlineData("String")]
    public void AType_FillsItsOwnSlot(string name)
    {
        Assert.Equal(Conversion.None.Instance, ConversionLattice.Between(Type(name), Type(name), Analysis));
    }

    [Theory]
    [InlineData("Decimal", "Integer")]
    [InlineData("String", "Integer")]
    [InlineData("Note", "Totalled")]
    public void AValueTheLatticeDoesNotRelate_IsRefused(string value, string slot)
    {
        Assert.Null(ConversionLattice.Between(Type(value), Type(slot), Analysis));
    }

    [Fact]
    public void AnAlias_ReachesItsBaseAndBack()
    {
        Assert.Equal(new Conversion.ToBase(2), ConversionLattice.Between(Type("Adult"), Type("Integer"), Analysis));
        Assert.Equal(new Conversion.ToBase(1), ConversionLattice.Between(Type("Adult"), Type("Age"), Analysis));
        Assert.Equal(new Conversion.ToAlias(1), ConversionLattice.Between(Type("Age"), Type("Adult"), Analysis));
    }

    /// <summary>A whole number at a slot of an alias over <c>Decimal</c>
    /// widens and then enters the alias: two steps of the lattice, which the
    /// table records as one path (review B1). An alias over a number at a
    /// wider number reads through its chain and then widens.</summary>
    [Fact]
    public void ANumber_WidensThroughAnAliasChain()
    {
        Assert.Equal(
            new Conversion.Path(new Conversion.Widen("Integer", "Decimal"), new Conversion.ToAlias(1)),
            ConversionLattice.Between(Type("Integer"), Type("Money"), Analysis));
        Assert.Equal(
            new Conversion.Path(new Conversion.ToBase(1), new Conversion.Widen("Integer", "Decimal")),
            ConversionLattice.Between(Type("Age"), Type("Decimal"), Analysis));
        Assert.Equal(
            new Conversion.Path(new Conversion.ToBase(2), new Conversion.Widen("Integer", "Decimal")),
            ConversionLattice.Between(Type("Adult"), Type("Decimal"), Analysis));
    }

    /// <summary>An alias over a container reaches its base and back, as an
    /// alias over a scalar does (review B1).</summary>
    [Fact]
    public void AnAliasOverAContainer_ReachesItsBaseAndBack()
    {
        var strings = Analysis.BindType(new TypeRef("List", [TypeRef.Simple("String")], new SourceLocation(0, 0)))!;
        Assert.Equal(new Conversion.ToBase(1), ConversionLattice.Between(Type("Names"), strings, Analysis));
        Assert.Equal(new Conversion.ToBase(2), ConversionLattice.Between(Type("Roster"), strings, Analysis));
        Assert.Equal(new Conversion.ToAlias(1), ConversionLattice.Between(strings, Type("Names"), Analysis));
        Assert.Equal(new Conversion.ToAlias(2), ConversionLattice.Between(strings, Type("Roster"), Analysis));
    }

    /// <summary>Two aliases convert only along one chain: an <c>Age</c> is no
    /// <c>Money</c>, though an <c>Integer</c> widens to a <c>Decimal</c>.</summary>
    [Fact]
    public void AnAlias_DoesNotWidenIntoAnotherAlias()
    {
        Assert.Null(ConversionLattice.Between(Type("Age"), Type("Money"), Analysis));
        Assert.Null(ConversionLattice.Between(Type("Money"), Type("Age"), Analysis));
    }

    [Fact]
    public void AShape_ViewsAsATraitItDeclares()
    {
        var view = Assert.IsType<Conversion.ToTrait>(ConversionLattice.Between(Type("Bill"), Type("Totalled"), Analysis));
        Assert.Equal(new BoundTypeIdentity.Declared("Test.Lattice", "Totalled"), view.Trait.Identity);
    }

    [Theory]
    [InlineData("Integer", "Integer", "Integer")]
    [InlineData("Integer", "Decimal", "Decimal")]
    [InlineData("Decimal", "Integer", "Decimal")]
    public void TwoNumbers_JoinAtTheHigherRank(string left, string right, string join)
    {
        Assert.Equal(join, ConversionLattice.NumericJoin(left, right));
    }

    [Theory]
    [InlineData("String", "Integer")]
    [InlineData("Boolean", "String")]
    public void ANonNumber_HasNoNumericJoin(string left, string right)
    {
        Assert.Null(ConversionLattice.NumericJoin(left, right));
    }
}
