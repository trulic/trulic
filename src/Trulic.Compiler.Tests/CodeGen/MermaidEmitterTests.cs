using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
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
        var result = MermaidEmitter.Emit(shape, union);
        Assert.Contains("stateDiagram-v2", result.Diagram);
        Assert.Contains("Draft --> Active", result.Diagram);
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
        var result = MermaidEmitter.Emit(shape, union);
        Assert.Contains("Draft --> Active", result.Diagram);
        Assert.Contains("Active --> Archived", result.Diagram);
        Assert.Contains("Archived --> Draft", result.Diagram);
    }

    [Fact]
    public void ForbiddenTransition_IsMarkedByItsLabel_AndDeclaresNoStateOutsideTheUnion()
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
        var result = MermaidEmitter.Emit(shape, union);
        // stateDiagram-v2 has no edge style: `linkStyle` is flowchart syntax,
        // which the state grammar reads as three more states (#790). The
        // `[forbidden]` label is what marks the edge.
        Assert.Equal(
            "stateDiagram-v2\n" +
            "    Draft\n" +
            "    Active\n" +
            "    Shipped\n" +
            "    Draft --> Active : Activate\n" +
            "    Active --> Shipped : Ship\n" +
            "    Shipped --> Draft : [forbidden] No revert\n",
            result.Diagram.ReplaceLineEndings("\n"));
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
        var result = MermaidEmitter.Emit(shape, union);
        Assert.Contains("Confirmed --> Paid", result.Diagram);
        // Should include guard label
        Assert.Contains("Pay", result.Diagram);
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
        var result = MermaidEmitter.Emit(shape, union);
        Assert.True(string.IsNullOrEmpty(result.Diagram));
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
        var result = MermaidEmitter.Emit(shape, union);
        Assert.Contains("Draft --> Cancelled", result.Diagram);
        Assert.Contains("Review --> Cancelled", result.Diagram);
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

        var result = MermaidEmitter.Emit(entity, union);
        Assert.Contains("stateDiagram-v2", result.Diagram);
        Assert.Contains("Draft --> Active", result.Diagram);
    }

    // =========================================================================
    // State validation: unknown transition states produce diagnostics
    // =========================================================================

    [Fact]
    public void TypoInTransitionTarget_ProducesDiagnostic()
    {
        var module = TrulicParser.Parse("""
            module Test.Mermaid

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Actve
                }
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDecl>().First(s => s.Transitions is not null);
        var union = module.Declarations.OfType<UnionDecl>().First();
        var result = MermaidEmitter.Emit(shape, union);

        Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnknownTransitionState, result.Diagnostics[0].Code);
        Assert.Equal(DiagnosticSeverity.Warning, result.Diagnostics[0].Severity);
        Assert.Contains("Actve", result.Diagnostics[0].Message);
        Assert.Contains("Status", result.Diagnostics[0].Message);
    }

    [Fact]
    public void TypoInTransitionSource_ProducesDiagnostic()
    {
        var module = TrulicParser.Parse("""
            module Test.Mermaid

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draaft => Active
                }
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDecl>().First(s => s.Transitions is not null);
        var union = module.Declarations.OfType<UnionDecl>().First();
        var result = MermaidEmitter.Emit(shape, union);

        Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnknownTransitionState, result.Diagnostics[0].Code);
        Assert.Contains("Draaft", result.Diagnostics[0].Message);
    }

    [Fact]
    public void ForbiddenTransitionWithUnknownTarget_ReportsTargetOnce()
    {
        var module = TrulicParser.Parse("""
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
                forbidden [Draft, Active, Shipped] => Deleted because "Terminal"
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDecl>().First(s => s.Transitions is not null);
        var union = module.Declarations.OfType<UnionDecl>().First();
        var result = MermaidEmitter.Emit(shape, union);

        // The unknown target 'Deleted' has three sources — validation must fire
        // once per forbidden entry, not once per source.
        var targetDiagnostics = result.Diagnostics
            .Where(d => d.Message.Contains("Deleted"))
            .ToList();
        Assert.Single(targetDiagnostics);
    }

    [Fact]
    public void ValidTransitions_ProduceNoDiagnostics()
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
        var result = MermaidEmitter.Emit(shape, union);
        Assert.Empty(result.Diagnostics);
    }

    // =========================================================================
    // Isolated nodes: unreferenced union variants appear in the diagram
    // =========================================================================

    [Fact]
    public void UnreferencedVariant_AppearsAsIsolatedNode()
    {
        var module = TrulicParser.Parse("""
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
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDecl>().First(s => s.Transitions is not null);
        var union = module.Declarations.OfType<UnionDecl>().First();
        var result = MermaidEmitter.Emit(shape, union);

        // Archived is never referenced in transitions, so only its own line
        // declares it. Mermaid registers a bare id; `state Archived` declares
        // nothing, and the variant vanished from the picture (#790).
        Assert.Equal(
            "stateDiagram-v2\n" +
            "    Draft\n" +
            "    Active\n" +
            "    Archived\n" +
            "    Draft --> Active : Activate\n",
            result.Diagram.ReplaceLineEndings("\n"));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void AllVariants_DeclaredAsStatesInDiagram()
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
              }
            }
            """);
        var result = MermaidEmitter.Emit(shape, union);

        Assert.Equal(
            ["    Draft", "    Active", "    Archived"],
            result.Diagram.ReplaceLineEndings("\n").Split('\n').Skip(1).Take(3));
    }

    // =========================================================================
    // #503 — forbidden `because` labels are user-authored text interpolated
    // into an edge inside a ```mermaid fence: newlines and backticks must be
    // neutralized or the label breaks the diagram and injects page markdown
    // into committed docs/generated/**.
    // =========================================================================

    [Fact]
    public void ForbiddenBecause_WithNewlinesAndFence_IsSanitizedToSingleLine()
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
                forbidden {
                  Active => Draft because "bad\n```\n# Injected heading `x`"
                }
              }
            }
            """);
        var result = MermaidEmitter.Emit(shape, union);

        // Full-diagram pin: the injected newlines collapse to spaces and every
        // backtick becomes a prime, so neither the edge nor the enclosing
        // markdown fence can be broken by the label text.
        Assert.Equal(
            "stateDiagram-v2\n" +
            "    Draft\n" +
            "    Active\n" +
            "    Draft --> Active : Activate\n" +
            "    Active --> Draft : [forbidden] bad ''' # Injected heading 'x'\n",
            result.Diagram.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ForbiddenBecause_ControlCharacters_CollapseToSpaces()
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
                forbidden {
                  Active => Draft because "a\r\nb\tc"
                }
              }
            }
            """);
        var result = MermaidEmitter.Emit(shape, union);

        // CR dropped outright (so CRLF yields one space, not two), LF and TAB
        // become single spaces.
        Assert.Contains(": [forbidden] a b c\n",
            result.Diagram.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ForbiddenBecause_PlainText_IsUnchanged()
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
                forbidden {
                  Active => Draft because "Payment cannot be undone"
                }
              }
            }
            """);
        var result = MermaidEmitter.Emit(shape, union);

        Assert.Contains(": [forbidden] Payment cannot be undone", result.Diagram);
    }
}
