using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class DocumentationMarkdownEmitterTests
{
    private static string EmitMarkdown(string source)
    {
        var module = TrulicParser.Parse(source);
        return DocumentationMarkdownEmitter.Emit(module);
    }

    [Fact]
    public void EmptyModule_ProducesHeader()
    {
        var md = EmitMarkdown("module Test.Empty");
        Assert.Contains("# Module: Test.Empty", md);
    }

    [Fact]
    public void Module_WithRationale_IncludesRationaleCallout()
    {
        var md = EmitMarkdown("""
            module Test.Rationale

            rationale {
              Long-term retention over acquisition.
            }
            """);
        Assert.Contains("## Rationale", md);
        Assert.Contains("> ", md);
    }

    [Fact]
    public void Shape_DocComments_RenderAsFieldTableDescriptions()
    {
        var md = EmitMarkdown("""
            module Test.Shape

            /// A cart line item.
            shape LineItem {
              /// Stock keeping unit
              Sku: String
              /// Ordered quantity
              Quantity: Integer
            }
            """);
        Assert.Contains("A cart line item.", md);
        Assert.Contains("| `Sku` | `String` | — | Stock keeping unit |", md);
        Assert.Contains("| `Quantity` | `Integer` | — | Ordered quantity |", md);
    }

    [Fact]
    public void UnionVariants_WithDocs_RenderAsBulletList()
    {
        var md = EmitMarkdown("""
            module Test.Union

            union OrderStatus {
              /// Customer is still editing
              Draft
              /// Confirmed
              Confirmed
            }
            """);
        Assert.Contains("- **`Draft`** — Customer is still editing", md);
        Assert.Contains("- **`Confirmed`** — Confirmed", md);
    }

    [Fact]
    public void Trait_WithDocs_RendersTraitsSection()
    {
        var md = EmitMarkdown("""
            module Test.Trait

            /// Anything priceable.
            trait Billable {
              Total: Decimal
            }
            """);
        Assert.Contains("## Traits", md);
        Assert.Contains("### `Billable`", md);
        Assert.Contains("Anything priceable.", md);
    }

    [Fact]
    public void Function_WithDocAndVerify_ShowsBoth()
    {
        var md = EmitMarkdown("""
            module Test.Func

            /// Doubles the value.
            pure Double(n: Integer): Integer
              verify "positive path" { (2) == 4 }
            {
              return n + n;
            }
            """);
        Assert.Contains("### `pure Double(n: Integer): Integer`", md);
        Assert.Contains("Doubles the value.", md);
        Assert.Contains("**Verified behaviors:**", md);
        Assert.Contains("positive path", md);
    }

    [Fact]
    public void ShapeWithTransitions_EmbedsMermaidFencedBlock()
    {
        var md = EmitMarkdown("""
            module Test.Trans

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
        Assert.Contains("**State transitions:**", md);
        Assert.Contains("```mermaid", md);
        Assert.Contains("stateDiagram-v2", md);
    }

    [Fact]
    public void GenericTypes_RenderWithTypeArguments()
    {
        var md = EmitMarkdown("""
            module Test.GenericRender

            shape Audit {
              UpdatedAt: Option<DateTime>
              Events: List<Map<String, Integer>>
            }

            pure FindOne(id: Integer): Option<String>
              verify "miss" { (0) == None }
            {
              return None;
            }
            """);
        Assert.Contains("| `UpdatedAt` | `Option<DateTime>` |", md);
        Assert.Contains("| `Events` | `List<Map<String, Integer>>` |", md);
        Assert.Contains("): Option<String>`", md);
    }

    [Fact]
    public void TypeAliasChecks_RenderAsConstraintBullets()
    {
        var md = EmitMarkdown("""
            module Test.Constraints

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("must be non-negative")
            """);
        Assert.Contains("**Constraints:**", md);
        Assert.Contains("`value >= 0.0` rejects `InvalidMoney(\"must be non-negative\")`", md);
        // Regression against the old "**Checks:** 1" placeholder — the real
        // condition must be rendered, not just the count.
        Assert.DoesNotContain("**Checks:** 1", md);
    }

    [Fact]
    public void ExampleBlock_RendersFieldAssignmentsAsFencedBlock()
    {
        var md = EmitMarkdown("""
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
        Assert.Contains("**Example `Standard`**", md);
        Assert.Contains("```trulic", md);
        Assert.Contains("Sku: \"WIDGET-001\"", md);
        Assert.Contains("Quantity: 2", md);
    }

    [Fact]
    public void Function_WithRejectsAndCapabilities_RendersBothLines()
    {
        var md = EmitMarkdown("""
            module Test.FuncClauses

            error OrderError {
              Invalid(Reason: String)
            }

            shape Order { Id: Uuid }

            contextual SubmitOrder(order: Order): Order
              rejects OrderError
              using [Moment]
              verify "stub" { (Order.Sample) == Order.Sample }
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
        Assert.Contains("**Rejects:** `OrderError`", md);
        Assert.Contains("**Uses capabilities:** `Moment`", md);
    }

    [Fact]
    public void ProjectionSection_RendersHandlerTable()
    {
        var md = EmitMarkdown("""
            module Test.Proj

            union Evt {
              A(Id: Uuid)
              B(Id: Uuid)
            }

            shape State { Count: Integer }

            projection State handles Evt {
              init {
                Count: 0,
              }

              when A(evt) {
                return state with { Count: state.Count + 1 };
              }

              when B(evt) {
                return state with { Count: state.Count - 1 };
              }
            }
            """);
        Assert.Contains("## Projections", md);
        Assert.Contains("### `State`", md);
        Assert.Contains("Handles: `Evt`", md);
        Assert.Contains("| Event | Binding | Body size |", md);
        Assert.Contains("| `A` | `evt` |", md);
        Assert.Contains("| `B` | `evt` |", md);
    }

    [Fact]
    public void TypedTag_RendersParametersColumn()
    {
        var md = EmitMarkdown("""
            module Test.Tags

            tag Plain
            tag Owner {
              Name: String
              Team: String
            }
            """);
        Assert.Contains("| Tag | Propagates | Blocks | Parameters |", md);
        Assert.Contains("| `@Owner` |", md);
        Assert.Contains("`Name: String`", md);
        Assert.Contains("`Team: String`", md);
    }

    [Fact]
    public void Function_WithCheckClauses_RendersPreconditionsSection()
    {
        var md = EmitMarkdown("""
            module Test.FuncChecks

            error OrderError {
              TooManyItems(Actual: Integer, Max: Integer)
            }

            pure AddItem(items: String, item: String): String
              rejects OrderError
              check items.length < 10
                rejects OrderError.TooManyItems(items.length + 1, 10)
            {
              return items;
            }
            """);
        Assert.Contains("**Preconditions:**", md);
        Assert.Contains("`items.length < 10` rejects", md);
    }

    [Fact]
    public void Function_WithCheckClauseAndBecause_RendersBecauseRationale()
    {
        var md = EmitMarkdown("""
            module Test.FuncChecks

            error OrderError {
              TooManyItems(Actual: Integer, Max: Integer)
            }

            pure AddItem(items: String, item: String): String
              rejects OrderError
              check items.length < 10
                rejects OrderError.TooManyItems(items.length + 1, 10)
                because "Orders are capped at 10 line items"
            {
              return items;
            }
            """);
        Assert.Contains("Orders are capped at 10 line items", md);
    }

    [Fact]
    public void Function_WithoutCheckClauses_NoPreconditionsSection()
    {
        var md = EmitMarkdown("""
            module Test.FuncChecks

            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """);
        Assert.DoesNotContain("**Preconditions:**", md);
    }

    [Fact]
    public void Function_WithProofAndConjecture_RendersBothSections()
    {
        // Both kinds of property block render under distinct headings,
        // with the forall-binding list, optional `where`, and the
        // comparison operator surfacing in each assertion bullet.
        var md = EmitMarkdown("""
            module Test.PropertyBlocks

            pure ApplyDiscount(item: Decimal, rate: Decimal): Decimal
              proof "discount never exceeds the input" forall (item, rate) where rate >= 0.0 {
                (item, rate) <= item
              }
              conjecture "non-negative when bounded" forall (item, rate) where rate >= 0.0 {
                (item, rate) >= 0.0
              }
            {
              return item * (1.0 - rate);
            }
            """);

        Assert.Contains("**Proofs:**", md);
        Assert.Contains("**discount never exceeds the input**", md);
        Assert.Contains("forall (item, rate) where rate >= 0.0", md);
        Assert.Contains("<= item", md);

        Assert.Contains("**Conjectures:**", md);
        Assert.Contains("**non-negative when bounded**", md);
        Assert.Contains(">= 0.0", md);
    }

    [Fact]
    public void Function_TypedForallBinding_RendersTypeAnnotation()
    {
        // A fresh `forall (x: T)` binding that does not match an
        // enclosing parameter must show its explicit type annotation in
        // the rendered binding list.
        var md = EmitMarkdown("""
            module Test.TypedBinding

            pure Identity(): Integer
              conjecture "round-trip" forall (x: Integer) {
                () == 0
              }
            {
              return 0;
            }
            """);
        Assert.Contains("forall (x: Integer)", md);
    }
}
