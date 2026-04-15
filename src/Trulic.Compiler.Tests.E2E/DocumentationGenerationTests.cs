using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// End-to-end coverage for the living documentation pipeline:
/// source -> Lexer -> Parser -> SemanticAnalyzer -> DocumentationJsonEmitter / DocumentationMarkdownEmitter.
///
/// These tests specifically close the "parsed but silently dropped" class of bugs
/// tracked in #159 (field-level docs), #160 (union variant docs), and #161 (traits).
/// </summary>
public class DocumentationGenerationTests
{
    private static readonly string ExamplesDir =
        Path.Combine(AppContext.BaseDirectory, "examples");

    private static readonly string StdlibDir =
        Path.Combine(AppContext.BaseDirectory, "stdlib");

    private static ModuleDecl Load(string dir, string name) =>
        TrulicParser.Parse(File.ReadAllText(Path.Combine(dir, name)));

    private static IEnumerable<ModuleDecl> LoadAll(string dir) =>
        Directory.EnumerateFiles(dir, "*.trulic", SearchOption.AllDirectories)
            // Ordinal sort: filesystem order is platform-dependent, and downstream
            // artifacts (JSON, Markdown) depend on module ordering.
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => TrulicParser.Parse(File.ReadAllText(path)));

    // =========================================================================
    // Full pipeline: JSON and Markdown over every example and stdlib file
    // =========================================================================

    [Fact]
    public void AllExamples_EmitJson_WithoutAnalysisErrors()
    {
        var modules = LoadAll(ExamplesDir).ToList();
        var result = SemanticAnalyzer.Analyze(modules);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        var json = DocumentationJsonEmitter.Emit(modules, result);
        Assert.False(string.IsNullOrWhiteSpace(json));

        // Validate it parses as JSON and has the expected top-level shape.
        var doc = JsonDocument.Parse(json);
        Assert.Equal("0.4", doc.RootElement.GetProperty("version").GetString());
        Assert.True(doc.RootElement.GetProperty("modules").GetArrayLength() > 0);
    }

    [Fact]
    public void AllStdlib_EmitJson_WithoutAnalysisErrors()
    {
        var modules = LoadAll(StdlibDir).ToList();
        var result = SemanticAnalyzer.Analyze(modules);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        var json = DocumentationJsonEmitter.Emit(modules, result);
        var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("modules").GetArrayLength() > 0);
    }

    [Fact]
    public void AllExamples_EmitMarkdown_NonEmpty()
    {
        var modules = LoadAll(ExamplesDir).ToList();
        var result = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        foreach (var module in modules)
        {
            var md = DocumentationMarkdownEmitter.Emit(module);
            Assert.False(string.IsNullOrWhiteSpace(md));
            Assert.Contains($"# Module: {module.Name}", md);
        }
    }

    // =========================================================================
    // Regression tests for #159/#160/#161
    // =========================================================================

    [Fact]
    public void Core_BillableTrait_SurfacesInJson()
    {
        var module = Load(ExamplesDir, "Core.trulic");
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocumentationJsonEmitter.Emit([module], result);

        var doc = JsonDocument.Parse(json);
        var traits = doc.RootElement.GetProperty("modules")[0].GetProperty("traits");

        Assert.Equal(1, traits.GetArrayLength());
        var billable = traits[0];
        Assert.Equal("Billable", billable.GetProperty("name").GetString());

        // The `///` doc comment on Billable in examples/Core.trulic must round-trip.
        Assert.True(billable.TryGetProperty("docs", out var docs), "Billable trait should carry its doc comment into the JSON artifact");
        Assert.Contains("monetary total", docs.GetString());
    }

    [Fact]
    public void Core_OrderEntity_DeclaresBillableTraitRef()
    {
        var modules = new[] { Load(ExamplesDir, "Shared.trulic"), Load(ExamplesDir, "Core.trulic") };
        var result = SemanticAnalyzer.Analyze(modules);
        var json = DocumentationJsonEmitter.Emit(modules, result);

        var doc = JsonDocument.Parse(json);
        var coreModule = doc.RootElement.GetProperty("modules").EnumerateArray()
            .First(m => m.GetProperty("name").GetString() == "Examples.Core");
        var order = coreModule.GetProperty("entities").EnumerateArray()
            .First(e => e.GetProperty("name").GetString() == "Order");

        Assert.True(order.TryGetProperty("traits", out var traits));
        Assert.Contains(traits.EnumerateArray(), t => t.GetString() == "Billable");
    }

    [Fact]
    public void FieldLevelDocs_SurviveJsonRoundTrip()
    {
        const string source = """
            module Test.FieldE2E

            shape Order {
              /// Globally unique identifier
              Id: Uuid
              /// Customer-facing email
              Email: String
            }
            """;

        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocumentationJsonEmitter.Emit([module], result);

        var doc = JsonDocument.Parse(json);
        var fields = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("fields");

        Assert.Equal("Globally unique identifier", fields[0].GetProperty("docs").GetString());
        Assert.Equal("Customer-facing email", fields[1].GetProperty("docs").GetString());
    }

    [Fact]
    public void UnionVariantDocs_SurviveJsonRoundTrip()
    {
        const string source = """
            module Test.VariantE2E

            union OrderStatus {
              /// Customer is still editing
              Draft
              /// Order has been confirmed
              Confirmed
            }
            """;

        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocumentationJsonEmitter.Emit([module], result);

        var doc = JsonDocument.Parse(json);
        var variants = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("unions")[0].GetProperty("variants");

        Assert.Equal("Customer is still editing", variants[0].GetProperty("docs").GetString());
        Assert.Equal("Order has been confirmed", variants[1].GetProperty("docs").GetString());
    }

    [Fact]
    public void MarkdownOutput_Matches_AllExpectedSections()
    {
        const string source = """
            module Test.AllSections

            rationale {
              End-to-end coverage of every documented section.
            }

            tag Internal propagates

            /// Anything priceable.
            trait Billable {
              Total: Decimal
            }

            /// Possible states.
            union Status {
              /// Starting state
              Draft
              Final
            }

            error SampleError {
              /// Bad input
              Invalid(Reason: String)
            }

            /// A line item in the cart.
            shape LineItem {
              /// SKU
              Sku: String
              Qty: Integer
            }

            /// Compute final price.
            pure FinalPrice(qty: Integer, unit: Integer): Integer
              verify "double-check" { (2, 10) == 20 }
            {
              return qty * unit;
            }
            """;
        var module = TrulicParser.Parse(source);
        var md = DocumentationMarkdownEmitter.Emit(module);

        Assert.Contains("## Rationale", md);
        Assert.Contains("## Tags", md);
        Assert.Contains("## Traits", md);
        Assert.Contains("## Unions", md);
        Assert.Contains("## Errors", md);
        Assert.Contains("## Shapes", md);
        Assert.Contains("## Functions", md);

        // Every visible doc string must show up somewhere.
        Assert.Contains("Anything priceable.", md);
        Assert.Contains("Possible states.", md);
        Assert.Contains("A line item in the cart.", md);
        Assert.Contains("Compute final price.", md);
        Assert.Contains("Starting state", md);
        Assert.Contains("SKU", md);
        Assert.Contains("Bad input", md);
        Assert.Contains("double-check", md);
    }
}
