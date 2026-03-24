using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

namespace Trulic.Compiler.Tests.Integration;

/// <summary>
/// End-to-end integration tests exercising the full compiler pipeline:
/// source -> Lexer.Tokenize -> TrulicParser.Parse -> SemanticAnalyzer.Analyze -> CSharpEmitter.Emit
/// </summary>
public class EndToEndTests
{
    private static readonly string ExamplesDir = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "examples"));

    private static readonly string StdlibDir = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "stdlib"));

    private static string LoadExample(string name) =>
        File.ReadAllText(Path.Combine(ExamplesDir, name));

    private static string LoadStdlib(string name) =>
        File.ReadAllText(Path.Combine(StdlibDir, name));

    // =========================================================================
    // Lexer -> Parser round-trip for each .trulic file
    // =========================================================================

    [Theory]
    [InlineData("Shared.trulic")]
    [InlineData("Core.trulic")]
    [InlineData("EventsAndProjections.trulic")]
    [InlineData("AdvancedPatterns.trulic")]
    [InlineData("Governance.trulic")]
    public void LexerParserRoundTrip_ExampleFiles(string fileName)
    {
        var source = LoadExample(fileName);
        var tokens = Lexer.Tokenize(source);
        Assert.NotEmpty(tokens);
        Assert.Equal(TokenKind.Eof, tokens[^1].Kind);

        var module = TrulicParser.Parse(source);
        Assert.NotNull(module);
        Assert.NotEmpty(module.Name);
    }

    [Theory]
    [InlineData("Security.trulic")]
    [InlineData("Encoding.trulic")]
    public void LexerParserRoundTrip_StdlibFiles(string fileName)
    {
        var source = LoadStdlib(fileName);
        var tokens = Lexer.Tokenize(source);
        Assert.NotEmpty(tokens);
        Assert.Equal(TokenKind.Eof, tokens[^1].Kind);

        var module = TrulicParser.Parse(source);
        Assert.NotNull(module);
        Assert.NotEmpty(module.Name);
    }

    // =========================================================================
    // Full pipeline for each file
    // =========================================================================

    [Theory]
    [InlineData("Shared.trulic")]
    [InlineData("Core.trulic")]
    [InlineData("EventsAndProjections.trulic")]
    [InlineData("AdvancedPatterns.trulic")]
    [InlineData("Governance.trulic")]
    public void FullPipeline_ExampleFiles_ProducesOutput(string fileName)
    {
        var source = LoadExample(fileName);
        var module = TrulicParser.Parse(source);
        Assert.NotNull(module);

        var analyzer = new SemanticAnalyzer();
        var result = analyzer.Analyze([module]);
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

    [Theory]
    [InlineData("Security.trulic")]
    [InlineData("Encoding.trulic")]
    public void FullPipeline_StdlibFiles_ProducesOutput(string fileName)
    {
        var source = LoadStdlib(fileName);
        var module = TrulicParser.Parse(source);
        Assert.NotNull(module);

        var analyzer = new SemanticAnalyzer();
        var result = analyzer.Analyze([module]);
        var errors = result.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);

        var outputs = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(outputs);
    }

    // =========================================================================
    // Shared.trulic: module name, type alias count, specific names
    // =========================================================================

    [Fact]
    public void Shared_ModuleName()
    {
        var module = TrulicParser.Parse(LoadExample("Shared.trulic"));
        Assert.Equal("Examples.Shared", module.Name);
    }

    [Fact]
    public void Shared_TypeAliasCount()
    {
        var module = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var typeAliases = module.Declarations.OfType<TypeAliasDecl>().ToList();
        Assert.Equal(6, typeAliases.Count);
    }

    [Fact]
    public void Shared_TypeAliasNames()
    {
        var module = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var names = module.Declarations.OfType<TypeAliasDecl>()
            .Select(t => t.Name)
            .ToList();
        Assert.Contains("Money", names);
        Assert.Contains("Quantity", names);
        Assert.Contains("Sku", names);
        Assert.Contains("Email", names);
        Assert.Contains("ZipCode", names);
        Assert.Contains("Rate", names);
    }

    // =========================================================================
    // Core.trulic: traits, shapes, transitions, functions, verify, decision tables
    // =========================================================================

    [Fact]
    public void Core_TraitsParsed()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var traits = module.Declarations.OfType<TraitDecl>().ToList();
        Assert.NotEmpty(traits);
        Assert.Contains(traits, t => t.Name == "Billable");
    }

    [Fact]
    public void Core_ShapesWithTransitions()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var shapes = module.Declarations.OfType<ShapeDecl>().ToList();
        Assert.NotEmpty(shapes);

        var order = shapes.Single(s => s.Name == "Order");
        Assert.NotNull(order.Transitions);
        Assert.NotEmpty(order.Transitions.Entries);
        var transitionNames = order.Transitions.Entries.Select(e => e.Name).ToList();
        Assert.Contains("Confirm", transitionNames);
        Assert.Contains("Pay", transitionNames);
        Assert.Contains("Ship", transitionNames);
        Assert.Contains("Cancel", transitionNames);
    }

    [Fact]
    public void Core_FunctionDeclarations()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        Assert.NotEmpty(functions);
        var names = functions.Select(f => f.Name).ToList();
        Assert.Contains("AddItem", names);
        Assert.Contains("MarkPriority", names);
        Assert.Contains("ApplyDiscount", names);
        Assert.Contains("ShippingFee", names);
    }

    [Fact]
    public void Core_VerifyBlocks()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        var functionsWithVerify = functions.Where(f => f.VerifyBlocks.Count > 0).ToList();
        Assert.NotEmpty(functionsWithVerify);
        Assert.All(functionsWithVerify, f =>
        {
            Assert.All(f.VerifyBlocks, vb =>
            {
                Assert.NotEmpty(vb.Assertions);
            });
        });
    }

    [Fact]
    public void Core_DecisionTable()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var shippingFee = module.Declarations.OfType<FunctionDecl>()
            .Single(f => f.Name == "ShippingFee");
        Assert.NotNull(shippingFee.Body);
        Assert.Equal(4, shippingFee.VerifyBlocks[0].Assertions.Count);
    }

    // =========================================================================
    // EventsAndProjections.trulic: event unions, emits, projections
    // =========================================================================

    [Fact]
    public void EventsAndProjections_EventUnions()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var unions = module.Declarations.OfType<UnionDecl>().ToList();
        Assert.Contains(unions, u => u.Name == "OrderEvent");
        var orderEvent = unions.Single(u => u.Name == "OrderEvent");
        var variantNames = orderEvent.Variants.Select(v => v.Name).ToList();
        Assert.Contains("OrderSubmitted", variantNames);
        Assert.Contains("PaymentCaptured", variantNames);
        Assert.Contains("InventoryReserved", variantNames);
    }

    [Fact]
    public void EventsAndProjections_ContextualFunctionWithEmits()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        var submit = functions.Single(f => f.Name == "SubmitOrder");
        Assert.Equal(FunctionKind.Contextual, submit.Kind);
        Assert.NotNull(submit.Emits);
    }

    [Fact]
    public void EventsAndProjections_Projections()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var projections = module.Declarations.OfType<ProjectionDecl>().ToList();
        Assert.NotEmpty(projections);
        var dashboard = projections.Single(p => p.Name == "CustomerDashboard");
        Assert.NotEmpty(dashboard.Handlers);
        var handlerNames = dashboard.Handlers.Select(h => h.EventVariantName).ToList();
        Assert.Contains("OrderSubmitted", handlerNames);
        Assert.Contains("PaymentCaptured", handlerNames);
        Assert.Contains("InventoryReserved", handlerNames);
    }

    // =========================================================================
    // AdvancedPatterns.trulic: generic shapes, contextual capabilities
    // =========================================================================

    [Fact]
    public void AdvancedPatterns_GenericShapes()
    {
        var module = TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic"));
        var shapes = module.Declarations.OfType<ShapeDecl>().ToList();
        var page = shapes.Single(s => s.Name == "Page");
        Assert.NotEmpty(page.TypeParams);
        Assert.Contains("T", page.TypeParams);
    }

    [Fact]
    public void AdvancedPatterns_ContextualFunctionsWithCapabilities()
    {
        var module = TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic"));
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        var auditStamp = functions.Single(f => f.Name == "CreateAuditStamp");
        Assert.Equal(FunctionKind.Contextual, auditStamp.Kind);
        Assert.Contains("Moment", auditStamp.Capabilities);
        Assert.Contains("CauseId", auditStamp.Capabilities);
    }

    // =========================================================================
    // Governance.trulic: tag declarations, tag applications
    // =========================================================================

    [Fact]
    public void Governance_TagDeclarations()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var tags = module.Declarations.OfType<TagDecl>().ToList();
        Assert.NotEmpty(tags);
        var names = tags.Select(t => t.Name).ToList();
        Assert.Contains("PII", names);
        Assert.Contains("Secret", names);
        Assert.Contains("Public", names);
        Assert.Contains("DataOwner", names);
    }

    [Fact]
    public void Governance_TagApplicationsOnShapes()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var shapes = module.Declarations.OfType<ShapeDecl>().ToList();
        var user = shapes.Single(s => s.Name == "User");

        // User shape has @DataOwner tag
        Assert.NotEmpty(user.Tags);
        Assert.Contains(user.Tags, t => t.Name == "DataOwner");

        // Fields have @PII and @Secret tags
        var emailField = user.Fields.Single(f => f.Name == "Email");
        Assert.Contains(emailField.Tags, t => t.Name == "PII");
        var passwordField = user.Fields.Single(f => f.Name == "PasswordHash");
        Assert.Contains(passwordField.Tags, t => t.Name == "Secret");
    }

    // =========================================================================
    // Cross-module imports
    // =========================================================================

    [Fact]
    public void CrossModuleImports_SharedAndCore()
    {
        var shared = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var core = TrulicParser.Parse(LoadExample("Core.trulic"));

        var analyzer = new SemanticAnalyzer();
        var result = analyzer.Analyze([shared, core]);
        var errors = result.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);
    }

    [Fact]
    public void CrossModuleImports_SharedAndEventsAndProjections()
    {
        var shared = TrulicParser.Parse(LoadExample("Shared.trulic"));
        var events = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));

        var analyzer = new SemanticAnalyzer();
        var result = analyzer.Analyze([shared, events]);
        var errors = result.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);
    }

    [Fact]
    public void CrossModuleImports_AllExampleFiles()
    {
        var modules = new[]
        {
            TrulicParser.Parse(LoadExample("Shared.trulic")),
            TrulicParser.Parse(LoadExample("Core.trulic")),
            TrulicParser.Parse(LoadExample("EventsAndProjections.trulic")),
            TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic")),
            TrulicParser.Parse(LoadExample("Governance.trulic")),
        };

        var analyzer = new SemanticAnalyzer();
        var result = analyzer.Analyze(modules);
        var errors = result.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);
    }

    // =========================================================================
    // Code generation output validation
    // =========================================================================

    [Fact]
    public void CodeGen_Core_ContainsExpectedClassNames()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var outputs = CSharpEmitter.Emit(module).ToList();
        var allSource = string.Join("\n", outputs.Select(o => o.SourceText));

        Assert.Contains("class Order", allSource);
        Assert.Contains("class LineItem", allSource);
        Assert.Contains("class Flags", allSource);
        Assert.Contains("interface IBillable", allSource);
        Assert.Contains("CoreFunctions", allSource);
    }

    [Fact]
    public void CodeGen_Core_ContainsExpectedMethodNames()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var outputs = CSharpEmitter.Emit(module).ToList();
        var allSource = string.Join("\n", outputs.Select(o => o.SourceText));

        Assert.Contains("AddItem", allSource);
        Assert.Contains("MarkPriority", allSource);
        Assert.Contains("ApplyDiscount", allSource);
        Assert.Contains("ShippingFee", allSource);
    }

    [Fact]
    public void CodeGen_Governance_ContainsTagAttributes()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var outputs = CSharpEmitter.Emit(module).ToList();
        var hintNames = outputs.Select(o => o.HintName).ToList();

        Assert.Contains("PIIAttribute.g.cs", hintNames);
        Assert.Contains("SecretAttribute.g.cs", hintNames);
        Assert.Contains("PublicAttribute.g.cs", hintNames);
        Assert.Contains("DataOwnerAttribute.g.cs", hintNames);
    }

    [Fact]
    public void CodeGen_EventsAndProjections_ContainsProjection()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var outputs = CSharpEmitter.Emit(module).ToList();
        var allSource = string.Join("\n", outputs.Select(o => o.SourceText));

        Assert.Contains("CustomerDashboard", allSource);
        Assert.Contains("OrderEvent", allSource);
    }

    // =========================================================================
    // Test generation output validation
    // =========================================================================

    [Fact]
    public void TestGen_Core_ContainsTestClasses()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var outputs = XUnitTestEmitter.Emit(module).ToList();
        Assert.NotEmpty(outputs);

        var allSource = string.Join("\n", outputs.Select(o => o.SourceText));
        Assert.Contains("AddItemTests", allSource);
        Assert.Contains("[Fact]", allSource);
    }

    [Fact]
    public void TestGen_Core_HintNamesFollowConvention()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var outputs = XUnitTestEmitter.Emit(module).ToList();
        Assert.All(outputs, o =>
        {
            Assert.EndsWith("Tests.g.cs", o.HintName);
            Assert.StartsWith("Examples_Core.", o.HintName);
        });
    }

    [Fact]
    public void TestGen_EventsAndProjections_ContainsTestClasses()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var outputs = XUnitTestEmitter.Emit(module).ToList();
        Assert.NotEmpty(outputs);

        var allSource = string.Join("\n", outputs.Select(o => o.SourceText));
        Assert.Contains("SubmitOrderTests", allSource);
    }

    // =========================================================================
    // Empty module and minimal modules
    // =========================================================================

    [Fact]
    public void EmptyModule_ParsesSuccessfully()
    {
        var source = "module Test.Empty";
        var module = TrulicParser.Parse(source);
        Assert.Equal("Test.Empty", module.Name);
        Assert.Empty(module.Declarations);
        Assert.Empty(module.Imports);
    }

    [Fact]
    public void ModuleWithOnlyTypes_ParsesSuccessfully()
    {
        var source = """
            module Test.TypesOnly

            type Age: Integer
              check value >= 0 rejects InvalidAge("Age cannot be negative")

            type Name: String
              check value.length > 0 rejects InvalidName("Name cannot be empty")
            """;
        var module = TrulicParser.Parse(source);
        Assert.Equal("Test.TypesOnly", module.Name);
        var types = module.Declarations.OfType<TypeAliasDecl>().ToList();
        Assert.Equal(2, types.Count);
        Assert.Contains(types, t => t.Name == "Age");
        Assert.Contains(types, t => t.Name == "Name");
    }

    [Fact]
    public void ModuleWithOnlyFunctions_ParsesSuccessfully()
    {
        var source = """
            module Test.FunctionsOnly

            pure Add(a: Integer, b: Integer): Integer {
              return a + b
            }

            pure Multiply(a: Integer, b: Integer): Integer {
              return a * b
            }
            """;
        var module = TrulicParser.Parse(source);
        Assert.Equal("Test.FunctionsOnly", module.Name);
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        Assert.Equal(2, functions.Count);
        Assert.All(functions, f => Assert.Equal(FunctionKind.Pure, f.Kind));
    }

    // =========================================================================
    // Error diagnostics with broken input
    // =========================================================================

    [Fact]
    public void BrokenInput_ProducesDiagnostics()
    {
        var source = "module Test.Broken\nshape { }";
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.True(module is null || diagnostics.Count > 0,
            "Broken input should either fail to parse or produce diagnostics");
    }

    [Fact]
    public void InvalidSyntax_MissingModuleName()
    {
        var source = "shape Foo { Id: Integer }";
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.True(module is null || diagnostics.Count > 0);
    }

    [Fact]
    public void StdlibFiles_FullPipelineWithCodeGen()
    {
        foreach (var fileName in new[] { "Security.trulic", "Encoding.trulic" })
        {
            var source = LoadStdlib(fileName);
            var module = TrulicParser.Parse(source);

            var analyzer = new SemanticAnalyzer();
            var result = analyzer.Analyze([module]);
            var errors = result.Diagnostics
                .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
                .ToList();
            Assert.Empty(errors);

            var outputs = CSharpEmitter.Emit(module).ToList();
            Assert.NotEmpty(outputs);
            Assert.All(outputs, o => Assert.False(string.IsNullOrWhiteSpace(o.SourceText)));
        }
    }
}
