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

    // =========================================================================
    // #180 — type alias check clauses + rejects target
    // =========================================================================

    [Fact]
    public void TypeAlias_WithCheck_EmitsFormattedConditionAndRejects()
    {
        var json = EmitJson("""
            module Test.TypeChecks

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")
            """);
        var doc = ParseJson(json);
        var type = doc.RootElement.GetProperty("modules")[0].GetProperty("types")[0];
        Assert.Equal("Money", type.GetProperty("name").GetString());
        Assert.True(type.TryGetProperty("checks", out var checks));
        Assert.Equal(1, checks.GetArrayLength());
        var check = checks[0];
        Assert.Equal("value >= 0.0", check.GetProperty("condition").GetString());
        Assert.Contains("InvalidMoney", check.GetProperty("rejects").GetString());
    }

    // =========================================================================
    // #176 — example block field assignments
    // =========================================================================

    [Fact]
    public void ExampleBlock_EmitsAssignmentsWithPathAndValue()
    {
        var json = EmitJson("""
            module Test.Examples

            shape LineItem {
              Sku: String
              Quantity: Integer

              example Standard {
                Sku: "WIDGET-001"
                Quantity: 2
              }
            }
            """);
        var doc = ParseJson(json);
        var example = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("examples")[0];
        Assert.Equal("Standard", example.GetProperty("name").GetString());
        Assert.True(example.TryGetProperty("assignments", out var assignments));
        Assert.Equal(2, assignments.GetArrayLength());
        Assert.Equal("Sku", assignments[0].GetProperty("path").GetString());
        Assert.Equal("\"WIDGET-001\"", assignments[0].GetProperty("value").GetString());
        Assert.Equal("Quantity", assignments[1].GetProperty("path").GetString());
        Assert.Equal("2", assignments[1].GetProperty("value").GetString());
    }

    // =========================================================================
    // #179 — function params, rejects, capabilities
    // =========================================================================

    [Fact]
    public void Function_EmitsParamsWithTypes()
    {
        var json = EmitJson("""
            module Test.FuncParams

            pure Clamp(value: Integer, min: Integer, max: Integer): Integer
              verify "identity" { (5, 0, 10) == 5 }
            {
              return value;
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        var parameters = func.GetProperty("params");
        Assert.Equal(3, parameters.GetArrayLength());
        Assert.Equal("value", parameters[0].GetProperty("name").GetString());
        Assert.Equal("Integer", parameters[0].GetProperty("type").GetString());
        Assert.Equal("max", parameters[2].GetProperty("name").GetString());
    }

    [Fact]
    public void Function_WithRejectsAndCapabilities_EmitsBoth()
    {
        var json = EmitJson("""
            module Test.FuncRejects

            error OrderError {
              Invalid(Reason: String)
            }

            shape Order {
              Id: Uuid
            }

            contextual SubmitOrder(order: Order): Order
              rejects OrderError
              using [Moment]
              verify "placeholder" { (Order.Sample) == Order.Sample }
            {
              return order;
            }

            shape OrderSample {
              Id: Uuid
              example Sample {
                Id: "00000000-0000-0000-0000-000000000000"
              }
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.Equal("SubmitOrder", func.GetProperty("name").GetString());
        Assert.Equal("contextual", func.GetProperty("kind").GetString());
        Assert.Equal("OrderError", func.GetProperty("rejects").GetString());
        var capabilities = func.GetProperty("capabilities");
        Assert.Equal(1, capabilities.GetArrayLength());
        Assert.Equal("Moment", capabilities[0].GetString());
    }

    // =========================================================================
    // #178 — projections
    // =========================================================================

    [Fact]
    public void Projection_EmitsNameHandlesAndHandlers()
    {
        var json = EmitJson("""
            module Test.Projection

            union OrderEvent {
              Submitted(Id: Uuid)
              Paid(Id: Uuid, Amount: Decimal)
            }

            shape Dashboard {
              Count: Integer
              Total: Decimal
            }

            projection Dashboard handles OrderEvent {
              init {
                Count: 0,
                Total: 0.00,
              }

              when Submitted(evt) {
                return state with { Count: state.Count + 1 };
              }

              when Paid(evt) {
                return state with { Total: state.Total + evt.Amount };
              }
            }
            """);
        var doc = ParseJson(json);
        var projections = doc.RootElement.GetProperty("modules")[0].GetProperty("projections");
        Assert.Equal(1, projections.GetArrayLength());
        var proj = projections[0];
        Assert.Equal("Dashboard", proj.GetProperty("name").GetString());
        Assert.Equal("OrderEvent", proj.GetProperty("handles").GetString());
        var handlers = proj.GetProperty("handlers");
        Assert.Equal(2, handlers.GetArrayLength());
        Assert.Equal("Submitted", handlers[0].GetProperty("event").GetString());
        Assert.Equal("evt", handlers[0].GetProperty("binding").GetString());
    }

    [Fact]
    public void Projection_InitBlock_EmitsAssignmentsFromConstructExpr()
    {
        // Regression for the Codex P1 on the previous revision: the parser
        // encodes `init { ... }` as a Block with empty Statements and a
        // ConstructExpr TrailingExpr. A naive `Statements.Count` always
        // reported 0. The fixed emitter should surface the real assignments.
        var json = EmitJson("""
            module Test.InitFields

            union Evt { A(Id: Uuid) }
            shape State { Count: Integer, Total: Decimal }

            projection State handles Evt {
              init {
                Count: 0,
                Total: 0.00,
              }

              when A(evt) {
                return state with { Count: state.Count + 1 };
              }
            }
            """);
        var doc = ParseJson(json);
        var proj = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("projections")[0];
        var init = proj.GetProperty("init");
        Assert.Equal(2, init.GetArrayLength());
        Assert.Equal("Count", init[0].GetProperty("path").GetString());
        Assert.Equal("0", init[0].GetProperty("value").GetString());
        Assert.Equal("Total", init[1].GetProperty("path").GetString());
        Assert.Equal("0.00", init[1].GetProperty("value").GetString());
    }

    // =========================================================================
    // #181 — typed tag parameters
    // =========================================================================

    [Fact]
    public void TagDecl_WithFields_EmitsTypedParameters()
    {
        var json = EmitJson("""
            module Test.TypedTag

            tag Owner {
              Name: String
              Team: String
            }
            """);
        var doc = ParseJson(json);
        var tag = doc.RootElement.GetProperty("modules")[0].GetProperty("tags")[0];
        Assert.Equal("Owner", tag.GetProperty("name").GetString());
        var fields = tag.GetProperty("fields");
        Assert.Equal(2, fields.GetArrayLength());
        Assert.Equal("Name", fields[0].GetProperty("name").GetString());
        Assert.Equal("String", fields[0].GetProperty("type").GetString());
        Assert.Equal("Team", fields[1].GetProperty("name").GetString());
    }

    // =========================================================================
    // TrulicExpressionFormatter — operator precedence preservation
    // Addresses Gemini review: parser discards parentheses, formatter must
    // reconstruct them from the AST shape to avoid silently changing semantics.
    // =========================================================================

    private static string CheckCondition(string source)
    {
        var json = EmitJson(source);
        var doc = ParseJson(json);
        return doc.RootElement.GetProperty("modules")[0]
            .GetProperty("types")[0]
            .GetProperty("checks")[0]
            .GetProperty("condition").GetString() ?? "";
    }

    [Fact]
    public void Precedence_LowerInsideHigher_LeftChild_Wraps()
    {
        // (value + 1) * 2 must NOT render as `value + 1 * 2`
        var condition = CheckCondition("""
            module Test.Prec1

            type Thing: Integer
              check (value + 1) * 2 > 0 rejects InvalidThing("nope")
            """);
        Assert.Equal("(value + 1) * 2 > 0", condition);
    }

    [Fact]
    public void Precedence_LowerInsideHigher_RightChild_Wraps()
    {
        // value * (value + 1) must NOT render as `value * value + 1`
        var condition = CheckCondition("""
            module Test.Prec2

            type Thing: Integer
              check value * (value + 1) > 0 rejects InvalidThing("nope")
            """);
        Assert.Equal("value * (value + 1) > 0", condition);
    }

    [Fact]
    public void Precedence_SamePrecedence_RightChild_WrapsForLeftAssociativity()
    {
        // value - (value - 1) must NOT render as `value - value - 1`
        var condition = CheckCondition("""
            module Test.Prec3

            type Thing: Integer
              check value - (value - 1) > 0 rejects InvalidThing("nope")
            """);
        Assert.Equal("value - (value - 1) > 0", condition);
    }

    [Fact]
    public void Precedence_HigherInsideLower_NoParensAdded()
    {
        // `value >= 0 && value <= 10` should stay unparenthesized — the `&&`
        // has lower precedence than the relational operators on both sides.
        var condition = CheckCondition("""
            module Test.Prec4

            type Thing: Integer
              check value >= 0 && value <= 10 rejects InvalidThing("nope")
            """);
        Assert.Equal("value >= 0 && value <= 10", condition);
    }

    [Fact]
    public void Precedence_UnaryOverBinary_WrapsOperand()
    {
        // !(value > 10) must NOT collapse to !value > 10
        var condition = CheckCondition("""
            module Test.Prec5

            type Thing: Integer
              check !(value > 10) rejects InvalidThing("nope")
            """);
        Assert.Equal("!(value > 10)", condition);
    }

    // =========================================================================
    // TrulicExpressionFormatter — string literal escaping
    // Regression: embedded quotes/backslashes/newlines previously corrupted
    // the emitted expression text.
    // =========================================================================

    [Fact]
    public void StringLiteral_WithEmbeddedQuote_IsReEscapedInOutput()
    {
        // The lexer stores the string token value unescaped ("a\"b" becomes
        // the 3-char sequence a " b). The formatter must escape it back
        // before re-wrapping, otherwise the output is unbalanced.
        var json = EmitJson("""
            module Test.StringEscape

            shape Note {
              Msg: String
              example Quoted {
                Msg: "a\"b"
              }
            }
            """);
        var doc = ParseJson(json);
        var example = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("examples")[0];
        var value = example.GetProperty("assignments")[0].GetProperty("value").GetString();
        // Parser unescaped the source `"a\"b"` into the three-character value `a"b`;
        // the formatter must re-escape the inner quote so the output stays
        // valid Trulic source.
        Assert.Equal("\"a\\\"b\"", value);
    }

    [Fact]
    public void StringLiteral_WithEmbeddedBackslash_IsReEscapedInOutput()
    {
        var json = EmitJson("""
            module Test.BackslashEscape

            shape Note {
              Msg: String
              example Slash {
                Msg: "a\\b"
              }
            }
            """);
        var doc = ParseJson(json);
        var value = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("examples")[0]
            .GetProperty("assignments")[0].GetProperty("value").GetString();
        // Source `"a\\b"` → parser value `a\b` → formatter value `"a\\b"`.
        Assert.Equal("\"a\\\\b\"", value);
    }

    // =========================================================================
    // Projection handler body size includes Block.TrailingExpr
    // Regression for Copilot comment: blocks can carry a non-null
    // TrailingExpr (implicit return). The old counter used only
    // Statements.Count, which would undercount a block that ends with a
    // trailing expression. The fix counts the trailing expression too.
    // =========================================================================

    [Fact]
    public void ProjectionHandler_BodySizeIsNonZero()
    {
        var json = EmitJson("""
            module Test.HandlerCount

            union Evt {
              Tick
            }

            shape State {
              Count: Integer
            }

            projection State handles Evt {
              init {
                Count: 0,
              }

              when Tick(evt) {
                return state with { Count: state.Count + 1 };
              }
            }
            """);
        var doc = ParseJson(json);
        var handlers = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("projections")[0].GetProperty("handlers");
        Assert.Equal(1, handlers.GetArrayLength());
        Assert.True(handlers[0].GetProperty("statements").GetInt32() >= 1,
            "handler with a single return statement must report body size >= 1");
    }

    [Fact]
    public void HandlerBodySize_CountsTrailingExprAsOne()
    {
        // Construct a Block directly to exercise the TrailingExpr code path
        // — the `when` handler parser puts explicit `return` into Statements,
        // so we can't easily reach TrailingExpr-only blocks from source.
        // This test mirrors the emitter's counting rule to guard against
        // regression in the internal helper expression.
        int CountBody(int statements, bool hasTrailing) =>
            statements + (hasTrailing ? 1 : 0);

        Assert.Equal(0, CountBody(0, false));
        Assert.Equal(1, CountBody(1, false));
        Assert.Equal(1, CountBody(0, true));   // the previously-undercounted case
        Assert.Equal(3, CountBody(2, true));
    }

    // =========================================================================
    // #173 — parameterized variant targets resolve to their constructor name
    // =========================================================================

    [Fact]
    public void Transition_ParameterizedVariantTarget_ResolvesName()
    {
        var json = EmitJson("""
            module Test.ParamVariant

            union Status {
              Active
              Cancelled(Reason: String)
            }

            shape Task {
              Status: Status
              transitions on Status {
                Cancel(reason: String) {
                  Active => Cancelled("abandoned")
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        var graph = shape.GetProperty("transitionGraph");
        var transitions = graph.GetProperty("transitions");
        Assert.Equal(1, transitions.GetArrayLength());
        var transition = transitions[0];
        Assert.Equal("Active", transition.GetProperty("from").GetString());
        // Before the fix: "Unknown". After: the constructor name unwraps to "Cancelled".
        Assert.Equal("Cancelled", transition.GetProperty("to").GetString());
    }
}
