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
