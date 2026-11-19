using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Docs;

/// <summary>
/// A transition that rejects with a value (D38, language reference "Qualified
/// names") rejects with the value's declared error, which its spelling does
/// not name: beside <c>error Kind</c>, <c>otherwise rejects Kind.Bad</c> over a
/// field <c>Kind</c> whose <c>Bad</c> holds a <c>Fault</c> rejects with
/// <c>Fault</c>. The page shows that error beside the spelling, in the graph
/// and the command table, while a static rejection renders as written.
/// </summary>
public class DocValueRejectionTests
{
    private const string Source = """
        module Test.Value

        error Kind {
          Bad
        }

        error Fault {
          Bad
          Worse
        }

        shape Holder {
          Bad: Fault
        }

        shape Box {
          Kind: Holder
          N: Integer

          transitions {
            init { Kind: Holder { Bad: Fault.Worse }, N: 0 }

            Go(n: Integer) {
              _ => with { N: n } when n != 7
                check n != 8 rejects Fault.Bad
              otherwise rejects Kind.Bad
            }

            verify "go" {
              Go(Box { Kind: Holder { Bad: Fault.Worse }, N: 0 }, 1) is { N: 1 }
              Go(Box { Kind: Holder { Bad: Fault.Worse }, N: 0 }, 8) rejects Fault.Bad
              Go(Box { Kind: Holder { Bad: Fault.Worse }, N: 0 }, 7) rejects Fault.Worse
            }
          }
        }
        """;

    [Fact]
    public void AValueRejection_ShowsTheErrorItRejectsWith_AndAStaticOneAsWritten()
    {
        var module = TrulicParser.Parse(Source.ReplaceLineEndings("\n"));
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var system = DocSystemBuilder.Build([module], analysis).System;
        var box = system.Modules.Single().Shapes.Single(t => t.Name == "Box");
        var graph = Assert.IsType<DocTransitionGraph>(box.TransitionGraph);

        Assert.Equal(["Kind.Bad: Fault"], graph.Otherwise.Select(o => o.Rejects).Distinct());
        var command = Assert.Single(graph.Commands);
        Assert.Equal("Kind.Bad: Fault", command.Otherwise);
        Assert.Equal(["Fault.Bad"], command.Arrows.SelectMany(a => a.Checks).Select(c => c.Rejects));

        var page = DocumentationMarkdownEmitter.Emit(system, system.Modules.Single());
        Assert.Contains("`otherwise rejects Kind.Bad: Fault`", page, StringComparison.Ordinal);
        Assert.DoesNotContain("rejects Fault.Bad: ", page, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutAnAnalysis_TheSpellingAlone()
    {
        var module = TrulicParser.Parse(Source.ReplaceLineEndings("\n"));
        var system = DocSystemBuilder.Build([module]).System;
        var graph = Assert.IsType<DocTransitionGraph>(system.Modules.Single().Shapes.Single(t => t.Name == "Box").TransitionGraph);
        Assert.Equal(["Kind.Bad"], graph.Otherwise.Select(o => o.Rejects).Distinct());
    }
}
