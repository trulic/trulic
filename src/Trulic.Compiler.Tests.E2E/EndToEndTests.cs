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

    [Fact(Skip = "Requires v0.2: bodiless functions, advanced verify/transition syntax")]
    public void FullPipeline_Core_ProducesOutput()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

    [Fact(Skip = "Requires v0.2: contextual function with emits and event verification")]
    public void FullPipeline_EventsAndProjections_ProducesOutput()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

    [Fact(Skip = "Requires v0.2: generic shapes with contextual capabilities")]
    public void FullPipeline_AdvancedPatterns_ProducesOutput()
    {
        var module = TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic"));
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

    [Fact(Skip = "Requires v0.2: tag declassification and data flow syntax")]
    public void FullPipeline_Governance_ProducesOutput()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

    [Fact(Skip = "Requires v0.2: bodiless function declarations (stdlib intrinsics)")]
    public void FullPipeline_Security_ProducesOutput()
    {
        var module = TrulicParser.Parse(LoadStdlib("Security.trulic"));
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
    }

    [Fact(Skip = "Requires v0.2: bodiless function declarations (stdlib intrinsics)")]
    public void FullPipeline_Encoding_ProducesOutput()
    {
        var module = TrulicParser.Parse(LoadStdlib("Encoding.trulic"));
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotEmpty(CSharpEmitter.Emit(module).ToList());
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

    [Fact(Skip = "Requires v0.2: advanced verify/transition syntax in Core.trulic")]
    public void Core_HasBillableTrait()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        Assert.Contains(module.Declarations.OfType<TraitDecl>(), t => t.Name == "Billable");
    }

    [Fact(Skip = "Requires v0.2: advanced verify/transition syntax in Core.trulic")]
    public void Core_OrderShapeWithFourTransitions()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var order = module.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "Order");
        Assert.NotNull(order.Transitions);
        Assert.Equal(
            new[] { "Confirm", "Pay", "Ship", "Cancel" },
            order.Transitions.Entries.Select(e => e.Name).ToArray());
    }

    [Fact(Skip = "Requires v0.2: advanced verify/transition syntax in Core.trulic")]
    public void Core_FourPureFunctions()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var names = module.Declarations.OfType<FunctionDecl>().Select(f => f.Name).ToList();
        Assert.Contains("AddItem", names);
        Assert.Contains("ShippingFee", names);
    }

    [Fact(Skip = "Requires v0.2: advanced verify/transition syntax in Core.trulic")]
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

    [Fact(Skip = "Requires v0.2: contextual emits syntax")]
    public void Events_OrderEventUnionWithThreeVariants()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var evt = module.Declarations.OfType<UnionDecl>().Single(u => u.Name == "OrderEvent");
        Assert.Equal(3, evt.Variants.Count);
    }

    [Fact(Skip = "Requires v0.2: contextual emits syntax")]
    public void Events_SubmitOrderIsContextualWithEmits()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var submit = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "SubmitOrder");
        Assert.Equal(FunctionKind.Contextual, submit.Kind);
        Assert.NotNull(submit.Emits);
    }

    [Fact(Skip = "Requires v0.2: contextual emits syntax")]
    public void Events_CustomerDashboardProjectionWithThreeHandlers()
    {
        var module = TrulicParser.Parse(LoadExample("EventsAndProjections.trulic"));
        var proj = module.Declarations.OfType<ProjectionDecl>().Single(p => p.Name == "CustomerDashboard");
        Assert.Equal(3, proj.Handlers.Count);
    }

    // =========================================================================
    // AdvancedPatterns.trulic (skipped)
    // =========================================================================

    [Fact(Skip = "Requires v0.2: generic shapes with contextual capabilities")]
    public void Advanced_GenericPageShape()
    {
        var module = TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic"));
        var page = module.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "Page");
        Assert.Contains("T", page.TypeParams);
    }

    [Fact(Skip = "Requires v0.2: generic shapes with contextual capabilities")]
    public void Advanced_CreateAuditStampWithTwoCapabilities()
    {
        var module = TrulicParser.Parse(LoadExample("AdvancedPatterns.trulic"));
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "CreateAuditStamp");
        Assert.Equal(FunctionKind.Contextual, fn.Kind);
    }

    // =========================================================================
    // Governance.trulic (skipped)
    // =========================================================================

    [Fact(Skip = "Requires v0.2: tag declassification syntax")]
    public void Governance_FourTagDeclarations()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var tags = module.Declarations.OfType<TagDecl>().Select(t => t.Name).ToList();
        Assert.Equal(4, tags.Count);
    }

    [Fact(Skip = "Requires v0.2: tag declassification syntax")]
    public void Governance_UserShapeWithTaggedFields()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var user = module.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "User");
        Assert.Contains(user.Tags, t => t.Name == "DataOwner");
    }

    // =========================================================================
    // Cross-module (skipped — depends on parsing all files)
    // =========================================================================

    [Fact(Skip = "Requires v0.2: depends on Core.trulic parsing")]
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

    [Fact(Skip = "Requires v0.2: depends on all example files parsing")]
    public void CrossModule_AllFiveExampleFiles_NoErrors()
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

    [Fact(Skip = "Requires v0.2: depends on Core.trulic parsing")]
    public void CodeGen_Core_ContainsExpectedTypes()
    {
        var module = TrulicParser.Parse(LoadExample("Core.trulic"));
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));
        Assert.Contains("class Order", code);
    }

    [Fact(Skip = "Requires v0.2: depends on Governance.trulic parsing")]
    public void CodeGen_Governance_EmitsTagAttributes()
    {
        var module = TrulicParser.Parse(LoadExample("Governance.trulic"));
        var hintNames = CSharpEmitter.Emit(module).Select(o => o.HintName).ToList();
        Assert.Contains("PIIAttribute.g.cs", hintNames);
    }

    [Fact(Skip = "Requires v0.2: depends on Core.trulic parsing")]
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
}
