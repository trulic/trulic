using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class SemanticAnalyzerTests
{
    private static ModuleDecl ParseModule(string source) =>
        TrulicParser.Parse(source);

    [Fact]
    public void Analyze_Empty_Module_List_Returns_Empty_Result_Without_Throwing()
    {
        // Regression: SemanticAnalyzer.Analyze previously threw
        // ArgumentOutOfRangeException on an empty modules list when it
        // tried to index tables[modules[0].Name] for the "primary"
        // symbol table. Callers like VerifyRunner pass empty lists when
        // the input directory has no .trulic files.
        var result = SemanticAnalyzer.Analyze(System.Array.Empty<ModuleDecl>());

        Assert.NotNull(result);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void UnguardedDivision_IsRejected_ByFullPipeline()
    {
        // Locks DivisionGuardAnalyzer into the analysis pipeline (#355): an
        // unguarded divisor surfaces as TRULIC2053 through SemanticAnalyzer, not
        // just when the analyzer is invoked in isolation.
        var module = ParseModule("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Decimal
            { return a / b; }
            """);

        var result = SemanticAnalyzer.Analyze(new[] { module });

        Assert.Contains(result.Diagnostics, d =>
            d.Code == DiagnosticCodes.DivisionByZeroNotGuarded &&
            d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void GuardedDivision_PassesFullPipeline()
    {
        var module = ParseModule("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Decimal
              rejects DivisionError
              check b != 0 rejects DivisionError.DivideByZero
            { return a / b; }
            """);

        var result = SemanticAnalyzer.Analyze(new[] { module });

        Assert.DoesNotContain(result.Diagnostics, d =>
            d.Code == DiagnosticCodes.DivisionByZeroNotGuarded);
    }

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

              example Sample {
                Id: "11111111-1111-1111-1111-111111111111"
                Total: 100.00
              }
            }

            pure GetTotal(order: Order): Decimal
              verify "returns the order total" {
                (Order.Sample) == 100.00
              }
            {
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

            import Shared.Types as Shared { Money }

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

            import Ghost.Module as Ghost { Widget }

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

    [Fact]
    public void UfcsCall_ParticipatesInRejectionAnalysis()
    {
        var module = ParseModule("""
            module Test.Domain

            error OrderError {
              Invalid
            }

            shape Order {
              Id: String
            }

            pure Submit(order: Order): Order
              rejects OrderError
            {
              reject OrderError.Invalid;
            }

            pure Process(order: Order): Order {
              return order.Submit();
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.UnhandledRejection);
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
            import Nonexistent.Module as NM { Foo }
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

    [Fact]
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

    [Fact]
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

    [Fact]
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
    // Cross-module function import
    // =========================================================================

    [Fact]
    public void TwoModulesWithFunctionImport_ImportsResolved_NoErrors()
    {
        var helpers = ParseModule("""
            module Helpers.Math

            pure Double(x: Integer): Integer
              verify "doubles its input" {
                (2) == 4
              }
            {
              return x + x;
            }
            """);

        var consumer = ParseModule("""
            module App.Domain

            import Helpers.Math as Math { Double }

            pure Quadruple(x: Integer): Integer
              verify "quadruples its input" {
                (2) == 8
              }
            {
              return Double(x) + Double(x);
            }
            """);

        var result = SemanticAnalyzer.Analyze([helpers, consumer]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ImportMixedTypesAndFunctions_NoErrors()
    {
        var shared = ParseModule("""
            module Shared.Lib

            shape Money {
              Amount: Decimal
            }

            pure Format(x: Integer): String
              verify "formats a value" {
                (1) == "value"
              }
            {
              return "value";
            }
            """);

        var consumer = ParseModule("""
            module App.Domain

            import Shared.Lib as Lib { Money, Format }

            shape Invoice {
              Total: Money
            }

            pure Describe(x: Integer): String
              verify "describes a value" {
                (1) == "value"
              }
            {
              return Format(x);
            }
            """);

        var result = SemanticAnalyzer.Analyze([shared, consumer]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ImportUnknownName_ProducesTRULIC2009()
    {
        var helpers = ParseModule("""
            module Helpers.Math

            pure Double(x: Integer): Integer {
              return x + x;
            }
            """);

        var consumer = ParseModule("""
            module App.Domain

            import Helpers.Math as Math { GhostFn }
            """);

        var result = SemanticAnalyzer.Analyze([helpers, consumer]);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    [Fact]
    public void DuplicateModuleName_IsReported_OnEachCollidingDeclaration()
    {
        // Module name is the identity every later pass keys on; two modules
        // sharing a name would silently shadow one another (the table map is
        // last-wins). Both declarations must be flagged (TRULIC2060) so either
        // file points the author at the clash — and each diagnostic must carry
        // its own module so LSP/CLI attribution routes it to the right file.
        var first = ParseModule("""
            module Test.Dup

            type Email: String
            """);
        var second = ParseModule("""
            module Test.Dup

            type Phone: String
            """);

        var result = SemanticAnalyzer.Analyze([first, second]);

        var dupes = result.ModuleDiagnostics
            .Where(md => md.Diagnostic.Code == DiagnosticCodes.DuplicateModule)
            .ToList();
        Assert.Equal(2, dupes.Count);
        Assert.All(dupes, md =>
        {
            Assert.Equal("Test.Dup", md.ModuleName);
            Assert.Equal(DiagnosticSeverity.Error, md.Diagnostic.Severity);
            Assert.Contains("Test.Dup", md.Diagnostic.Message);
            Assert.Equal(1, md.Diagnostic.Location.Line); // the `module` header line
        });
    }

    [Fact]
    public void DistinctModuleNames_ProduceNoDuplicateDiagnostic()
    {
        var a = ParseModule("""
            module Test.A

            type Email: String
            """);
        var b = ParseModule("""
            module Test.B

            type Phone: String
            """);

        var result = SemanticAnalyzer.Analyze([a, b]);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateModule);
    }
}
