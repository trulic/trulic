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
    public void AliasWithCheck_GeneratesCreateMethodWithValidation()
    {
        var code = EmitType("""
            module Test.T
            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")
            """);

        Assert.Contains("Create", code);
        Assert.Contains("if (!", code);
        Assert.Contains("ArgumentException", code);
    }

    [Fact]
    public void AliasWithRejectsType_GeneratesResultWrappedCreate()
    {
        // RejectsType is set at the type level (not parsed from source currently,
        // but tested via direct AST construction)
        var decl = new TypeAliasDecl(
            "Quantity",
            TypeRef.Simple("Integer"),
            new List<CheckClause>
            {
                new(
                    new BinaryExpr(
                        new IdentifierExpr("value", new SourceLocation(0, 0)),
                        ">=",
                        new LiteralExpr(LiteralKind.Integer, "0", new SourceLocation(0, 0)),
                        new SourceLocation(0, 0)),
                    new CallExpr(
                        new IdentifierExpr("InvalidQuantity", new SourceLocation(0, 0)),
                        new List<AstNode> { new LiteralExpr(LiteralKind.String, "Negative", new SourceLocation(0, 0)) },
                        new SourceLocation(0, 0)),
                    null,
                    new SourceLocation(0, 0))
            },
            TypeRef.Simple("QuantityError"),
            null,
            new SourceLocation(0, 0));

        var code = TypeEmitter.Emit(decl);

        Assert.Contains("Result<Quantity, QuantityError>", code);
        Assert.Contains("Result.Error<Quantity, QuantityError>", code);
        Assert.Contains("Result.Ok<Quantity, QuantityError>", code);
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
