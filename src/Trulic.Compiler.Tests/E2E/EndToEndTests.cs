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
/// These tests use real .trulic files from the examples/ and stdlib/ directories.
/// Each test exercises the ENTIRE pipeline — no mocking, no shortcuts.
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
    // Full pipeline: parse + analyze + emit for every .trulic file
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
    // Core.trulic: verify traits, shapes, transitions, functions
    // =========================================================================

    [Fact]
    public void Core_HasBillableTrait()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var traits = module.Declarations.OfType<TraitDecl>().ToList();
        Assert.Contains(traits, t => t.Name == "Billable");
    }

    [Fact]
    public void Core_OrderShapeWithFourTransitions()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var order = module.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "Order");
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
        Assert.Contains("MarkPriority", names);
        Assert.Contains("ApplyDiscount", names);
        Assert.Contains("ShippingFee", names);
    }

    [Fact]
    public void Core_FunctionsHaveVerifyBlocks()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var withVerify = module.Declarations.OfType<FunctionDecl>()
            .Where(f => f.VerifyBlocks.Count > 0).ToList();
        Assert.NotEmpty(withVerify);
        Assert.All(withVerify, f =>
            Assert.All(f.VerifyBlocks, vb => Assert.NotEmpty(vb.Assertions)));
    }

    // =========================================================================
    // EventsAndProjections.trulic: events, emits, projections
    // =========================================================================

    [Fact]
    public void Events_OrderEventUnionWithThreeVariants()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var evt = module.Declarations.OfType<UnionDecl>().Single(u => u.Name == "OrderEvent");
        Assert.Equal(3, evt.Variants.Count);
    }

    [Fact]
    public void Events_SubmitOrderIsContextualWithEmits()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var submit = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "SubmitOrder");
        Assert.Equal(FunctionKind.Contextual, submit.Kind);
        Assert.NotNull(submit.Emits);
    }

    [Fact]
    public void Events_CustomerDashboardProjectionWithThreeHandlers()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var proj = module.Declarations.OfType<ProjectionDecl>().Single(p => p.Name == "CustomerDashboard");
        Assert.Equal(3, proj.Handlers.Count);
    }

    // =========================================================================
    // AdvancedPatterns.trulic: generics, contextual capabilities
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
        Assert.Contains("Moment", fn.Capabilities);
        Assert.Contains("CauseId", fn.Capabilities);
    }

    // =========================================================================
    // Governance.trulic: tags, tag applications
    // =========================================================================

    [Fact]
    public void Governance_FourTagDeclarations()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var tags = module.Declarations.OfType<TagDecl>().Select(t => t.Name).ToList();
        Assert.Equal(4, tags.Count);
        Assert.Contains("PII", tags);
        Assert.Contains("Secret", tags);
        Assert.Contains("Public", tags);
        Assert.Contains("DataOwner", tags);
    }

    [Fact]
    public void Governance_UserShapeWithTaggedFields()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var user = module.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "User");
        Assert.Contains(user.Tags, t => t.Name == "DataOwner");
        Assert.Contains(user.Fields.Single(f => f.Name == "Email").Tags, t => t.Name == "PII");
        Assert.Contains(user.Fields.Single(f => f.Name == "PasswordHash").Tags, t => t.Name == "Secret");
    }

    // =========================================================================
    // Cross-module: analyze multiple modules together
    // =========================================================================

    [Fact]
    public void CrossModule_SharedAndCore_NoErrors()
    {
        var modules = new[]
        {
            TrulicParser.Parse(LoadExample("Shared.trulic")),
            TrulicParser.Parse(LoadExample("Core.trulic")),
        };
        var result = new SemanticAnalyzer().Analyze(modules);
        Assert.Empty(result.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error));
    }

    [Fact]
    public void CrossModule_AllFiveExampleFiles_NoErrors()
    {
        var modules = new[] { "Shared", "Core", "EventsAndProjections", "AdvancedPatterns", "Governance" }
            .Select(n => TrulicParser.Parse(LoadExample($"{n}.trulic")))
            .ToArray();
        var result = new SemanticAnalyzer().Analyze(modules);
        Assert.Empty(result.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error));
    }

    // =========================================================================
    // Code gen output: verify generated C# has expected names
    // =========================================================================

    [Fact]
    public void CodeGen_Core_ContainsExpectedTypes()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));
        Assert.Contains("class Order", code);
        Assert.Contains("interface IBillable", code);
        Assert.Contains("AddItem", code);
        Assert.Contains("ShippingFee", code);
    }

    [Fact]
    public void CodeGen_Governance_EmitsTagAttributes()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var hintNames = CSharpEmitter.Emit(module).Select(o => o.HintName).ToList();
        Assert.Contains("PIIAttribute.g.cs", hintNames);
        Assert.Contains("SecretAttribute.g.cs", hintNames);
    }

    // =========================================================================
    // Test gen output: verify generated xUnit tests
    // =========================================================================

    [Fact]
    public void TestGen_Core_GeneratesTestClasses()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var outputs = XUnitTestEmitter.Emit(module).ToList();
        Assert.NotEmpty(outputs);
        var code = string.Join("\n", outputs.Select(o => o.SourceText));
        Assert.Contains("[Fact]", code);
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

        var result = new SemanticAnalyzer().Analyze([module]);
        Assert.Empty(result.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error));
    }

    [Fact]
    public void BrokenInput_ProducesDiagnostics()
    {
        var (module, diagnostics) = TrulicParser.TryParse("module Test.Broken\nshape { }");
        Assert.True(module is null || diagnostics.Count > 0);
    }
}
