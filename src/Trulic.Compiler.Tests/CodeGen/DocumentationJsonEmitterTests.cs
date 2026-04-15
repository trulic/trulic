using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class DocumentationJsonEmitterTests
{
    private static string EmitJson(string source)
    {
        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        return DocumentationJsonEmitter.Emit([module], result);
    }

    private static string EmitJson(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var result = SemanticAnalyzer.Analyze(modules);
        return DocumentationJsonEmitter.Emit(modules, result);
    }

    private static JsonDocument ParseJson(string json) =>
        JsonDocument.Parse(json);

    // =========================================================================
    // Basic structure
    // =========================================================================

    [Fact]
    public void EmptyModule_ProducesMinimalJson()
    {
        var json = EmitJson("module Test.Empty");
        var doc = ParseJson(json);
        Assert.Equal("0.4", doc.RootElement.GetProperty("version").GetString());
        Assert.True(doc.RootElement.TryGetProperty("modules", out var modules));
        Assert.Equal(1, modules.GetArrayLength());
        Assert.Equal("Test.Empty", modules[0].GetProperty("name").GetString());
    }

    [Fact]
    public void Module_WithRationale_IncludesRationale()
    {
        var json = EmitJson("""
            module Test.Rationale

            rationale {
              This module demonstrates rationale blocks.
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        Assert.True(module.TryGetProperty("rationale", out var rationale));
        Assert.Contains("demonstrates rationale", rationale.GetString());
    }

    // =========================================================================
    // Types and shapes
    // =========================================================================

    [Fact]
    public void Shape_WithFields_IncludesFieldTypes()
    {
        var json = EmitJson("""
            module Test.Shapes

            shape Product {
              Name: String
              Price: Decimal
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shapes = module.GetProperty("shapes");
        Assert.Equal(1, shapes.GetArrayLength());
        var product = shapes[0];
        Assert.Equal("Product", product.GetProperty("name").GetString());
        Assert.Equal(2, product.GetProperty("fields").GetArrayLength());
    }

    [Fact]
    public void Shape_WithTags_IncludesGovernanceMetadata()
    {
        var json = EmitJson("""
            module Test.Tags

            tag PII propagates

            shape User {
              @PII
              Email: String
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shapes = module.GetProperty("shapes");
        var user = shapes[0];
        var fields = user.GetProperty("fields");
        var emailField = fields[0];
        Assert.True(emailField.TryGetProperty("tags", out var tags));
        Assert.True(tags.GetArrayLength() > 0);
    }

    // =========================================================================
    // Functions and verification
    // =========================================================================

    [Fact]
    public void Function_WithVerify_IncludesVerifications()
    {
        var json = EmitJson("""
            module Test.Verify

            pure Double(n: Integer): Integer
              verify "Doubles value" {
                (2) == 4
              }
            {
              return n + n;
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var functions = module.GetProperty("functions");
        Assert.Equal(1, functions.GetArrayLength());
        var func = functions[0];
        Assert.Equal("Double", func.GetProperty("name").GetString());
        Assert.True(func.TryGetProperty("verifications", out var verifications));
        Assert.True(verifications.GetArrayLength() > 0);
    }

    [Fact]
    public void Function_WithFulfills_IncludesRequirementLinks()
    {
        var json = EmitJson("""
            module Test.Fulfills

            pure Calculate(n: Integer): Integer
              fulfills("SPEC-101", "GH-42")
              verify "Basic calc" {
                (5) == 10
              }
            {
              return n + n;
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var func = module.GetProperty("functions")[0];
        Assert.True(func.TryGetProperty("fulfills", out var fulfills));
        Assert.Equal(2, fulfills.GetArrayLength());
        Assert.Equal("SPEC-101", fulfills[0].GetString());
    }

    // =========================================================================
    // Unions
    // =========================================================================

    [Fact]
    public void Union_WithVariants_IncludesAllVariants()
    {
        var json = EmitJson("""
            module Test.Unions

            union OrderStatus {
              Draft
              Active
              Shipped
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var unions = module.GetProperty("unions");
        Assert.Equal(1, unions.GetArrayLength());
        var orderStatus = unions[0];
        Assert.Equal(3, orderStatus.GetProperty("variants").GetArrayLength());
    }

    // =========================================================================
    // Transitions
    // =========================================================================

    [Fact]
    public void Transition_IncludesStateGraph()
    {
        var json = EmitJson("""
            module Test.Transitions

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shapes = module.GetProperty("shapes");
        var order = shapes[0];
        Assert.True(order.TryGetProperty("transitionGraph", out var graph));
        Assert.True(graph.TryGetProperty("transitions", out var transitions));
        Assert.True(transitions.GetArrayLength() > 0);
    }

    [Fact]
    public void ForbiddenTransition_IncludesInGraph()
    {
        var json = EmitJson("""
            module Test.Transitions

            union Status {
              Draft
              Active
              Shipped
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
                Ship() {
                  Active => Shipped
                }
                forbidden Shipped => Draft because "No revert"
              }
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var order = module.GetProperty("shapes")[0];
        var graph = order.GetProperty("transitionGraph");
        Assert.True(graph.TryGetProperty("forbidden", out var forbidden));
        Assert.True(forbidden.GetArrayLength() > 0);
    }

    // =========================================================================
    // Tags
    // =========================================================================

    [Fact]
    public void Tag_WithPropagates_IncludesPropagationFlag()
    {
        var json = EmitJson("""
            module Test.Tags

            tag PII propagates
            tag Public
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var tags = module.GetProperty("tags");
        Assert.Equal(2, tags.GetArrayLength());
        // Find the PII tag
        var pii = tags.EnumerateArray().First(t => t.GetProperty("name").GetString() == "PII");
        Assert.True(pii.GetProperty("propagates").GetBoolean());
        var pub = tags.EnumerateArray().First(t => t.GetProperty("name").GetString() == "Public");
        Assert.False(pub.GetProperty("propagates").GetBoolean());
    }

    [Fact]
    public void Tag_WithBlocks_IncludesBlockingInfo()
    {
        var json = EmitJson("""
            module Test.Tags

            tag Secret propagates blocks [Logging]
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var tag = module.GetProperty("tags")[0];
        Assert.True(tag.TryGetProperty("blocks", out var blocks));
        Assert.True(blocks.GetArrayLength() > 0);
    }

    // =========================================================================
    // Examples
    // =========================================================================

    [Fact]
    public void Example_IncludedInJson()
    {
        var json = EmitJson("""
            module Test.Examples

            shape Product {
              Name: String
              Price: Decimal

              example Standard {
                Name: "Widget"
                Price: 9.99
              }
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.True(shape.TryGetProperty("examples", out var examples));
        Assert.True(examples.GetArrayLength() > 0);
    }

    // =========================================================================
    // #159/#160/#161 — doc comment coverage and trait emission
    // =========================================================================

    [Fact]
    public void Shape_FieldDocs_ArePresent()
    {
        var json = EmitJson("""
            module Test.FieldDocs

            /// A cart line item.
            shape LineItem {
              /// Stock keeping unit
              Sku: String
              /// Ordered quantity
              Quantity: Integer
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.Equal("A cart line item.", shape.GetProperty("docs").GetString());
        var fields = shape.GetProperty("fields");
        Assert.Equal("Stock keeping unit", fields[0].GetProperty("docs").GetString());
        Assert.Equal("Ordered quantity", fields[1].GetProperty("docs").GetString());
    }

    [Fact]
    public void Union_VariantDocs_ArePresent()
    {
        var json = EmitJson("""
            module Test.VariantDocs

            /// All possible order statuses.
            union OrderStatus {
              /// Customer is still editing
              Draft
              /// Order has been confirmed
              Confirmed
            }
            """);
        var doc = ParseJson(json);
        var union = doc.RootElement.GetProperty("modules")[0].GetProperty("unions")[0];
        Assert.Equal("All possible order statuses.", union.GetProperty("docs").GetString());
        var variants = union.GetProperty("variants");
        Assert.Equal("Customer is still editing", variants[0].GetProperty("docs").GetString());
        Assert.Equal("Order has been confirmed", variants[1].GetProperty("docs").GetString());
    }

    [Fact]
    public void Traits_AreEmittedWithDocsAndFields()
    {
        var json = EmitJson("""
            module Test.Traits

            /// Anything that can be priced.
            trait Billable {
              Total: Decimal
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        Assert.True(module.TryGetProperty("traits", out var traits));
        Assert.Equal(1, traits.GetArrayLength());
        var billable = traits[0];
        Assert.Equal("Billable", billable.GetProperty("name").GetString());
        Assert.Equal("Anything that can be priced.", billable.GetProperty("docs").GetString());
        Assert.Equal(1, billable.GetProperty("fields").GetArrayLength());
    }

    [Fact]
    public void Shape_ImplementingTrait_ListsTraitRef()
    {
        var json = EmitJson("""
            module Test.TraitImpl

            trait Billable {
              Total: Decimal
            }

            shape LineItem : Billable {
              Total: Decimal
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.True(shape.TryGetProperty("traits", out var traits));
        Assert.Equal("Billable", traits[0].GetString());
    }

    [Fact]
    public void Function_Docs_ArePresent()
    {
        var json = EmitJson("""
            module Test.FuncDocs

            /// Doubles its input.
            pure Double(n: Integer): Integer
              verify "simple" { (2) == 4 }
            {
              return n + n;
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.Equal("Doubles its input.", func.GetProperty("docs").GetString());
    }

    // =========================================================================
    // #175 — generic type arguments preserved in emitted JSON
    // =========================================================================

    [Fact]
    public void Field_WithGenericType_PreservesTypeArguments()
    {
        var json = EmitJson("""
            module Test.Generics

            shape Audit {
              CreatedAt: DateTime
              UpdatedAt: Option<DateTime>
            }
            """);
        var doc = ParseJson(json);
        var fields = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0].GetProperty("fields");
        Assert.Equal("DateTime", fields[0].GetProperty("type").GetString());
        Assert.Equal("Option<DateTime>", fields[1].GetProperty("type").GetString());
    }

    [Fact]
    public void Field_WithNestedGenerics_PreservesFullShape()
    {
        var json = EmitJson("""
            module Test.NestedGenerics

            shape Index {
              Buckets: List<Map<String, Integer>>
            }
            """);
        var doc = ParseJson(json);
        var field = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("fields")[0];
        Assert.Equal("List<Map<String, Integer>>", field.GetProperty("type").GetString());
    }

    [Fact]
    public void Function_WithGenericReturnType_PreservesTypeArguments()
    {
        var json = EmitJson("""
            module Test.GenericReturn

            pure FindOne(id: Integer): Option<String>
              verify "miss" { (0) == None }
            {
              return None;
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.Equal("Option<String>", func.GetProperty("returns").GetString());
    }

    [Fact]
    public void VariantField_WithGenericType_PreservesTypeArguments()
    {
        var json = EmitJson("""
            module Test.VariantGenerics

            union Maybe {
              Present(Items: List<Integer>)
              Absent
            }
            """);
        var doc = ParseJson(json);
        var fields = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("unions")[0].GetProperty("variants")[0].GetProperty("fields");
        Assert.Equal("List<Integer>", fields[0].GetProperty("type").GetString());
    }

    // =========================================================================
    // Empty doc comments are not written as "docs": ""
    // =========================================================================

    [Fact]
    public void EmptyDocComment_DoesNotEmitDocsProperty()
    {
        // `///` followed by whitespace is parsed as a DocComment with empty/whitespace text.
        var json = EmitJson("""
            module Test.EmptyDoc

            ///
            shape Placeholder {
              Value: Integer
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.False(shape.TryGetProperty("docs", out _), "Empty doc comments must not produce an empty 'docs' string");
    }

    // =========================================================================
    // Deterministic emission for committed docs/generated/ artifacts
    // =========================================================================

    [Fact]
    public void OmitTimestamp_RemovesGeneratedAtField()
    {
        var module = TrulicParser.Parse("module Test.Stable");
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocumentationJsonEmitter.Emit([module], result, omitTimestamp: true);

        var doc = ParseJson(json);
        Assert.False(doc.RootElement.TryGetProperty("generatedAt", out _));
        Assert.Equal("0.4", doc.RootElement.GetProperty("version").GetString());
    }

    [Fact]
    public void OmitTimestamp_ProducesByteIdenticalOutput()
    {
        var module = TrulicParser.Parse("module Test.Stable");
        var result = SemanticAnalyzer.Analyze([module]);
        var first = DocumentationJsonEmitter.Emit([module], result, omitTimestamp: true);
        var second = DocumentationJsonEmitter.Emit([module], result, omitTimestamp: true);
        Assert.Equal(first, second);
    }
}
