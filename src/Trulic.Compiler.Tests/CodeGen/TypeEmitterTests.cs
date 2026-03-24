using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class TypeEmitterTests
{
    private static string EmitType(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<TypeAliasDecl>().Single();
        return TypeEmitter.Emit(decl);
    }

    [Fact]
    public void SimpleAlias_GeneratesReadonlyRecordStruct()
    {
        var code = EmitType("""
            module Test.T
            type Money: Decimal
            """);

        Assert.Contains("readonly record struct Money", code);
        Assert.Contains("decimal Value", code);
        Assert.Contains("IComparable<Money>", code);
    }

    [Fact]
    public void AliasWithCheck_GeneratesCreateMethodWithResult()
    {
        var code = EmitType("""
            module Test.T
            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")
            """);

        Assert.Contains("Create", code);
        Assert.Contains("Result<", code);
        Assert.Contains("InvalidMoney", code);
    }

    [Fact]
    public void AliasWithRejects_ContainsErrorTypeName()
    {
        var code = EmitType("""
            module Test.T
            type Quantity: Integer
              check value > 0 rejects InvalidQuantity("Negative")
            """);

        Assert.Contains("InvalidQuantity", code);
        Assert.Contains("Result<Quantity, InvalidQuantity>", code);
    }

    [Fact]
    public void StringBaseType_UsesLowercaseCSharpType()
    {
        var code = EmitType("""
            module Test.T
            type Sku: String
            """);

        Assert.Contains("string Value", code);
    }

    [Fact]
    public void IntegerBaseType_UsesInt()
    {
        var code = EmitType("""
            module Test.T
            type Count: Integer
            """);

        Assert.Contains("int Value", code);
    }

    [Fact]
    public void UuidBaseType_UsesGuid()
    {
        var code = EmitType("""
            module Test.T
            type OrderId: Uuid
            """);

        Assert.Contains("Guid Value", code);
    }

    [Fact]
    public void SimpleAlias_NoRejects_CreateReturnsDirectly()
    {
        var code = EmitType("""
            module Test.T
            type Money: Decimal
            """);

        Assert.Contains("public static Money Create(decimal value)", code);
        Assert.DoesNotContain("Result<", code);
    }

    [Fact]
    public void AliasWithCheck_GeneratesValidateMethod()
    {
        var code = EmitType("""
            module Test.T
            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")
            """);

        Assert.Contains("public static bool Validate(decimal value)", code);
    }

    [Fact]
    public void Alias_GeneratesImplicitConversion()
    {
        var code = EmitType("""
            module Test.T
            type Money: Decimal
            """);

        Assert.Contains("public static implicit operator decimal(Money self)", code);
    }

    [Fact]
    public void Alias_GeneratesComparisonOperators()
    {
        var code = EmitType("""
            module Test.T
            type Money: Decimal
            """);

        Assert.Contains("operator >", code);
        Assert.Contains("operator <", code);
        Assert.Contains("operator >=", code);
        Assert.Contains("operator <=", code);
    }
}
