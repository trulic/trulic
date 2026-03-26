using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class SemanticAnalyzerTests
{
    private static ModuleDecl ParseModule(string source) =>
        TrulicParser.Parse(source);

    // =========================================================================
    // Single valid module
    // =========================================================================

    [Fact]
    public void SingleValidModule_NoErrors()
    {
        var module = ParseModule("""
            module Order.Domain

            shape Order {
              Id: Uuid
              Total: Decimal
            }

            pure GetTotal(order: Order): Decimal {
              return order.Total;
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    // =========================================================================
    // Two modules with import
    // =========================================================================

    [Fact]
    public void TwoModulesWithImport_ImportsResolved_NoErrors()
    {
        var shared = ParseModule("""
            module Shared.Types

            shape Money {
              Amount: Decimal
              Currency: String
            }
            """);

        var order = ParseModule("""
            module Order.Domain

            import Shared.Types as Shared {
              types: [Money]
            }

            shape Order {
              Id: Uuid
              Total: Money
            }
            """);

        var result = SemanticAnalyzer.Analyze([shared, order]);

        var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Empty(errors);
    }

    // =========================================================================
    // Import references non-existent module → TRULIC2009
    // =========================================================================

    [Fact]
    public void ImportReferencesNonExistentModule_ProducesTRULIC2009()
    {
        var module = ParseModule("""
            module Order.Domain

            import Ghost.Module as Ghost {
              types: [Widget]
            }

            shape Order {
              Id: Uuid
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    // =========================================================================
    // Undefined type in shape field → TRULIC2001
    // =========================================================================

    [Fact]
    public void UndefinedTypeInShapeField_ProducesTRULIC2001()
    {
        var module = ParseModule("""
            module Test.Domain

            shape Order {
              Data: UnknownWidget
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    // =========================================================================
    // Trait not satisfied → TRULIC2005
    // =========================================================================

    [Fact]
    public void TraitNotSatisfied_ProducesTRULIC2005()
    {
        var module = ParseModule("""
            module Test.Domain

            trait Identifiable {
              Id: Uuid
            }

            shape Order: Identifiable {
              Total: Decimal
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
    }

    // =========================================================================
    // Function missing happy-path verify → TRULIC3001
    // =========================================================================

    [Fact]
    public void FunctionMissingHappyPathVerify_ProducesTRULIC3001()
    {
        var module = ParseModule("""
            module Test.Domain

            error ProcessError {
              Invalid
            }

            pure Process(n: Integer): Integer
              rejects ProcessError
              verify "Only rejects" {
                (0) rejects ProcessError.Invalid
              }
            {
              return n;
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        Assert.Contains(result.Diagnostics,
            d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
    }

    // =========================================================================
    // Multiple modules with no cross-references
    // =========================================================================

    [Fact]
    public void MultipleModulesNoCrossReferences_AllAnalyzedIndependently()
    {
        var moduleA = ParseModule("""
            module A.Domain

            shape Foo {
              Name: String
            }
            """);

        var moduleB = ParseModule("""
            module B.Domain

            shape Bar {
              Value: Integer
            }
            """);

        var result = SemanticAnalyzer.Analyze([moduleA, moduleB]);

        var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Empty(errors);
    }

    // =========================================================================
    // AnalysisResult contains the SymbolTable
    // =========================================================================

    [Fact]
    public void AnalysisResult_ContainsSymbolTable()
    {
        var module = ParseModule("""
            module Test.Domain

            shape Widget {
              Name: String
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        Assert.NotNull(result.SymbolTable);
        Assert.NotNull(result.SymbolTable.ResolveType("Widget"));
    }

    // =========================================================================
    // Empty module list
    // =========================================================================

    [Fact]
    public void EmptyModuleList_NoErrors()
    {
        var module = ParseModule("""
            module Empty.Module
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Empty(errors);
    }

    // =========================================================================
    // Error message quality — messages mention the offending name
    // =========================================================================

    [Fact]
    public void UndefinedType_MessageMentionsTypeName()
    {
        var module = ParseModule("""
            module Test.Domain
            shape Order {
              Widget: MysteryType
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        var error = result.Diagnostics.First(d => d.Code == DiagnosticCodes.UndefinedType);

        Assert.Contains("MysteryType", error.Message);
    }

    [Fact]
    public void UnresolvedImport_MessageMentionsModulePath()
    {
        var module = ParseModule("""
            module Test.Domain
            import Nonexistent.Module as NM {
              types: [Foo]
            }
            shape Order {
              Id: Uuid
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        var error = result.Diagnostics.First(d => d.Code == DiagnosticCodes.UnresolvedImport);

        Assert.Contains("Nonexistent.Module", error.Message);
    }

    [Fact]
    public void TraitNotSatisfied_MessageMentionsTraitAndMissingField()
    {
        var module = ParseModule("""
            module Test.Domain
            trait Identifiable {
              Id: Uuid
            }
            shape Order: Identifiable {
              Total: Decimal
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        var error = result.Diagnostics.First(d => d.Code == DiagnosticCodes.TraitNotSatisfied);

        Assert.Contains("Identifiable", error.Message);
    }

    [Fact]
    public void InvalidCapability_MessageMentionsCapabilityName()
    {
        var module = ParseModule("""
            module Test.Domain
            contextual DoWork(input: String): String
              using [FakeCapability]
            {
              return input;
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        var error = result.Diagnostics.First(d => d.Code == DiagnosticCodes.InvalidCapability);

        Assert.Contains("FakeCapability", error.Message);
    }

    [Fact]
    public void RejectsNonErrorType_MessageMentionsType()
    {
        var module = ParseModule("""
            module Test.Domain
            shape NotAnError {
              X: String
            }
            pure Process(x: String): String
              rejects NotAnError
            {
              return x;
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        var error = result.Diagnostics.First(d => d.Code == DiagnosticCodes.TypeMismatch);

        Assert.Contains("NotAnError", error.Message);
    }

    [Fact]
    public void EmitsNonUnionType_MessageMentionsType()
    {
        var module = ParseModule("""
            module Test.Domain
            shape NotAUnion {
              X: String
            }
            contextual Process(x: String): String
              emits NotAUnion
              using [Moment]
            {
              return x;
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        var error = result.Diagnostics.First(d => d.Code == DiagnosticCodes.TypeMismatch);

        Assert.Contains("NotAUnion", error.Message);
    }

    // =========================================================================
    // Multiple errors in a single module
    // =========================================================================

    [Fact]
    public void MultipleUndefinedTypes_ReportsAll()
    {
        var module = ParseModule("""
            module Test.Domain
            shape Order {
              Widget: GhostType
              Data: AnotherGhost
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        var typeErrors = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.UndefinedType).ToList();

        Assert.True(typeErrors.Count >= 2, "Should report all undefined types, not just the first");
    }

    // =========================================================================
    // v0.3 — Physical unit types in semantic analysis
    // =========================================================================

    [Fact(Skip = "Requires v0.3: physical unit type support")]
    public void Module_WithPhysicalUnitTypes_NoErrors()
    {
        var module = ParseModule("""
            module Test.Units

            shape Package {
              Mass: Weight
              Height: Length
              Capacity: Volume
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    // =========================================================================
    // v0.3 — Trait field aliasing in semantic analysis
    // =========================================================================

    [Fact(Skip = "Requires v0.3: implement block semantic analysis")]
    public void Module_WithImplementBlock_ResolvesAliasing()
    {
        var module = ParseModule("""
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

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
    }

    // =========================================================================
    // v0.3 — User-defined generics in semantic analysis
    // =========================================================================

    [Fact(Skip = "Requires v0.3: user-defined generic instantiation")]
    public void Module_WithGenericShape_InstantiatedConcretely_NoErrors()
    {
        var module = ParseModule("""
            module Test.Generics

            shape Page<T> {
              Items: List<T>
              PageNumber: Integer
            }

            shape Product {
              Name: String
            }

            shape Catalog {
              Products: Page<Product>
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    // =========================================================================
    // v0.3 — Event call-graph analysis in semantic analysis
    // =========================================================================

    [Fact(Skip = "Requires v0.3: call-graph event propagation analysis")]
    public void Module_CallingEmitterWithoutEmits_ProducesTRULIC2012()
    {
        var module = ParseModule("""
            module Test.Events

            union OrderEvent {
              ItemAdded(Sku: String)
            }

            pure AddItem(sku: String): String
              emits OrderEvent
            {
              emit OrderEvent.ItemAdded(sku);
              return sku;
            }

            pure ProcessOrder(sku: String): String {
              return AddItem(sku);
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.MissingEmitsContract);
    }
}
