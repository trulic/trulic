using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class CSharpEmitterTests
{
    private static List<(string HintName, string SourceText)> EmitAll(string source)
    {
        var module = TrulicParser.Parse(source);
        return CSharpEmitter.Emit(module).ToList();
    }

    private static string EmitCombined(string source)
    {
        return string.Join("\n", EmitAll(source).Select(o => o.SourceText));
    }

    [Fact]
    public void ModuleWithTypeAlias_EmitsAtLeastOneFile()
    {
        var results = EmitAll("""
            module Test.Types
            type Money: Decimal
            """);

        Assert.NotEmpty(results);
        Assert.Single(results);
    }

    [Fact]
    public void ModuleWithShape_EmitsShapeFile()
    {
        var results = EmitAll("""
            module Test.Shapes
            shape Product {
              Name: String
              Price: Decimal
            }
            """);

        Assert.Single(results);
        Assert.Contains("Product", results[0].SourceText);
    }

    [Fact]
    public void ModuleWithUnion_EmitsUnionFile()
    {
        var results = EmitAll("""
            module Test.Unions
            union OrderStatus {
              Draft
              Confirmed
            }
            """);

        Assert.Single(results);
        Assert.Contains("OrderStatus", results[0].SourceText);
    }

    [Fact]
    public void ModuleWithTrait_EmitsTraitInterfaceFile()
    {
        var results = EmitAll("""
            module Test.Traits
            trait Auditable {
              CreatedAt: DateTime
            }
            """);

        Assert.Single(results);
        Assert.Contains("interface IAuditable", results[0].SourceText);
    }

    [Fact]
    public void ModuleWithError_EmitsErrorFile()
    {
        var results = EmitAll("""
            module Test.Errors
            error PaymentError {
              InsufficientFunds(Available: Decimal)
              CardDeclined(Reason: String)
            }
            """);

        Assert.Single(results);
        Assert.Contains("PaymentError", results[0].SourceText);
    }

    [Fact]
    public void ModuleWithPureFunction_EmitsFunctionsFile()
    {
        var results = EmitAll("""
            module Test.Funcs
            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """);

        Assert.Single(results);
        Assert.Contains("FuncsFunctions", results[0].SourceText);
    }

    [Fact]
    public void ModuleWithTag_EmitsTagAttributeFile()
    {
        var results = EmitAll("""
            module Test.Tags
            tag Public
            """);

        Assert.Single(results);
        Assert.Contains("PublicAttribute", results[0].SourceText);
    }

    [Fact]
    public void ModuleWithMultipleDeclarations_EmitsMultipleFiles()
    {
        var results = EmitAll("""
            module Test.Multi
            type Money: Decimal
            union OrderStatus {
              Draft
              Confirmed
            }
            shape Product {
              Name: String
            }
            """);

        Assert.Equal(3, results.Count);
    }

    [Fact]
    public void ModuleWithNoDeclarations_EmitsNothing()
    {
        var results = EmitAll("""
            module Test.Empty
            """);

        Assert.Empty(results);
    }

    [Fact]
    public void HintNames_FollowExpectedConvention()
    {
        var results = EmitAll("""
            module Test.Naming
            type Money: Decimal
            union Status { Active }
            trait Auditable { CreatedAt: DateTime }
            error SomeError { Bad(Reason: String) }
            tag Public
            pure Add(a: Integer, b: Integer): Integer { return a + b; }
            """);

        Assert.Contains(results, r => r.HintName == "Money.g.cs");
        Assert.Contains(results, r => r.HintName == "Status.g.cs");
        Assert.Contains(results, r => r.HintName == "IAuditable.g.cs");
        Assert.Contains(results, r => r.HintName == "SomeError.g.cs");
        Assert.Contains(results, r => r.HintName == "PublicAttribute.g.cs");
        Assert.Contains(results, r => r.HintName == "NamingFunctions.g.cs");
    }

    [Fact]
    public void GeneratedCode_ContainsNamespaceFromModuleName()
    {
        var combined = EmitCombined("""
            module Acme.Orders
            type Money: Decimal
            """);

        Assert.Contains("namespace Acme.Orders;", combined);
    }

    [Fact]
    public void GeneratedCode_ContainsUsingStatements()
    {
        var combined = EmitCombined("""
            module Test.Usings
            type Money: Decimal
            """);

        Assert.Contains("using System;", combined);
        Assert.Contains("using Trulic.Runtime;", combined);
    }
}
