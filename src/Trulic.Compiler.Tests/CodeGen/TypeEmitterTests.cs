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
        Assert.Contains("AliasValidationException", code);
        Assert.Contains("new global::Trulic.Runtime.ValidationError", code);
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
                    null,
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
        Assert.DoesNotContain("operator Quantity(long value) => Create(value)", code);
        Assert.Contains(
            "    public long Value { get => __value; init => __value = Validate(value) ? value : "
            + "throw new global::System.ArgumentException($\"Value '{value}' is not a valid Quantity\", nameof(value)); }\n",
            code.ReplaceLineEndings("\n"));
        Assert.Contains("public static implicit operator Quantity(long value) => new Quantity(value);", code);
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
    public void IntegerBaseType_UsesLong()
    {
        var code = EmitType("""
            module Test.T
            type Count: Integer
            """);

        Assert.Contains("long Value", code);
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
    public void AliasOfAnAlias_ConvertsEachWayWithEveryTypeInItsChain()
    {
        var module = TrulicParser.Parse("""
            module Test.T
            type Mid: Decimal
            type Outer: Mid
            """);
        var outer = module.Declarations.OfType<TypeAliasDecl>().Single(t => t.Name == "Outer");

        var code = TypeEmitter.Emit(outer, chainConversionTypes: ["decimal"]);

        Assert.Contains("public static implicit operator Outer(decimal value) => (Outer)(Mid)value;", code);
        Assert.Contains("public static implicit operator decimal(Outer self) => (decimal)self.Value;", code);
    }

    [Fact]
    public void Alias_GeneratesImplicitConversionFromBaseType()
    {
        // The conversion from the base type lets a base-typed literal or
        // expression flow into an alias-typed position without an explicit
        // wrap (e.g. `Money total = 10.00m;`, `Money + Money`).
        var code = EmitType("""
            module Test.T
            type Money: Decimal
            """);

        Assert.Contains("public static implicit operator Money(decimal value)", code);
    }

    [Fact]
    public void CheckedAlias_ImplicitConversionFromBaseType_Validates(){
        // #371: a constrained alias must not be constructible through the
        // implicit conversion without running its checks — otherwise host code
        // (or a re-wrapped arithmetic result) can materialise an invalid value.
        var code = EmitType("""
            module Test.T
            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("negative")
            """);

        // The from-base conversion reaches the same first-failure path as an
        // explicit Create call.
        Assert.DoesNotContain("implicit operator Money(decimal value) => new Money(value);", code);
        Assert.Contains("public static implicit operator Money(decimal value) => Create(value);", code);
    }

    [Fact]
    public void UncheckedAlias_ImplicitConversion_RoutesThroughCreate()
    {
        // One construction path keeps checked and unchecked aliases aligned.
        var code = EmitType("""
            module Test.T
            type Money: Decimal
            """);

        Assert.Contains("implicit operator Money(decimal value) => Create(value);", code);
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

    [Fact]
    public void AliasWithCheck_EmitsConstraintsRemarksWithBecause()
    {
        // The XML <remarks> on the type declaration should mirror the JSON
        // doc artifact's `checks[]` shape: `{condition} rejects {target} —
        // {because}`. This is the IDE-side surface for the same content.
        var code = EmitType("""
            module Test.T
            /// Non-negative monetary amount.
            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("must be non-negative") because "orders can't be negative"
            """);

        Assert.Contains("/// <summary>", code);
        Assert.Contains("/// Non-negative monetary amount.", code);
        Assert.Contains("/// <remarks>", code);
        Assert.Contains("<para><strong>Constraints:</strong></para>", code);
        Assert.Contains("value &gt;= 0.0 rejects InvalidMoney(&quot;must be non-negative&quot;) — orders can&apos;t be negative", code);
    }

    [Fact]
    public void AliasWithoutChecksOrDoc_EmitsNoXmlDocBlock()
    {
        var code = EmitType("""
            module Test.T
            type Quantity: Integer
            """);

        Assert.DoesNotContain("/// <summary>", code);
        Assert.DoesNotContain("/// <remarks>", code);
    }
}
