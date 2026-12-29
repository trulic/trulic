using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.CodeGen;

public class MermaidEmitterTests
{
    private static (ParsedModule Module, ShapeDeclarationSyntax Shape) ParseShape(string source)
    {
        var module = TrulicParser.Parse(source);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().First(s => s.Transitions is not null);
        return (module, shape);
    }

    private static (ParsedModule Module, EntityDeclarationSyntax Entity) ParseEntity(string source)
    {
        var module = TrulicParser.Parse(source);
        var entity = module.Declarations.OfType<EntityDeclarationSyntax>().First(e => e.Transitions is not null);
        return (module, entity);
    }

    private static string Diagram(MermaidRender result) => result.Diagram;

    // =========================================================================
    // Basic Mermaid output: a flowchart (#790), pinned whole
    // =========================================================================

    [Fact]
    public void ParallelLoopsKeepTheirRouteNumbersAcrossDiagrams()
    {
        var states = string.Join(", ", Enumerable.Range(0, 16).Select(i => $"S{i}"));
        var commands = Enumerable.Range(0, 16).Select(i => $"Touch{i}: [{states}] => unchanged");
        var module = TrulicParser.Parse($$"""
            module Test
            union State {
              {{states}}
              transitions {
                {{string.Join("\n", commands)}}
                Make: init => S0
                verify "begin" { Touch0(S0) == S0 }
              }
            }
            """);
        var graph = DocSystemBuilder.Build([module]).System.Modules.Single().Unions.Single().TransitionGraph!;
        var diagrams = MermaidEmitter.Interactive(graph);
        Assert.Equal(2, diagrams.Count);
        Assert.All(diagrams, diagram => Assert.True(diagram.Split('\n').Count(line => line.Contains("--", StringComparison.Ordinal)) <= 500));
        Assert.Contains("__start((\" \"))", diagrams[1]);
        Assert.Equal(Enumerable.Range(0, 256).Select(i => $"__bend{i} route{i}@").Append("__start route256@"),
            diagrams.SelectMany(d => d.Split('\n')).Where(line => line.Contains(" route", StringComparison.Ordinal))
                .Select(line => line.Trim().Split('-')[0]));
    }

    [Fact]
    public void SimpleTransition_EmitsFlowchart()
    {
        var (module, shape) = ParseShape("""
            module Test.Mermaid

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate: Draft => Active
              }
            }
            """);
        var result = DocRender.Mermaid(module, shape);
        Assert.Equal(
            "flowchart LR\n" +
            "    Draft\n" +
            "    Active\n" +
            "    Draft -->|\"Activate\"| Active\n",
            Diagram(result));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void MultipleTransitions_AllArrowsPresent()
    {
        var (module, shape) = ParseShape("""
            module Test.Mermaid

            union Status {
              Draft
              Active
              Archived
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate: Draft => Active
                Archive: Active => Archived
                Reopen: Archived => Draft
              }
            }
            """);
        Assert.Equal(
            "flowchart LR\n" +
            "    Draft\n" +
            "    Active\n" +
            "    Archived\n" +
            "    Draft -->|\"Activate\"| Active\n" +
            "    Active -->|\"Archive\"| Archived\n" +
            "    Archived -->|\"Reopen\"| Draft\n",
            Diagram(DocRender.Mermaid(module, shape)));
    }

    [Fact]
    public void NeverClaim_IsADashedRedEdge_StyledByItsFlowchartIndex()
    {
        // #790 defect 1: `linkStyle` is legal in a flowchart, and the index
        // counts every edge written before the never edge.
        var (module, shape) = ParseShape("""
            module Test.Mermaid

            union Status {
              Draft
              Active
              Shipped
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate: Draft => Active
                Ship: Active => Shipped
                never Shipped => Draft because "No revert"
                never ever Shipped => Active
              }
            }
            """);
        Assert.Equal(
            "flowchart LR\n" +
            "    Draft\n" +
            "    Active\n" +
            "    Shipped\n" +
            "    Draft -->|\"Activate\"| Active\n" +
            "    Active -->|\"Ship\"| Shipped\n" +
            "    Shipped -.->|\"never: No revert\"| Draft\n" +
            "    Shipped -.->|\"never, by any route\"| Active\n" +
            "    linkStyle 2,3 stroke:red,stroke-dasharray:5 5\n",
            Diagram(DocRender.Mermaid(module, shape)));
    }

    [Fact]
    public void UnionBlock_DrawsAStartNode_AndKeepsUnchangedOffTheGraph()
    {
        var module = TrulicParser.Parse("""
            module Test.Mermaid

            union Door {
              Open
              Closed

              transitions {
                Build: init => Closed
                Toggle: Closed => Open
                Touch: [Open, Closed] => unchanged
              }
            }
            """);
        var union = module.Declarations.OfType<UnionDeclarationSyntax>().Single();
        Assert.Equal(
            "flowchart LR\n" +
            "    Open\n" +
            "    Closed\n" +
            "    __start((\" \"))\n" +
            "    __start -->|\"Build\"| Closed\n" +
            "    Closed -->|\"Toggle\"| Open\n",
            Diagram(DocRender.Mermaid(module, union)));
    }

    [Fact]
    public void FactTransition_EmitsFlowchartWithLfLineEndings()
    {
        var module = TrulicParser.Parse("""
            module Test.Mermaid

            union Event { Toggle }

            union Light {
              Off
              On

              transitions {
                init Off
                Event {
                  Toggle: Off => On
                }
              }
            }
            """);
        var union = module.Declarations.OfType<UnionDeclarationSyntax>().Single(u => u.Name == "Light");
        var result = DocRender.Mermaid(module, union);

        Assert.Equal(
            "flowchart LR\n" +
            "    Off\n" +
            "    On\n" +
            "    __start((\" \"))\n" +
            "    __start --> Off\n" +
            "    Off -->|\"Toggle\"| On\n",
            result.Diagram);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void OverloadsOfANameOverOneArrow_ShowBothSignatures()
    {
        var module = TrulicParser.Parse("""
            module Test.Mermaid

            union Light {
              Off
              On

              transitions {
                Go(x: List<Integer>): Off => On
                Go(x: List<String>): Off => On
                Stop: On => Off
              }
            }
            """);
        var union = module.Declarations.OfType<UnionDeclarationSyntax>().Single();
        Assert.Equal(
            "flowchart LR\n" +
            "    Off\n" +
            "    On\n" +
            "    Off -->|\"Go(List#lt;Integer#gt;)\"| On\n" +
            "    Off -->|\"Go(List#lt;String#gt;)\"| On\n" +
            "    On -->|\"Stop\"| Off\n",
            Diagram(DocRender.Mermaid(module, union)));
    }

    [Fact]
    public void GuardedOverloadsOverOneArrow_KeepTheirDistinctLabels()
    {
        var module = TrulicParser.Parse("""
            module Test.Mermaid

            union Light {
              Off
              On

              transitions {
                Go(x: Integer) {
                  Off => On when x > 0
                  otherwise rejects LightError.Dark
                }
                Go(x: Integer, y: Integer) {
                  Off => On when x > 0
                  Off => On when y > x
                  otherwise rejects LightError.Dark
                }
              }
            }

            error LightError {
              Dark
            }
            """);
        var union = module.Declarations.OfType<UnionDeclarationSyntax>().Single();
        Assert.Equal(
            "flowchart LR\n" +
            "    Off\n" +
            "    On\n" +
            "    Off -->|\"Go(Integer) when x #gt; 0\"| On\n" +
            "    Off -->|\"Go(Integer, Integer) when x #gt; 0\"| On\n" +
            "    Off -->|\"Go(Integer, Integer) when y #gt; x\"| On\n",
            Diagram(DocRender.Mermaid(module, union)));
    }

    [Fact]
    public void TransitionWithCheck_LabelsTheEdgeWithItsCommand()
    {
        var (module, shape) = ParseShape("""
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
        Assert.Equal(
            "flowchart LR\n" +
            "    Confirmed\n" +
            "    Paid\n" +
            "    Confirmed -->|\"Pay\"| Paid\n",
            Diagram(DocRender.Mermaid(module, shape)));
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
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().First();
        var result = DocRender.Mermaid(module, shape);
        Assert.True(string.IsNullOrEmpty(result.Diagram));
    }

    [Fact]
    public void MultiSourceArrow_RendersOneEdgePerSource()
    {
        var (module, shape) = ParseShape("""
            module Test.Mermaid

            union Status {
              Draft
              Review
              Cancelled
            }

            shape Order {
              Status: Status
              transitions on Status {
                Submit: Draft => Review
                Cancel: [Draft, Review] => Cancelled
              }
            }
            """);
        Assert.Equal(
            "flowchart LR\n" +
            "    Draft\n" +
            "    Review\n" +
            "    Cancelled\n" +
            "    Draft -->|\"Submit\"| Review\n" +
            "    Draft -->|\"Cancel\"| Cancelled\n" +
            "    Review -->|\"Cancel\"| Cancelled\n",
            Diagram(DocRender.Mermaid(module, shape)));
    }

    [Fact]
    public void EntityTransition_EmitsFlowchart()
    {
        var (module, entity) = ParseEntity("""
            module Test.Mermaid

            union Status {
              Draft
              Active
            }

            entity Order {
              Id: Uuid
              Status: Status
              transitions on Status {
                Activate: Draft => Active
              }
            }
            """);

        Assert.Equal(
            "flowchart LR\n" +
            "    Draft\n" +
            "    Active\n" +
            "    Draft -->|\"Activate\"| Active\n",
            Diagram(DocRender.Mermaid(module, entity)));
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
                Activate: Draft => Actve
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().First(s => s.Transitions is not null);
        var result = DocRender.Mermaid(module, shape);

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
                Activate: Draaft => Active
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().First(s => s.Transitions is not null);
        var result = DocRender.Mermaid(module, shape);

        Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnknownTransitionState, result.Diagnostics[0].Code);
        Assert.Contains("Draaft", result.Diagnostics[0].Message);
    }

    [Fact]
    public void NeverClaimWithUnknownTarget_ReportsTargetOnce()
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
                Activate: Draft => Active
                Ship: Active => Shipped
                never [Draft, Active, Shipped] => Deleted because "Terminal"
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().First(s => s.Transitions is not null);
        var result = DocRender.Mermaid(module, shape);

        // The unknown target 'Deleted' has three sources — validation must fire
        // once per never claim, not once per source.
        var targetDiagnostics = result.Diagnostics
            .Where(d => d.Message.Contains("Deleted"))
            .ToList();
        Assert.Single(targetDiagnostics);
    }

    [Fact]
    public void ValidTransitions_ProduceNoDiagnostics()
    {
        var (module, shape) = ParseShape("""
            module Test.Mermaid

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate: Draft => Active
              }
            }
            """);
        var result = DocRender.Mermaid(module, shape);
        Assert.Empty(result.Diagnostics);
    }

    // =========================================================================
    // Isolated nodes (#790 defect 2): a bare id declares a flowchart node, so
    // a state no edge names still appears
    // =========================================================================

    [Fact]
    public void UnreferencedVariant_IsDeclaredByABareId()
    {
        var (module, shape) = ParseShape("""
            module Test.Mermaid

            union Status {
              Draft
              Active
              Archived
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate: Draft => Active
              }
            }
            """);
        var result = DocRender.Mermaid(module, shape);

        Assert.Equal(
            "flowchart LR\n" +
            "    Draft\n" +
            "    Active\n" +
            "    Archived\n" +
            "    Draft -->|\"Activate\"| Active\n",
            Diagram(result));
        Assert.DoesNotContain("state ", result.Diagram);
        Assert.Empty(result.Diagnostics);
    }

    // =========================================================================
    // #503 — never `because` labels are user-authored text interpolated into
    // an edge inside a ```mermaid fence: newlines, backticks and quotes must be
    // neutralized or the label breaks the diagram and injects page markdown
    // into committed docs/generated/**.
    // =========================================================================

    [Fact]
    public void NeverBecause_WithNewlinesAndFence_IsSanitizedToSingleLine()
    {
        var (module, shape) = ParseShape("""
            module Test.Mermaid

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate: Draft => Active
                never Active => Draft because "bad\n```\n# Injected \"heading\" `x`"
              }
            }
            """);
        var result = DocRender.Mermaid(module, shape);

        // Full-diagram pin: the injected newlines collapse to spaces, every
        // backtick becomes a prime and a quote becomes `#quot;`, so neither the
        // edge label nor the enclosing markdown fence can be broken.
        Assert.Equal(
            "flowchart LR\n" +
            "    Draft\n" +
            "    Active\n" +
            "    Draft -->|\"Activate\"| Active\n" +
            "    Active -.->|\"never: bad ''' # Injected #quot;heading#quot; 'x'\"| Draft\n" +
            "    linkStyle 1 stroke:red,stroke-dasharray:5 5\n",
            Diagram(result));
    }

    [Fact]
    public void NeverBecause_ControlCharacters_CollapseToSpaces()
    {
        var (module, shape) = ParseShape("""
            module Test.Mermaid

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate: Draft => Active
                never Active => Draft because "a\r\nb\tc"
              }
            }
            """);
        var result = DocRender.Mermaid(module, shape);

        // CR dropped outright (so CRLF yields one space, not two), LF and TAB
        // become single spaces.
        Assert.Contains("    Active -.->|\"never: a b c\"| Draft\n", Diagram(result));
    }

    [Fact]
    public void AGuardedEdge_EscapesThePipesAndAnglesOfItsCondition()
    {
        // `|` closes a Mermaid edge label even inside quotes, so `||` in a
        // guard must become `#124;#124;` (#744 N2).
        var (module, shape) = ParseShape("""
            module Test.Mermaid

            union Status {
              Draft
              Failed
              Manual
            }

            shape Job {
              Status: Status
              Attempts: Integer
              transitions on Status {
                Fail(permanent: Boolean) {
                  Draft => Manual when permanent || Attempts >= 3
                  Draft => Failed
                }
                never Manual => Draft because "manual | final"
              }
            }
            """);
        var result = DocRender.Mermaid(module, shape);

        Assert.Contains(
            "    Draft -->|\"Fail when permanent #124;#124; Attempts #gt;= 3\"| Manual\n",
            Diagram(result));
        Assert.Contains("    Manual -.->|\"never: manual #124; final\"| Draft\n", Diagram(result));
        Assert.DoesNotContain("||", Diagram(result).Replace("-->|", "").Replace("\"|", ""));
    }
}
