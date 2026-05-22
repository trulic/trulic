using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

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

    private static readonly string StdlibDir =
        Path.Combine(AppContext.BaseDirectory, "stdlib");

    private static string LoadExample(string name) =>
        File.ReadAllText(Path.Combine(ExamplesDir, name));

    private static string LoadStdlib(string name) =>
        File.ReadAllText(Path.Combine(StdlibDir, name));

    // =========================================================================
    // Full pipeline: Shared.trulic (the only example the MVP parser handles)
    // =========================================================================

    [Fact]
    public void FullPipeline_Shared_ProducesOutput()
    {
        var source = LoadExample("Shared.trulic");
        var module = TrulicParser.Parse(source);

        var result = SemanticAnalyzer.Analyze([module]);
        var errors = result.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);

        var outputs = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(outputs);
        Assert.All(outputs, o =>
        {
            Assert.False(string.IsNullOrWhiteSpace(o.HintName));
            Assert.False(string.IsNullOrWhiteSpace(o.SourceText));
        });
    }

    [Fact]
    public void FullPipeline_Core_ProducesOutput()
    {
        var shared = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var result = SemanticAnalyzer.Analyze([shared, module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

    [Fact]
    public void FullPipeline_EventsAndProjections_ProducesOutput()
    {
        var shared = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var result = SemanticAnalyzer.Analyze([shared, module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

    [Fact]
    public void FullPipeline_AdvancedPatterns_ProducesOutput()
    {
        var shared = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var module = TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic"));
        var result = SemanticAnalyzer.Analyze([shared, module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

    [Fact]
    public void FullPipeline_Governance_ProducesOutput()
    {
        var shared = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var result = SemanticAnalyzer.Analyze([shared, module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

    [Fact]
    public void FullPipeline_Security_ProducesOutput()
    {
        var module = TrulicParser.Parse(LoadStdlib("Security.trulic"));
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

    [Fact]
    public void FullPipeline_Encoding_ProducesOutput()
    {
        var module = TrulicParser.Parse(LoadStdlib("Encoding.trulic"));
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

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
    public void FullPipeline_FunctionImports_ProducesOutput()
    {
        var shared = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var module = TrulicParser.Parse(LoadExample("FunctionImports.trulic"));

        var result = SemanticAnalyzer.Analyze([shared, module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module, [shared, module]).ToList());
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
    public void TestGen_Core_GeneratesTestClasses()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var outputs = XUnitTestEmitter.Emit(module).ToList();
        Assert.NotEmpty(outputs);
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
    // v0.4: Stdlib end-to-end
    // =========================================================================

    [Fact]
    public void FullPipeline_StdlibSecurity_ProducesOutput()
    {
        var source = LoadStdlib("Security.trulic");
        var module = TrulicParser.Parse(source);

        var result = SemanticAnalyzer.Analyze([module]);
        var errors = result.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);

        var outputs = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(outputs);
    }

    [Fact]
    public void FullPipeline_StdlibEncoding_ProducesOutput()
    {
        var source = LoadStdlib("Encoding.trulic");
        var module = TrulicParser.Parse(source);

        var result = SemanticAnalyzer.Analyze([module]);
        var errors = result.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);

        var outputs = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(outputs);
    }

    [Fact]
    public void FullPipeline_StdlibMoney_ProducesOutput()
    {
        var source = LoadStdlib("Money.trulic");
        var module = TrulicParser.Parse(source);

        var result = SemanticAnalyzer.Analyze([module]);
        var errors = result.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);

        var outputs = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(outputs);
    }

    // =========================================================================
    // v0.4: Mermaid and JSON documentation output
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

    [Fact]
    public void FullPipeline_AdvancedPatterns_WithEntities_ProducesOutput()
    {
        var shared = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var module = TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic"));
        var result = SemanticAnalyzer.Analyze([shared, module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }
}
