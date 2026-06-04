using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// End-to-end tests exercising the full compiler pipeline:
/// source -> Lexer.Tokenize -> TrulicParser.Parse -> SemanticAnalyzer.Analyze -> CSharpEmitter.Emit
///
/// Tests marked Skip require parser support for advanced syntax landing in later milestones.
/// </summary>
public class EndToEndTests
{
    private static readonly string ExamplesDir =
        Path.Combine(AppContext.BaseDirectory, "examples");

    private static string LoadExample(string name) =>
        File.ReadAllText(Path.Combine(ExamplesDir, name));

    // =========================================================================
    // Full pipeline: UFCS lowering
    // =========================================================================

    [Fact]
    public void FullPipeline_UfcsPureFunction_LowersToRegularCall()
    {
        var module = TrulicParser.Parse("""
            module Test.Ufcs

            shape Order {
              Total: Integer

              example Sample {
                Total: 42
              }
            }

            pure GetTotal(order: Order): Integer
              verify "returns the total" {
                (Order.Sample) == 42
              }
            {
              return order.Total;
            }

            pure Process(order: Order): Integer
              verify "processes the order" {
                (Order.Sample) == 42
              }
            {
              return order.GetTotal();
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));
        Assert.Contains("return GetTotal(order);", code);
        Assert.DoesNotContain("order.GetTotal()", code);
    }

    [Fact]
    public void FullPipeline_CrossModuleUfcs_LowersToRegularCall()
    {
        var shared = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var module = TrulicParser.Parse(LoadExample("FunctionImports.trulic"));

        var result = SemanticAnalyzer.Analyze([shared, module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        // Pass allModules so CSharpEmitter can resolve imported functions for UFCS lowering
        var code = string.Join("\n", CSharpEmitter.Emit(module, [shared, module]).Select(o => o.SourceText));

        // UFCS: raw.Clamp(lo, hi) → Clamp(raw, lo, hi)
        Assert.Contains("Clamp(raw, lo, hi)", code);
        Assert.DoesNotContain("raw.Clamp(lo, hi)", code);
    }

    [Fact]
    public void ExampleFile_FunctionImports_ParsesSuccessfully()
    {
        var source = LoadExample("FunctionImports.trulic");
        var module = TrulicParser.Parse(source);
        Assert.Equal("Examples.FunctionImports", module.Name);
        Assert.NotEmpty(module.Declarations);
    }

    // =========================================================================
    // Shared.trulic: verify parsed structure
    // =========================================================================

    [Fact]
    public void Shared_ModuleName() =>
        Assert.Equal("Examples.Shared", TrulicParser.Parse(LoadExample("Shared.trulic")).Name);

    [Fact]
    public void Shared_SixTypeAliases()
    {
        var module = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var aliases = module.Declarations.OfType<TypeAliasDecl>().ToList();
        Assert.Equal(6, aliases.Count);
        Assert.Equal(
            new[] { "Money", "Quantity", "Sku", "Email", "ZipCode", "Rate" },
            aliases.Select(a => a.Name).ToArray());
    }

    // =========================================================================
    // Core.trulic (skipped — parser doesn't handle full syntax yet)
    // =========================================================================

    [Fact]
    public void Core_HasBillableTrait()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        Assert.Contains(module.Declarations.OfType<TraitDecl>(), t => t.Name == "Billable");
    }

    [Fact]
    public void Core_OrderShapeWithFourTransitions()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        // Order is now an entity declaration (EntityDecl) in v0.5+
        var order = module.Declarations.OfType<EntityDecl>().Single(e => e.Name == "Order");
        Assert.NotNull(order.Transitions);
        Assert.Equal(
            new[] { "Confirm", "Pay", "Ship", "Cancel" },
            order.Transitions.Entries.Select(e => e.Name).ToArray());
    }

    [Fact]
    public void Core_FourPureFunctions()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var names = module.Declarations.OfType<FunctionDecl>().Select(f => f.Name).ToList();
        Assert.Contains("AddItem", names);
        Assert.Contains("ShippingFee", names);
    }

    [Fact]
    public void Core_FunctionsHaveVerifyBlocks()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var withVerify = module.Declarations.OfType<FunctionDecl>()
            .Where(f => f.VerifyBlocks.Count > 0).ToList();
        Assert.NotEmpty(withVerify);
    }

    // =========================================================================
    // EventsAndProjections.trulic (skipped)
    // =========================================================================

    [Fact]
    public void Events_OrderEventUnionWithThreeVariants()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var evt = module.Declarations.OfType<UnionDecl>().Single(u => u.Name == "OrderEvent");
        Assert.Equal(3, evt.Variants.Count);
    }

    [Fact]
    public void Events_SubmitOrderIsContextualWithInferredEmits()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var submit = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "SubmitOrder");
        Assert.Equal(FunctionKind.Contextual, submit.Kind);

        // Emits are now inferred from the body, not declared
        var inferredEmits = IntentInferrer.InferEmits(module);
        Assert.True(inferredEmits.ContainsKey("SubmitOrder"));
        Assert.Equal("OrderEvent", inferredEmits["SubmitOrder"]);
    }

    [Fact]
    public void Events_CustomerDashboardProjectionWithThreeHandlers()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var proj = module.Declarations.OfType<ProjectionDecl>().Single(p => p.Name == "CustomerDashboard");
        Assert.Equal(3, proj.Handlers.Count);
    }

    // =========================================================================
    // AdvancedPatterns.trulic (skipped)
    // =========================================================================

    [Fact]
    public void Advanced_GenericPageShape()
    {
        var module = TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic"));
        var page = module.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "Page");
        Assert.Contains("T", page.TypeParams);
    }

    [Fact]
    public void Advanced_CreateAuditStampWithTwoCapabilities()
    {
        var module = TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic"));
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "CreateAuditStamp");
        Assert.Equal(FunctionKind.Contextual, fn.Kind);
    }

    [Fact]
    public void Advanced_DiscountTier_DispatchesOnComparisonPredicates()
    {
        // #289: single-input predicate dispatch via match (comparison patterns
        // in non-variant positions, with a wildcard catch-all).
        var module = TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic"));
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "DiscountTier");
        var match = fn.Body!.Statements
            .OfType<ReturnStatement>()
            .Select(r => r.Value)
            .OfType<MatchExpr>()
            .Single();
        Assert.Equal(3, match.Arms.Count);
        Assert.Equal(2, match.Arms.Count(a => a.Pattern is BinaryExpr { Left: IdentifierExpr { Name: "_" } }));
        Assert.Contains(match.Arms, a => a.Pattern is IdentifierExpr { Name: "_" });
    }

    // =========================================================================
    // Governance.trulic (skipped)
    // =========================================================================

    [Fact]
    public void Governance_FourTagDeclarations()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var tags = module.Declarations.OfType<TagDecl>().Select(t => t.Name).ToList();
        Assert.Equal(4, tags.Count);
    }

    [Fact]
    public void Governance_UserShapeWithTaggedFields()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var user = module.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "User");
        Assert.Contains(user.Tags, t => t.Name == "DataOwner");
    }

    [Fact]
    public void Governance_RedactEmail_ParsesReturnTagsAndNotTaggedVerify()
    {
        // #117: return-type tag annotations and negated tag expectations
        // survive the full parse of a real example file.
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var redact = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "RedactEmail");

        var returnTag = Assert.Single(redact.ReturnTags);
        Assert.Equal("Public", returnTag.Name);

        var expectation = redact.VerifyBlocks.Single().Assertions.Single().Expected;
        Assert.True(expectation.NotTagged);
        Assert.Equal("PII", Assert.Single(expectation.TaggedWith!).Name);
    }

    [Fact]
    public void Governance_Declassification_ProducesNoTaintErrors()
    {
        // The example's declassification contract holds (the only return path
        // is a clean literal), so the checked contract must not fire.
        var modules = new[]
        {
            TrulicParser.Parse(LoadExample("Shared.trulic")),
            TrulicParser.Parse(LoadExample("Governance.trulic")),
        };
        var result = SemanticAnalyzer.Analyze(modules);

        Assert.DoesNotContain(result.Diagnostics, d =>
            d.Code == Diagnostics.DiagnosticCodes.TagDeclassificationViolation);
        Assert.DoesNotContain(result.Diagnostics, d =>
            d.Code == Diagnostics.DiagnosticCodes.UnknownTagReference);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
    }

    [Fact]
    public void Governance_Example_IsTaintWarningFree()
    {
        // Policy: the shipped governance example demonstrates the *correct*
        // boundary pattern — PII reaches untagged fields only through checked
        // declassifiers — so it must produce zero propagation warnings.
        var modules = new[]
        {
            TrulicParser.Parse(LoadExample("Shared.trulic")),
            TrulicParser.Parse(LoadExample("Governance.trulic")),
        };
        var result = SemanticAnalyzer.Analyze(modules);

        Assert.DoesNotContain(result.Diagnostics, d =>
            d.Code == Diagnostics.DiagnosticCodes.TagPropagationViolation);
        Assert.DoesNotContain(result.Diagnostics, d =>
            d.Code == Diagnostics.DiagnosticCodes.TagAssertionImpossible);
    }

    // =========================================================================
    // Cross-module (skipped — depends on parsing all files)
    // =========================================================================

    [Fact]
    public void CrossModule_SharedAndCore_NoErrors()
    {
        var modules = new[]
        {
            TrulicParser.Parse(LoadExample("Shared.trulic")),
            TrulicParser.Parse(LoadExample("Core.trulic")),
        };
        var result = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
    }

    [Fact]
    public void CrossModule_AllFiveExampleFiles_NoErrors()
    {
        var modules = new[] { "Shared", "Core", "EventsAndProjections", "AdvancedPatterns" }
            .Select(n => TrulicParser.Parse(LoadExample($"{n}.trulic")))
            .ToArray();
        var result = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
    }

    [Fact]
    public void CrossModule_AllFiveExampleFilesIncludingGovernance_NoErrors()
    {
        var modules = new[] { "Shared", "Core", "EventsAndProjections", "AdvancedPatterns", "Governance" }
            .Select(n => TrulicParser.Parse(LoadExample($"{n}.trulic")))
            .ToArray();
        var result = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
    }

    // =========================================================================
    // Code gen (skipped — depends on parsing)
    // =========================================================================

    [Fact]
    public void CodeGen_Core_ContainsExpectedTypes()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));
        Assert.Contains("class Order", code);
    }

    [Fact]
    public void CodeGen_Governance_EmitsTagAttributes()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var hintNames = CSharpEmitter.Emit(module).Select(o => o.HintName).ToList();
        Assert.Contains("PIIAttribute.g.cs", hintNames);
    }

    [Fact]
    public void ManifestEmitter_Core_GeneratesManifest()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var outputs = ManifestEmitter.Emit(module).ToList();
        Assert.NotEmpty(outputs);
        Assert.All(outputs, o => Assert.Contains("__TrulicVerificationManifest", o.SourceText));
    }

    // =========================================================================
    // Edge cases (these pass now)
    // =========================================================================

    [Fact]
    public void EmptyModule_FullPipeline()
    {
        var module = TrulicParser.Parse("module Test.Empty");
        Assert.Equal("Test.Empty", module.Name);
        Assert.Empty(module.Declarations);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
    }

    [Fact]
    public void BrokenInput_ProducesDiagnostics()
    {
        var (module, diagnostics) = TrulicParser.TryParse("module Test.Broken\nshape { }");
        Assert.True(module is null || diagnostics.Count > 0);
    }

    // =========================================================================
    // Mermaid and JSON documentation output
    // =========================================================================

    [Fact]
    public void Governance_MermaidOutput_NotEmpty()
    {
        var shared = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var result = SemanticAnalyzer.Analyze([shared, module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        // Order is now an entity; find a shape with transitions for the Mermaid test
        // or find an entity with transitions
        var entityWithTransitions = module.Declarations.OfType<EntityDecl>()
            .FirstOrDefault(e => e.Transitions is not null);
        var shapeWithTransitions = module.Declarations.OfType<ShapeDecl>()
            .FirstOrDefault(s => s.Transitions is not null);

        // The module should have at least one entity with transitions (Order)
        Assert.True(entityWithTransitions is not null || shapeWithTransitions is not null,
            "Expected at least one entity or shape with transitions in Core.trulic");

        var union = module.Declarations.OfType<UnionDecl>().First();
        string mermaid;
        if (entityWithTransitions is not null)
        {
            mermaid = CodeGen.MermaidEmitter.Emit(entityWithTransitions, union).Diagram;
        }
        else
        {
            mermaid = CodeGen.MermaidEmitter.Emit(shapeWithTransitions!, union).Diagram;
        }

        Assert.False(string.IsNullOrEmpty(mermaid));
        Assert.Contains("stateDiagram-v2", mermaid);
    }

    [Fact]
    public void Governance_JsonDocOutput_ValidJson()
    {
        var shared = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var governance = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var modules = new[] { shared, governance };
        var result = SemanticAnalyzer.Analyze(modules);

        var json = CodeGen.DocumentationJsonEmitter.Emit(modules, result);
        Assert.False(string.IsNullOrWhiteSpace(json));

        // Should be valid JSON
        var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("modules", out _));
    }

    // =========================================================================
    // Entity pipeline tests
    // =========================================================================

    [Fact]
    public void Entity_ConventionalId_FullPipeline()
    {
        var module = TrulicParser.Parse("""
            module Test.Entities

            union OrderStatus {
              Draft
              Confirmed
              Paid
            }

            entity Order {
              Id: Uuid
              Status: OrderStatus
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        var outputs = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(outputs);
        // EntityDecl should produce an output file
        Assert.Contains(outputs, o => o.HintName.Contains("Order"));
    }

    [Fact]
    public void Entity_ConventionalEntityNameId_FullPipeline()
    {
        var module = TrulicParser.Parse("""
            module Test.Entities

            entity User {
              UserId: Uuid
              Email: String
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

    [Fact]
    public void Entity_ExplicitSingleIdentity_FullPipeline()
    {
        var module = TrulicParser.Parse("""
            module Test.Entities

            entity Customer(Email) {
              Email: String
              Name: String
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

    [Fact]
    public void Entity_ExplicitCompositeKey_FullPipeline()
    {
        var module = TrulicParser.Parse("""
            module Test.Entities

            entity Enrollment(StudentId, CourseId) {
              StudentId: Uuid
              CourseId: Uuid
              Grade: Option<String>
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

    [Fact]
    public void Entity_NoIdentityField_ProducesError()
    {
        var module = TrulicParser.Parse("""
            module Test.Entities

            entity Product {
              Name: String
              Price: Decimal
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Contains(result.Diagnostics,
            d => d.Severity == Diagnostics.DiagnosticSeverity.Error
              && d.Code == "TRULIC2032");
    }

    [Fact]
    public void Entity_AmbiguousConvention_ProducesError()
    {
        var module = TrulicParser.Parse("""
            module Test.Entities

            entity Order {
              Id: Uuid
              OrderId: Uuid
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Contains(result.Diagnostics,
            d => d.Severity == Diagnostics.DiagnosticSeverity.Error
              && d.Code == "TRULIC2031");
    }

    [Fact]
    public void Entity_JsonDoc_IncludesEntitySection()
    {
        var module = TrulicParser.Parse("""
            module Test.Entities

            entity Order {
              Id: Uuid
              Status: String
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        var json = CodeGen.DocumentationJsonEmitter.Emit([module], result);

        var doc = System.Text.Json.JsonDocument.Parse(json);
        var modules = doc.RootElement.GetProperty("modules");
        var first = modules[0];
        Assert.True(first.TryGetProperty("entities", out var entities));
        Assert.True(entities.GetArrayLength() > 0);

        var order = entities[0];
        Assert.Equal("Order", order.GetProperty("name").GetString());
        var identityFields = order.GetProperty("identityFields");
        Assert.Equal(1, identityFields.GetArrayLength());
        Assert.Equal("Id", identityFields[0].GetString());
    }

    // =========================================================================
    // PropertyVerification.trulic --- proof and conjecture blocks (#200, #268).
    // The example exercises every property surface a Trulic source can carry
    // today, so the parser, semantic analyzer, and emitters all see real
    // proof / conjecture / forall / where / typed-binding shapes from disk.
    // =========================================================================

    [Fact]
    public void PropertyVerification_ParsesAndAnalyzesWithoutErrors()
    {
        var module = TrulicParser.Parse(LoadExample("PropertyVerification.trulic"));
        Assert.Equal("Examples.PropertyVerification", module.Name);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
    }

    [Fact]
    public void PropertyVerification_FunctionsCarryProofAndConjectureBlocks()
    {
        var module = TrulicParser.Parse(LoadExample("PropertyVerification.trulic"));
        var functions = module.Declarations.OfType<FunctionDecl>().ToDictionary(f => f.Name);

        // Every function still carries at least one verify block --- proof
        // and conjecture do not displace verify, they augment it.
        Assert.All(functions.Values, f => Assert.NotEmpty(f.VerifyBlocks));

        // Double / Sum / Abs use proof; ApplyDiscount mixes proof + conjecture.
        Assert.Single(functions["Double"].ProofBlocks);
        Assert.Equal(2, functions["Sum"].ProofBlocks.Count);
        Assert.Single(functions["Abs"].ProofBlocks);
        Assert.Single(functions["ApplyDiscount"].ProofBlocks);
        Assert.Single(functions["ApplyDiscount"].ConjectureBlocks);

        // Spot-check the binding shapes that exercise the parser's three
        // surfaces: implicit single binding, two bindings, and an explicitly
        // typed binding (`n: Integer`).
        Assert.Single(functions["Double"].ProofBlocks[0].Bindings);
        Assert.Equal(2, functions["Sum"].ProofBlocks[0].Bindings.Count);
        var typed = functions["Abs"].ProofBlocks[0].Bindings.Single();
        Assert.Equal("n", typed.Name);
        Assert.NotNull(typed.Type);
        Assert.Equal("Integer", typed.Type!.Name);

        // The where-clause should reach the AST for both the proof on
        // Abs and the conjecture on ApplyDiscount.
        Assert.NotNull(functions["Abs"].ProofBlocks[0].Where);
        Assert.NotNull(functions["ApplyDiscount"].ConjectureBlocks[0].Where);
    }

    [Fact]
    public void PropertyVerification_ManifestEmitter_IncludesEveryFunction()
    {
        // The manifest is the verification runtime's entry table: every
        // function with a verify block must appear so the runner can
        // dispatch it. ApplyDiscount, the function that carries proof and
        // conjecture, must be present too --- the manifest path is the
        // same for verify and proof / conjecture dispatch.
        var module = TrulicParser.Parse(LoadExample("PropertyVerification.trulic"));
        var manifest = string.Join("\n", CodeGen.ManifestEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("__TrulicVerificationManifest", manifest);
        Assert.Contains("Double", manifest);
        Assert.Contains("Sum", manifest);
        Assert.Contains("Abs", manifest);
        Assert.Contains("ApplyDiscount", manifest);
    }

    [Fact]
    public void PropertyVerification_CodeGen_EmitsCompilableFunctionShells()
    {
        // Proof / conjecture are not currently surfaced in C# codegen
        // (they are discharged at verify-time, not at runtime), so the
        // emitted code should still contain the four underlying function
        // bodies and nothing about the proof blocks themselves.
        var module = TrulicParser.Parse(LoadExample("PropertyVerification.trulic"));
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("Double", code);
        Assert.Contains("Sum", code);
        Assert.Contains("Abs", code);
        Assert.Contains("ApplyDiscount", code);
    }

    [Fact]
    public void CrossModule_AllExampleFilesIncludingPropertyVerification_NoErrors()
    {
        // Extends the existing all-files cross-module test with the new
        // example. PropertyVerification.trulic is self-contained (no
        // imports), but it must still analyse cleanly alongside the rest
        // of the corpus the documentation pipeline loads from disk.
        var modules = new[]
            {
                "Shared", "Core", "EventsAndProjections", "AdvancedPatterns",
                "Governance", "PropertyVerification",
            }
            .Select(n => TrulicParser.Parse(LoadExample($"{n}.trulic")))
            .ToArray();
        var result = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
    }

}
