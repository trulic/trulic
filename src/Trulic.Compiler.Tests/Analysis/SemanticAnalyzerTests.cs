using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class SemanticAnalyzerTests
{
    private static ParsedModule ParseModule(string source) =>
        TrulicParser.Parse(source);

    [Fact]
    public void SharedAnalysisPipeline_ReportsTheCompleteOrderedDiagnostics()
    {
        var library = ParseModule("""
            module Test.SharedLibrary
            pure Source(value: Date): Date { return value }
            """);
        var module = ParseModule("""
            module Test.SharedAnalysis
            import Test.SharedLibrary as Shared
            pure Broken(day: Date, zone: Zone, value: Integer, flag: Boolean, divisor: Integer): Integer
            {
              let projected = Shared.Source(day).in(zone)
              let quotient = value / divisor
              return value + flag
            }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([library, module]).Diagnostics
            .Select(d => $"{d.Code}|{d.Severity}|{d.Location.Line}:{d.Location.Column}|{d.Length}|{d.Message}")
            .ToArray();

        Assert.Equal(new[]
        {
            "TRULIC2111|Error|5:19|1|`.in` is defined on an `Instant`, and `Shared.Source(…)` is a `Date`. A `Date`, a `Time` and a `LocalDateTime` carry no zone already, so they need no projection.",
            "TRULIC3001|Error|2:1|1|Function 'Source' has no happy-path verification",
            "TRULIC3001|Error|3:1|1|Function 'Broken' has no happy-path verification",
            "TRULIC2053|Error|6:26|1|divisor `divisor` is not guaranteed to be non-zero, so this division can throw at runtime",
            "TRULIC2117|Error|7:10|1|`Integer + Boolean` is not an operation this language defines. A `Boolean` is not a quantity, so it does not combine with an `Integer`. A `Boolean` compares with `==` and `!=` and nothing else.",
            "TRULIC2204|Warning|3:13|3|`day` is read only by `projected`, which has no effect; remove the parameter, or name it `_day` to keep it",
            "TRULIC2204|Warning|3:24|4|`zone` is read only by `projected`, which has no effect; remove the parameter, or name it `_zone` to keep it",
            "TRULIC2204|Warning|3:67|7|`divisor` is read only by `quotient`, which has no effect; remove the parameter, or name it `_divisor` to keep it",
            "TRULIC2203|Warning|5:7|9|`projected` is never read; remove the `let`, or name it `_projected` to keep it",
            "TRULIC2203|Warning|6:7|8|`quotient` is never read; remove the `let`, or name it `_quotient` to keep it",
        }, diagnostics);
    }

    [Fact]
    public void SharedAnalysisPipeline_AcceptsTheCleanControl()
    {
        var module = ParseModule("""
            module Test.SharedAnalysis
            pure Clean(at: Instant, zone: Zone, value: Integer): Integer
            {
              let _projected = at.in(zone)
              let quotient = (value / 2 rounded Floor to 0).toIntegerExact()
              return value + quotient

              verify "clean" { (Instant("2026-01-01T00:00:00Z"), Zone.Utc, 2) == 3 }
            }
            """);

        Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics);
    }

    [Fact]
    public void Analyze_Empty_Module_List_Returns_Empty_Result_Without_Throwing()
    {
        // SemanticAnalyzer.Analyze must accept an empty modules list
        // without indexing tables[modules[0].Name] for the "primary"
        // symbol table. Callers like VerifyRunner pass empty lists when
        // the input directory has no .trulic files.
        var result = SemanticAnalyzer.Analyze(System.Array.Empty<ParsedModule>());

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
            { return a / b }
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
            error MathError { DivideByZero }
            pure Ratio(a: Integer, b: Integer): Decimal
              rejects MathError
              check b != 0 rejects MathError.DivideByZero
            { return a / b }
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
            {
              return order.Total

              verify "returns the order total" {
                (Order.Sample) == 100.00
              }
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
            {
              return n

              verify "Only rejects" {
                (0) rejects ProcessError.Invalid
              }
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
              reject OrderError.Invalid
            }

            pure Process(order: Order): Order {
              return order.Submit()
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
              return input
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
              return x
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
    // Domain unit types in semantic analysis
    // =========================================================================

    [Fact]
    public void Module_WithDeclaredPhysicalUnitTypes_NoErrors()
    {
        var module = ParseModule("""
            module Test.Units

            type Weight: Decimal
            type Length: Decimal
            type Volume: Decimal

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

    public static TheoryData<string, string, string> ImportedTypeDeclarationRoutes()
    {
        var data = new TheoryData<string, string, string>();
        var declarations = new[]
        {
            "type $NAME: String",
            "shape $NAME { Value: String }",
            "union $NAME { One, Two }",
        };
        var imports = new[]
        {
            "import Test.Reserved",
            "import Test.Reserved { $NAME }",
            "import Test.Reserved as R { $NAME }",
        };
        foreach (var declaration in declarations)
        foreach (var import in imports)
            data.Add(declaration, import, "$NAME");
        return data;
    }

    [Theory]
    [MemberData(nameof(ImportedTypeDeclarationRoutes))]
    public void RemainingBuiltInDeclaration_IsRejectedAcrossImportRoutes(
        string declaration, string import, string reference)
    {
        var library = ParseModule($"module Test.Reserved\n{declaration.Replace("$NAME", "Zone", StringComparison.Ordinal)}");
        var consumer = ParseModule($$"""
            module Test.Consumer
            {{import.Replace("$NAME", "Zone", StringComparison.Ordinal)}}
            shape Holder { Value: {{reference.Replace("$NAME", "Zone", StringComparison.Ordinal)}} }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([library, consumer]).Diagnostics;

        var error = Assert.Single(
            diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Contains("built-in type 'Zone'", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.UndefinedType);
    }

    [Theory]
    [InlineData("type Positive: Positive check value < 100 rejects E.Bad")]
    [InlineData("type Low: Positive\ntype Positive: Low check value < 100 rejects E.Bad")]
    public void ATypeDeclaredTwice_IsReadAsItsFirstDeclaration(string second)
    {
        var diagnostics = SemanticAnalyzer.Analyze([ParseModule($$"""
            module Test.Twice
            error E { Bad }
            type Positive: Integer check value > 0 rejects E.Bad
            {{second}}
            pure Five(): Positive {
              return 5
              verify "five" { () == 5 }
            }
            """)]).Diagnostics;

        Assert.Equal(
            "Duplicate type declaration 'Positive'",
            Assert.Single(diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Message);
    }

    [Theory]
    [MemberData(nameof(ImportedTypeDeclarationRoutes))]
    public void OrdinaryDeclaration_RemainsLegalAcrossImportRoutes(
        string declaration, string import, string reference)
    {
        var library = ParseModule(
            $"module Test.Reserved\n{declaration.Replace("$NAME", "DomainType", StringComparison.Ordinal)}");
        var consumer = ParseModule($$"""
            module Test.Consumer
            {{import.Replace("$NAME", "DomainType", StringComparison.Ordinal)}}
            shape Holder { Value: {{reference.Replace("$NAME", "DomainType", StringComparison.Ordinal)}} }
            """);

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([library, consumer]).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void TwoModulesWithFunctionImport_ImportsResolved_NoErrors()
    {
        var helpers = ParseModule("""
            module Helpers.Math

            pure Double(x: Integer): Integer
            {
              return x + x

              verify "doubles its input" {
                (2) == 4
              }
            }
            """);

        var consumer = ParseModule("""
            module App.Domain

            import Helpers.Math as Math { Double }

            pure Quadruple(x: Integer): Integer
            {
              return Double(x) + Double(x)

              verify "quadruples its input" {
                (2) == 8
              }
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
            {
              return "value"

              verify "formats a value" {
                (1) == "value"
              }
            }
            """);

        var consumer = ParseModule("""
            module App.Domain

            import Shared.Lib as Lib { Money, Format }

            shape Invoice {
              Total: Money
            }

            pure Describe(x: Integer): String
            {
              return Format(x)

              verify "describes a value" {
                (1) == "value"
              }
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
              return x + x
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

    // =========================================================================
    // Seed withdrawal (ADR-0017): `using [Seed]` is an unknown capability
    // =========================================================================

    [Fact]
    public void SeedCapability_IsUnknown_AfterWithdrawal()
    {
        var module = ParseModule("""
            module Test.Cap

            contextual Generate(n: Integer): Integer
              using [Seed]
            {
              return n
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        var hit = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.InvalidCapability);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains("Seed", hit.Message);
        Assert.Contains("Generate", hit.Message);
        Assert.True(hit.Location.Line > 0);
    }

    [Fact]
    public void MomentAndCauseId_RemainValidCapabilities()
    {
        var module = ParseModule("""
            module Test.Cap

            contextual Stamp(label: String): String
              using [Moment, CauseId]
            {
              return label
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.InvalidCapability);
    }

    /// <summary>
    /// Only a contextual function declares capabilities, and its clause names
    /// each once.
    /// </summary>
    [Fact]
    public void UsingClause_OnAPureFunctionOrWithARepeat_ProducesTRULIC2008AtTheClause()
    {
        var module = ParseModule("""
            module Test.Cap

            pure Plain(n: Integer): Integer
              using [Moment]
            {
              return n
            }

            contextual Twice(n: Integer): Integer
              using [Moment, CauseId, Moment]
            {
              return n
            }
            """);

        var hits = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.InvalidCapability)
            .Select(d => (d.Severity, d.Location.Line, d.Location.Column, d.Message, d.Help))
            .ToList();

        Assert.Equal(
            [
                (DiagnosticSeverity.Error, 4, 3,
                    "Function 'Plain' is pure and declares `using [Moment]`, but only a contextual function takes capabilities.",
                    "Declare 'Plain' contextual, or delete the `using` clause."),
                (DiagnosticSeverity.Error, 10, 3,
                    "Function 'Twice' names capability 'Moment' more than once in its `using` clause.",
                    "Name 'Moment' once."),
            ],
            hits);
    }

    // =========================================================================
    // Partial examples (#502): every declared field must be assigned
    // =========================================================================

    [Fact]
    public void Example_OmittingFields_ProducesTRULIC2062()
    {
        var module = ParseModule("""
            module Test.Ex

            shape Pt {
              X: Integer
              Y: Integer
              Label: String

              example Partial {
                X: 1
              }
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        var hit = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.ExampleMissingField);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        // Names the example, the shape, and every missing field.
        Assert.Contains("Partial", hit.Message);
        Assert.Contains("Pt", hit.Message);
        Assert.Contains("'Y'", hit.Message);
        Assert.Contains("'Label'", hit.Message);
        Assert.True(hit.Location.Line > 0);
    }

    [Fact]
    public void Example_AssigningEveryField_ProducesNoTRULIC2062()
    {
        var module = ParseModule("""
            module Test.Ex

            shape Pt {
              X: Integer
              Y: Integer

              example Full {
                X: 1
                Y: 2
              }
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.ExampleMissingField);
    }

    [Fact]
    public void PartialExamples_AreReportedPerExample()
    {
        var module = ParseModule("""
            module Test.Ex

            entity Order {
              Id: Uuid
              Total: Decimal

              example MissingTotal {
                Id: "00000000-0000-0000-0000-000000000001"
              }

              example MissingId {
                Total: 10.00
              }
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        var hits = result.Diagnostics.Where(d => d.Code == DiagnosticCodes.ExampleMissingField).ToList();
        Assert.Equal(2, hits.Count);
        Assert.Contains(hits, d => d.Message.Contains("MissingTotal") && d.Message.Contains("'Total'"));
        Assert.Contains(hits, d => d.Message.Contains("MissingId") && d.Message.Contains("'Id'"));
    }

    // =========================================================================
    // Tag field types (#502): must be attribute-argument-legal
    // =========================================================================

    [Fact]
    public void Tag_WithDecimalField_ProducesTRULIC2063()
    {
        var module = ParseModule("""
            module Test.Tags

            tag Limit {
              Max: Decimal
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        var hit = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.UnsupportedTagFieldType);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains("Limit", hit.Message);
        Assert.Contains("Max", hit.Message);
        Assert.Contains("Decimal", hit.Message);
        Assert.True(hit.Location.Line > 0);
    }

    [Fact]
    public void Tag_EveryIllegalFieldIsReported()
    {
        var module = ParseModule("""
            module Test.Tags

            tag Audit {
              At: Instant
              By: Uuid
              Note: String
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        var hits = result.Diagnostics.Where(d => d.Code == DiagnosticCodes.UnsupportedTagFieldType).ToList();
        Assert.Equal(2, hits.Count);
        Assert.Contains(hits, d => d.Message.Contains("At") && d.Message.Contains("Instant"));
        Assert.Contains(hits, d => d.Message.Contains("By") && d.Message.Contains("Uuid"));
    }

    [Fact]
    public void Tag_WithAttributeLegalFields_ProducesNoTRULIC2063()
    {
        var module = ParseModule("""
            module Test.Tags

            tag Owner {
              Team: String
              Tier: Integer
              Active: Boolean
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.UnsupportedTagFieldType);
    }

    // =========================================================================
    // #468(b): alias-qualified calls participate in rejection analysis. A call
    // written `E1.Risky(x)` parses as a qualified target; the call-graph walk
    // must see it so the same TRULIC2027/2028 obligations apply as for a bare
    // `Risky(x)`.
    // =========================================================================

    private static ParsedModule RejecterLibModule() => ParseModule("""
        module Lib.Validation

        error EErr {
          Bad
        }

        pure Risky(x: Integer): Integer
          rejects EErr
        {
          reject EErr.Bad

          verify "rejects" {
            (0) rejects EErr.Bad
          }
        }
        """);

    [Fact]
    public void AliasQualifiedCall_ToRejecter_WithoutRejects_ProducesTRULIC2027()
    {
        var lib = RejecterLibModule();
        var app = ParseModule("""
            module App.Main

            import Lib.Validation as E1 { Risky }

            pure Caller(x: Integer): Integer {
              let r = E1.Risky(x)
              return r
            }
            """);

        var result = SemanticAnalyzer.Analyze([lib, app]);

        var unhandled = Assert.Single(result.Diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection && d.Message.Contains("Risky"));
        Assert.Contains("EErr", unhandled.Message);
    }

    [Fact]
    public void AliasQualifiedCall_ToRejecter_WithDifferentRejects_ProducesTRULIC2028()
    {
        var lib = RejecterLibModule();
        var app = ParseModule("""
            module App.Main

            import Lib.Validation as E1 { Risky }

            error AppErr {
              Nope
            }

            pure Caller(x: Integer): Integer
              rejects AppErr
            {
              let r = E1.Risky(x)
              return r

              verify "rejects" {
                (0) rejects AppErr.Nope
              }
            }
            """);

        var result = SemanticAnalyzer.Analyze([lib, app]);

        Assert.Contains(result.Diagnostics, d =>
            d.Code == DiagnosticCodes.IncompatibleRejection && d.Message.Contains("Risky"));
    }

    [Fact]
    public void AliasQualifiedCall_ToRejecter_SameRejects_NoDiagnostic()
    {
        // Auto-propagation: a caller that declares the same rejects type as the
        // alias-qualified callee needs no match — no false TRULIC2027/2028.
        var lib = RejecterLibModule();
        var app = ParseModule("""
            module App.Main

            import Lib.Validation as E1 { Risky, EErr }

            pure Caller(x: Integer): Integer
              rejects EErr
            {
              let r = E1.Risky(x)
              return r

              verify "rejects" {
                (0) rejects EErr.Bad
              }
            }
            """);

        var result = SemanticAnalyzer.Analyze([lib, app]);

        Assert.DoesNotContain(result.Diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection
            || d.Code == DiagnosticCodes.IncompatibleRejection);
    }

    [Fact]
    public void AliasQualifiedCall_HandledByMatch_NoUnhandledDiagnostic()
    {
        // A qualified match subject `match E1.Risky(x) { ... }` is handled just
        // like a bare one — the per-site handled set must recognize it.
        var lib = RejecterLibModule();
        var app = ParseModule("""
            module App.Main

            import Lib.Validation as E1 { Risky }

            pure Caller(x: Integer): Integer {
              let r = match E1.Risky(x) {
                _ => 0
              }
              return r
            }
            """);

        var result = SemanticAnalyzer.Analyze([lib, app]);

        Assert.DoesNotContain(result.Diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection);
    }
}
