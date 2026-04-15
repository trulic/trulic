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
}
