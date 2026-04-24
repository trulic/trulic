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

    [Fact]
    public void ModuleWithTypedAliasParam_EmitsFacadeWithModuleName()
    {
        var results = EmitAll("""
            module Test.Billing

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")

            pure Calculate(amount: Money): Decimal {
              return amount.Value;
            }
            """);

        var facadeFile = results.FirstOrDefault(r => r.HintName.Contains("Facade"));
        Assert.NotNull(facadeFile.SourceText);
        Assert.Contains("BillingFunctionsFacade", facadeFile.SourceText);
        Assert.Contains("decimal amount", facadeFile.SourceText);
    }

    [Fact]
    public void FacadeWithRejects_UsesObjectErrorType()
    {
        var results = EmitAll("""
            module Test.Billing

            error CalcError {
              InvalidInput(Reason: String)
            }

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")

            pure Calculate(amount: Money): Decimal
              rejects CalcError
            {
              return amount.Value;
            }
            """);

        var facadeFile = results.FirstOrDefault(r => r.HintName.Contains("Facade"));
        Assert.NotNull(facadeFile.SourceText);
        Assert.Contains("Result<decimal, object>", facadeFile.SourceText);
    }

    [Fact]
    public void FacadeWithoutRejects_UsesStringErrorType()
    {
        var results = EmitAll("""
            module Test.Billing

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")

            pure Calculate(amount: Money): Decimal {
              return amount.Value;
            }
            """);

        var facadeFile = results.FirstOrDefault(r => r.HintName.Contains("Facade"));
        Assert.NotNull(facadeFile.SourceText);
        Assert.Contains("Result<decimal, string>", facadeFile.SourceText);
    }

    // =========================================================================
    // v0.3 — Physical unit types codegen
    // =========================================================================

    [Fact]
    public void Shape_WithWeightField_EmitsUnitType()
    {
        var output = EmitCombined("""
            module Test.Units
            shape Package {
              Mass: Weight
            }
            """);
        Assert.Contains("Weight", output);
    }

    // =========================================================================
    // v0.3 — User-defined generics codegen
    // =========================================================================

    [Fact]
    public void GenericShape_EmitsGenericRecord()
    {
        var output = EmitCombined("""
            module Test.Generics
            shape Page<T> {
              Items: List<T>
              PageNumber: Integer
            }
            """);
        Assert.Contains("Page<T>", output);
        Assert.Contains("record", output);
    }

    // =========================================================================
    // v0.3 — Trait field aliasing codegen
    // =========================================================================

    [Fact]
    public void ImplementBlock_EmitsInterfaceMapping()
    {
        var output = EmitCombined("""
            module Test.Traits
            trait Taxable {
              Total: Decimal
              Country: String
            }
            shape Order : Taxable {
              OrderTotal: Decimal
              ShipCountry: String
              implement Taxable {
                Total = OrderTotal
                Country = ShipCountry
              }
            }
            """);
        Assert.Contains("ITaxable", output);
        Assert.Contains("OrderTotal", output);
    }

    // =========================================================================
    // v0.3 — Deep path indexer codegen
    // =========================================================================

    [Fact]
    public void IndexedWithExpr_EmitsSetItemCall()
    {
        var output = EmitCombined("""
            module Test.Indexers
            shape LineItem { Quantity: Integer }
            shape Order { Items: List<LineItem> }
            pure UpdateQty(order: Order, idx: Integer, qty: Integer): Order {
              return order with { Items[idx].Quantity: qty };
            }
            """);
        Assert.Contains("UpdateItem", output);
    }

    [Fact]
    public void NestedIndexedWithExpr_EmitsNestedUpdateItem()
    {
        var output = EmitCombined("""
            module Test.Indexers
            shape Detail { Qty: Integer }
            shape Line { Details: List<Detail> }
            shape Order { Lines: List<Line> }
            pure UpdateDetail(order: Order, i: Integer, j: Integer, qty: Integer): Order {
              return order with { Lines[i].Details[j].Qty: qty };
            }
            """);
        // Should contain two nested UpdateItem calls for both indexed segments
        Assert.Contains("Lines", output);
        Assert.Contains("Details", output);

        var updateItemCount = output.Split("UpdateItem", System.StringSplitOptions.None).Length - 1;
        Assert.Equal(2, updateItemCount);
        Assert.Contains("UpdateItem(i,", output);
        Assert.Contains("UpdateItem(j,", output);
    }

    // =========================================================================
    // v0.3 — Decision table interval codegen
    // =========================================================================

    [Fact]
    public void TableWithIntervals_EmitsComparisonLogic()
    {
        var output = EmitCombined("""
            module Test.Tables
            pure Classify(amount: Decimal): String {
              return table (amount) {
                (> 100.00) => "high"
                (_)        => "low"
              };
            }
            """);
        Assert.Contains(">", output);
        Assert.Contains("100", output);
    }

    // =========================================================================
    // v0.3 — Event emits tuple return codegen (inferred from body)
    // =========================================================================

    [Fact]
    public void EmitsFunction_ReturnsDomainOutcome_AndUnionImplementsIDomainEvent()
    {
        var output = EmitCombined("""
            module Test.Events
            union OrderEvent { ItemAdded(Sku: String) }
            pure AddItem(sku: String): String {
              emit OrderEvent.ItemAdded(sku);
              return sku;
            }
            """);
        Assert.Contains("DomainOutcome<string>", output);
        // The union appears in an `emit` statement, so it must be
        // marked IDomainEvent so hosts can filter the flat intents bag
        // via outcome.Events / Intents.OfType<IDomainEvent>().
        Assert.Contains("public abstract record OrderEvent : IDomainEvent", output);
    }

    [Fact]
    public void NonEventUnion_DoesNotImplementIDomainEvent()
    {
        // Unions never referenced from an `emit` statement must remain
        // plain abstract records — IDomainEvent is reserved for the
        // canonical event hierarchy.
        var output = EmitCombined("""
            module Test.U
            union OrderStatus {
              Draft
              Submitted
              Paid
            }
            """);
        Assert.Contains("public abstract record OrderStatus", output);
        Assert.DoesNotContain("OrderStatus : IDomainEvent", output);
    }

    [Fact]
    public void FunctionCheckClause_WithUfcsCall_LowersToStaticInvocation()
    {
        // Regression: UfcsRewriter only walked FunctionDecl.Body and
        // VerifyBlocks, so UFCS calls inside function-level check/reject
        // clauses leaked into the emitted C# as raw member-access syntax
        // that would not resolve against the generated static methods.
        var output = EmitCombined("""
            module Test.Checks

            error E { Bad }

            shape Box { Value: Integer }

            pure IsPositive(b: Box): Boolean { return b.Value > 0; }

            pure Process(box: Box): Integer
              rejects E
              check box.IsPositive()
                rejects E.Bad
            {
              return box.Value;
            }
            """);

        Assert.Contains("IsPositive(box)", output);
        Assert.DoesNotContain("box.IsPositive()", output);
    }
}
