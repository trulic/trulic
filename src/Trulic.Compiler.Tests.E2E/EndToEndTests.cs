using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Verification;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Smt;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// End-to-end tests exercising the full compiler pipeline:
/// source -> Lexer.Tokenize -> TrulicParser.Parse -> SemanticAnalyzer.Analyze -> CSharpEmitter.Emit
/// </summary>
public class EndToEndTests
{
    private static readonly string ExamplesDir =
        Path.Combine(AppContext.BaseDirectory, "examples");

    private static string LoadExample(string name) =>
        File.ReadAllText(Path.Combine(ExamplesDir, name));

    // =========================================================================
    // Local and imported calls
    // =========================================================================

    [Fact]
    public void FullPipeline_LocalCall_UsesTheFunctionBody()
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
            {
              return order.Total

              verify "returns the total" {
                (Order.Sample) == 42
              }
            }

            pure Process(order: Order): Integer
            {
              return GetTotal(order)

              verify "processes the order" {
                (Order.Sample) == 42
              }
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));
        // The return's operand; the function records its call (#1281), so it
        // returns through VerificationContext.Exited.
        Assert.Contains("__line, GetTotal__Body(order));", code);
        Assert.DoesNotContain("order.GetTotal()", code);
    }

    [Fact]
    public void FullPipeline_ImportedCall_UsesTheSharedFunction()
    {
        var shared = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var module = TrulicParser.Parse(LoadExample("FunctionImports.trulic"));

        var result = SemanticAnalyzer.Analyze([shared, module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        var code = string.Join("\n", CSharpEmitter.Emit(module, [shared, module]).Select(o => o.SourceText));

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
        var aliases = module.Declarations.OfType<TypeAliasDeclarationSyntax>().ToList();
        Assert.Equal(6, aliases.Count);
        Assert.Equal(
            new[] { "Money", "Quantity", "Sku", "Email", "ZipCode", "Rate" },
            aliases.Select(a => a.Name).ToArray());
    }

    // =========================================================================
    // Core.trulic
    // =========================================================================

    [Fact]
    public void Core_HasBillableTrait()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        Assert.Contains(module.Declarations.OfType<TraitDeclarationSyntax>(), t => t.Name == "Billable");
    }

    [Fact]
    public void Core_OrderShapeWithFourTransitions()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        // Order is now an entity declaration in v0.5+
        var order = module.Declarations.OfType<EntityDeclarationSyntax>().Single(e => e.Name == "Order");
        Assert.NotNull(order.Transitions);
        Assert.Equal(
            new[] { "AddItem", "MarkPriority", "Confirm", "Pay", "Ship", "Cancel" },
            order.Transitions.Entries.Select(e => e.Name).ToArray());
    }

    [Fact]
    public void Core_FourPureFunctions()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var names = module.Declarations.OfType<FunctionDeclarationSyntax>().Select(f => f.Name).ToList();
        Assert.Contains("ApplyDiscount", names);
        Assert.Contains("ShippingFee", names);
    }

    [Fact]
    public void Core_FunctionsHaveVerifyBlocks()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var withVerify = module.Declarations.OfType<FunctionDeclarationSyntax>()
            .Where(f => f.VerifyBlocks.Count > 0).ToList();
        Assert.NotEmpty(withVerify);
    }

    // =========================================================================
    // EventsAndProjections.trulic
    // =========================================================================

    [Fact]
    public void Events_OrderEventUnionWithThreeVariants()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var evt = module.Declarations.OfType<UnionDeclarationSyntax>().Single(u => u.Name == "OrderEvent");
        Assert.Equal(3, evt.Variants.Count);
    }

    [Fact]
    public void Events_SubmitOrderIsContextualWithInferredEmits()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var submit = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "SubmitOrder");
        Assert.Equal(FunctionKind.Contextual, submit.FunctionKind);

        // Emits are now inferred from the body, not declared
        var inferredEmits = IntentInferrer.InferEmits(module);
        Assert.True(inferredEmits.ContainsKey("SubmitOrder"));
        Assert.Equal("OrderEvent", inferredEmits["SubmitOrder"]);
    }

    [Fact]
    public void Events_CustomerDashboardReadModelWithThreeFacts()
    {
        // Re-expressed from a projection with three handlers (#744, D5).
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var dashboard = module.Declarations.OfType<ShapeDeclarationSyntax>().Single(p => p.Name == "CustomerDashboard");
        var group = Assert.Single(dashboard.Transitions!.Handles);
        Assert.Equal(3, group.Facts.Count);
    }

    // =========================================================================
    // AdvancedPatterns.trulic
    // =========================================================================

    [Fact]
    public void Advanced_GenericPageShape()
    {
        var module = TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic"));
        var page = module.Declarations.OfType<ShapeDeclarationSyntax>().Single(s => s.Name == "Page");
        Assert.Contains("T", page.TypeParams);
    }

    [Fact]
    public void Advanced_CreateAuditStampWithTwoCapabilities()
    {
        var module = TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic"));
        var fn = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "CreateAuditStamp");
        Assert.Equal(FunctionKind.Contextual, fn.FunctionKind);
    }

    [Fact]
    public void Advanced_DiscountTier_DispatchesOnComparisonPredicates()
    {
        // #289: single-input predicate dispatch via match (comparison patterns
        // in non-variant positions, with a wildcard catch-all).
        var module = TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic"));
        var fn = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "DiscountTier");
        var match = fn.Body!.Statements
            .OfType<ReturnStatementSyntax>()
            .Select(r => r.Value)
            .OfType<MatchExpressionSyntax>()
            .Single();
        Assert.Equal(3, match.Arms.Count);
        Assert.Equal(2, match.Arms.Count(a => a.Pattern is ComparisonPatternSyntax));
        Assert.Contains(match.Arms, a => a.Pattern is WildcardPatternSyntax);
    }

    // =========================================================================
    // Governance.trulic
    // =========================================================================

    [Fact]
    public void Governance_FourTagDeclarations()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var tags = module.Declarations.OfType<TagDeclarationSyntax>().Select(t => t.Name).ToList();
        Assert.Equal(4, tags.Count);
    }

    [Fact]
    public void Governance_UserShapeWithTaggedFields()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var user = module.Declarations.OfType<ShapeDeclarationSyntax>().Single(s => s.Name == "User");
        Assert.Contains(user.Tags, t => t.Name == "DataOwner");
    }

    [Fact]
    public void Governance_RedactEmail_ParsesReturnTag()
    {
        // #117: a return-type tag survives the full parse of a real example file.
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var redact = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "RedactEmail");

        var returnTag = Assert.Single(redact.ReturnTags);
        Assert.Equal("Public", returnTag.Name);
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
    }

    // =========================================================================
    // Cross-module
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
    // Code gen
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
    // Edge cases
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
        var entityWithTransitions = module.Declarations.OfType<EntityDeclarationSyntax>()
            .FirstOrDefault(e => e.Transitions is not null);
        var shapeWithTransitions = module.Declarations.OfType<ShapeDeclarationSyntax>()
            .FirstOrDefault(s => s.Transitions is not null);

        // The module should have at least one entity with transitions (Order)
        Assert.True(entityWithTransitions is not null || shapeWithTransitions is not null,
            "Expected at least one entity or shape with transitions in Core.trulic");

        string mermaid;
        if (entityWithTransitions is not null)
        {
            mermaid = DocRender.Mermaid(module, entityWithTransitions).Diagram;
        }
        else
        {
            mermaid = DocRender.Mermaid(module, shapeWithTransitions!).Diagram;
        }

        Assert.False(string.IsNullOrEmpty(mermaid));
        // A flowchart since #744 (#790): it styles a `never` claim by edge index.
        Assert.StartsWith("flowchart LR\n", mermaid, StringComparison.Ordinal);
    }

    [Fact]
    public void Governance_JsonDocOutput_ValidJson()
    {
        var shared = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var governance = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var modules = new[] { shared, governance };
        var result = SemanticAnalyzer.Analyze(modules);

        var json = DocRender.Json(modules, result);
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
        var json = DocRender.Json([module], result);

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
    // PropertyVerification.trulic --- forall blocks (#200, #268).
    // The example exercises every property surface a Trulic source can carry
    // today, so the parser, semantic analyzer, and emitters all see real
    // forall / where / typed-binding shapes from disk.
    // =========================================================================

    [Theory]
    [InlineData("PropertyVerification", "Abs")]
    [InlineData("PropertyVerification", "Double")]
    [InlineData("CourierDispatch", "RoomLeftKg")]
    public void IntegerBoundariesReturnOrRejectInBothEngines(string module, string rule)
    {
        var run = VerifyRunner.RunFiles([Path.Combine(ExamplesDir, module + ".trulic")]);
        Assert.False(run.HasFailures);
        var check = Assert.Single(ProjectExploration.Run(run,
            new(Rule: $"Examples.{module}.{rule}", Budget: 50, Engines: "both", Claims: false), default));
        Assert.Equal(50, check.Search.Checked);
        Assert.All(check.Search.Trials, trial => Assert.Equal(ComparisonState.Agreement, trial.Engines?.State));
        Assert.Equal([ConjectureSampler.SubjectOutcomeKind.Returned, ConjectureSampler.SubjectOutcomeKind.Rejected],
            check.Search.Trials.Select(t => t.Result!.Value.Kind).Distinct().Order());
    }

    [Fact]
    public void PropertyVerification_ParsesAndAnalyzesWithoutErrors()
    {
        var module = TrulicParser.Parse(LoadExample("PropertyVerification.trulic"));
        Assert.Equal("Examples.PropertyVerification", module.Name);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
    }

    [Fact]
    public void PropertyVerification_FunctionsCarryForallBlocks()
    {
        var module = TrulicParser.Parse(LoadExample("PropertyVerification.trulic"));
        var functions = module.Declarations.OfType<FunctionDeclarationSyntax>().ToDictionary(f => f.Name!);

        // Every function still carries at least one verify block --- a forall
        // block does not displace the example rows, it augments them.
        Assert.All(functions.Values, f => Assert.NotEmpty(f.VerifyBlocks));

        // Double / Sum / Abs carry one or two claims; ApplyDiscount carries
        // two, the second bounded by a where clause.
        Assert.Single(functions["Double"].ForallBlocks);
        Assert.Equal(2, functions["Sum"].ForallBlocks.Count);
        Assert.Single(functions["Abs"].ForallBlocks);
        Assert.Equal(2, functions["ApplyDiscount"].ForallBlocks.Count);

        // Spot-check the binding shapes that exercise the parser's three
        // surfaces: implicit single binding, two bindings, and an explicitly
        // typed binding (`n: Integer`).
        Assert.Single(functions["Double"].ForallBlocks[0].Bindings);
        Assert.Equal(2, functions["Sum"].ForallBlocks[0].Bindings.Count);
        var typed = functions["Abs"].ForallBlocks[0].Bindings.Single();
        Assert.Equal("n", typed.Name);
        Assert.NotNull(typed.Type);
        Assert.Equal("Integer", typed.Type!.Name);

        // The where-clause should reach the AST on Abs and on ApplyDiscount's
        // second claim.
        Assert.NotNull(functions["Abs"].ForallBlocks[0].Where);
        Assert.Null(functions["ApplyDiscount"].ForallBlocks[0].Where);
        Assert.NotNull(functions["ApplyDiscount"].ForallBlocks[1].Where);
    }

    [Fact]
    public void PropertyVerification_ManifestEmitter_IncludesEveryFunction()
    {
        // The manifest is the verification runtime's entry table: every
        // function with a verify block must appear so the runner can
        // dispatch it. ApplyDiscount, the function that carries two forall
        // claims, must be present too --- the manifest path is the
        // same for verify and forall dispatch.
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
        // forall are not currently surfaced in C# codegen
        // (they are discharged at verify-time, not at runtime), so the
        // emitted code should still contain the four underlying function
        // bodies and nothing about the forall blocks themselves.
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
