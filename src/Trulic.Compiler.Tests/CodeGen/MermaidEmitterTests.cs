using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class MermaidEmitterTests
{
    private static (ShapeDecl Shape, UnionDecl Union) ParseShapeAndUnion(string source)
    {
        var module = TrulicParser.Parse(source);
        var shape = module.Declarations.OfType<ShapeDecl>().First(s => s.Transitions is not null);
        var union = module.Declarations.OfType<UnionDecl>().First();
        return (shape, union);
    }

    private static (EntityDecl Entity, UnionDecl Union) ParseEntityAndUnion(string source)
    {
        var module = TrulicParser.Parse(source);
        var entity = module.Declarations.OfType<EntityDecl>().First(e => e.Transitions is not null);
        var union = module.Declarations.OfType<UnionDecl>().First();
        return (entity, union);
    }

    // =========================================================================
    // Basic Mermaid output
    // =========================================================================

    [Fact]
    public void SimpleTransition_EmitsMermaidStateDiagram()
    {
        var (shape, union) = ParseShapeAndUnion("""
            module Test.Mermaid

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
        var mermaid = MermaidEmitter.Emit(shape, union);
        Assert.Contains("stateDiagram-v2", mermaid);
        Assert.Contains("Draft --> Active", mermaid);
    }

    [Fact]
    public void MultipleTransitions_AllArrowsPresent()
    {
        var (shape, union) = ParseShapeAndUnion("""
            module Test.Mermaid

            union Status {
              Draft
              Active
              Archived
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
                Archive() {
                  Active => Archived
                }
                Reopen() {
                  Archived => Draft
                }
              }
            }
            """);
        var mermaid = MermaidEmitter.Emit(shape, union);
        Assert.Contains("Draft --> Active", mermaid);
        Assert.Contains("Active --> Archived", mermaid);
        Assert.Contains("Archived --> Draft", mermaid);
    }

    [Fact]
    public void ForbiddenTransition_RenderedWithStyle()
    {
        var (shape, union) = ParseShapeAndUnion("""
            module Test.Mermaid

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
        var mermaid = MermaidEmitter.Emit(shape, union);
        // Forbidden transitions should be visually distinct
        Assert.Contains("[forbidden]", mermaid);
        Assert.Contains("linkStyle", mermaid);
        Assert.Contains("stroke:red", mermaid);
    }

    [Fact]
    public void TransitionWithCheck_ShowsGuardLabel()
    {
        var (shape, union) = ParseShapeAndUnion("""
            module Test.Mermaid

            union Status {
              Confirmed
              Paid
            }

            error OrderError {
              InvalidPayment(Expected: Decimal, Received: Decimal)
            }

            shape Order {
              Total: Decimal
              Status: Status
              transitions on Status {
                Pay(amount: Decimal) {
                  Confirmed => Paid
                    check amount == Total rejects OrderError.InvalidPayment(Total, amount)
                }
              }
            }
            """);
        var mermaid = MermaidEmitter.Emit(shape, union);
        Assert.Contains("Confirmed --> Paid", mermaid);
        // Should include guard label
        Assert.Contains("Pay", mermaid);
    }

    [Fact]
    public void NoTransitions_EmptyOutput()
    {
        var module = TrulicParser.Parse("""
            module Test.Mermaid

            union Status { Draft }

            shape Order {
              Status: Status
            }
            """);
        var shape = module.Declarations.OfType<ShapeDecl>().First();
        var union = module.Declarations.OfType<UnionDecl>().First();
        var mermaid = MermaidEmitter.Emit(shape, union);
        Assert.True(string.IsNullOrEmpty(mermaid));
    }

    [Fact]
    public void MultiSourceArrow_RendersMultipleArrows()
    {
        var (shape, union) = ParseShapeAndUnion("""
            module Test.Mermaid

            union Status {
              Draft
              Review
              Cancelled
            }

            shape Order {
              Status: Status
              transitions on Status {
                Submit() {
                  Draft => Review
                }
                Cancel() {
                  [Draft, Review] => Cancelled
                }
              }
            }
            """);
        var mermaid = MermaidEmitter.Emit(shape, union);
        Assert.Contains("Draft --> Cancelled", mermaid);
        Assert.Contains("Review --> Cancelled", mermaid);
    }

    [Fact]
    public void EntityTransition_EmitsMermaidStateDiagram()
    {
        var (entity, union) = ParseEntityAndUnion("""
            module Test.Mermaid

            union Status {
              Draft
              Active
            }

            entity Order {
              Id: Uuid
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
              }
            }
            """);

        var mermaid = MermaidEmitter.Emit(entity, union);
        Assert.Contains("stateDiagram-v2", mermaid);
        Assert.Contains("Draft --> Active", mermaid);
    }
}
