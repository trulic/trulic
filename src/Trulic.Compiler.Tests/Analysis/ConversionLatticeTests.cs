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

    private static LiteralExpr Whole(string digits) =>
        new(LiteralKind.Integer, digits, new SourceLocation(1, 1));

    [Theory]
    [InlineData("Byte", "Int32")]
    [InlineData("Byte", "Integer")]
    [InlineData("Int32", "Integer")]
    [InlineData("Int32", "Int64")]
    [InlineData("Integer", "Decimal")]
    public void AWholeNumber_WidensUpTheRanks(string value, string slot)
    {
        Assert.Equal(new Conversion.Widen(value, slot), ConversionLattice.Between(Type(value), Type(slot), null, Analysis));
    }

    [Theory]
    [InlineData("Integer", "Int64")]
    [InlineData("Int64", "Integer")]
    public void IntegerAndInt64_AreOneRow(string value, string slot)
    {
        Assert.Equal(Conversion.None.Instance, ConversionLattice.Between(Type(value), Type(slot), null, Analysis));
    }

    [Theory]
    [InlineData("Integer", "Int32")]
    [InlineData("Decimal", "Integer")]
    [InlineData("String", "Integer")]
    [InlineData("Note", "Totalled")]
    public void AValueTheLatticeDoesNotRelate_IsRefused(string value, string slot)
    {
        Assert.Null(ConversionLattice.Between(Type(value), Type(slot), null, Analysis));
    }

    [Fact]
    public void AnAlias_ReachesItsBaseAndBack()
    {
        Assert.Equal(new Conversion.ToBase(2), ConversionLattice.Between(Type("Adult"), Type("Integer"), null, Analysis));
        Assert.Equal(new Conversion.ToBase(1), ConversionLattice.Between(Type("Adult"), Type("Age"), null, Analysis));
        Assert.Equal(new Conversion.ToAlias(1), ConversionLattice.Between(Type("Age"), Type("Adult"), null, Analysis));
    }

    [Fact]
    public void AShape_ViewsAsATraitItDeclares()
    {
        var view = Assert.IsType<Conversion.ToTrait>(ConversionLattice.Between(Type("Bill"), Type("Totalled"), null, Analysis));
        Assert.Equal(new BoundTypeIdentity.Declared("Test.Lattice", "Totalled"), view.Trait.Identity);
    }

    [Fact]
    public void AKnownConstant_NarrowsWhereItFits_AndIsRefusedWhereItDoesNot()
    {
        Assert.Equal(new Conversion.Narrow("Int32"),
            ConversionLattice.Between(Type("Integer"), Type("Int32"), Whole("2147483647"), Analysis));
        Assert.Null(ConversionLattice.Between(Type("Integer"), Type("Int32"), Whole("2147483648"), Analysis));
        Assert.Equal(new Conversion.Narrow("Byte"),
            ConversionLattice.Between(Type("Integer"), Type("Byte"), Whole("255"), Analysis));
    }

    [Theory]
    [InlineData("Int32", "Integer", "Integer")]
    [InlineData("Integer", "Int32", "Integer")]
    [InlineData("Int32", "Decimal", "Decimal")]
    [InlineData("Byte", "Int32", "Int32")]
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
