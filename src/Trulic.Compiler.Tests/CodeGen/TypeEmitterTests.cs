using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class TypeEmitterTests
{
    private static string EmitType(string source)
    {
        var module = TrulicParser.Parse(source);
        var session = CodeGenSession.ForModule(module);
        var decl = session.Core!.Source.DeclarationsOf<BoundTypeAliasDecl>().Single();
        return TypeEmitter.Emit(decl, parserRegistry: null, docCrefs: null, chainConversionTypes: null, rejectionIdentity: null, boxValue: false, session);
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
    public void Alias_ConvertsImplicitlyToItsBaseType()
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
        var session = CodeGenSession.ForModule(module);
        var outer = session.Declared<BoundTypeAliasDecl>("Outer");

        var code = TypeEmitter.Emit(outer, parserRegistry: null, docCrefs: null, chainConversionTypes: ["decimal"], rejectionIdentity: null, boxValue: false, session);

        Assert.Contains("public static explicit operator Outer(decimal value) => (Outer)(Mid)value;", code);
        Assert.Contains("public static implicit operator decimal(Outer self) => (decimal)self.Value;", code);
    }

    [Theory]
    [InlineData("type Money: Decimal", "Create")]
    [InlineData("type Money: Decimal\n  check value >= 0.0 rejects InvalidMoney(\"negative\")", "Checked")]
    public void Alias_ConvertsFromItsBaseType_OnlyThroughACheckedCast(string declaration, string factory)
    {
        var code = EmitType("module Test.T\n" + declaration);

        Assert.Contains($"public static explicit operator Money(decimal value) => {factory}(value);", code);
        Assert.DoesNotContain("implicit operator Money(", code);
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
    public void AliasWithCheck_EmitsTheSummaryAlone()
    {
        // #922: a constraint and its `because` live in the docs; the XML
        // comment is the summary.
        var code = EmitType("""
            module Test.T
            /// Non-negative monetary amount.
            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("must be non-negative") because "orders can't be negative"
            """).ReplaceLineEndings("\n");

        var docStart = code.IndexOf("/// <summary>", StringComparison.Ordinal);
        Assert.StartsWith(
            "/// <summary>\n/// Non-negative monetary amount.\n/// </summary>\n[global::",
            code[docStart..],
            StringComparison.Ordinal);
        Assert.DoesNotContain("/// <remarks>", code);
        Assert.DoesNotContain("orders can&apos;t be negative", code);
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
