using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A decorating block (#744, Q5) is expanded before every later pass: the
/// shape's clause for a transition stands on each arrow of each overload of
/// it, as a copy of the clause the author wrote once. What a pass counts,
/// names or reports, it does so for the clause as written: a label is
/// declared once, a fault is reported once, a mutation site is one site. And
/// whether a block decorates is recorded on the block, not inferred from
/// whether the union lent it an arrow.
/// </summary>
public class TransitionDecorationCopiesTests
{
    /// <summary>A union whose <c>Go</c> has two arrows and whose
    /// <c>Bump</c> has two overloads, decorated by <c>Door</c>.</summary>
    private static string Door(string go, string bump, string rows = DoorRows) => $$"""
        module Test.Copies

        error DoorError {
          Bad
          Big
        }

        union Phase {
          Open
          Shut

          transitions {
            Go {
              Open => Shut
              Shut => Open
            }
            Bump: Open => Open
            Bump(k: Integer): Shut => Shut

            verify "go" {
              Go(Open) == Shut
              Go(Shut) == Open
            }

            verify "bump" {
              Bump(Open) == Open
              Bump(Shut, 1) == Shut
            }
          }
        }

        shape Door {
          Phase: Phase
          N: Integer

          example Fresh {
            Phase: Phase.Open
            N: 1
          }

          transitions on Phase {
            Go
        {{go}}

            Bump(j: Integer)
        {{bump}}
        {{rows}}
          }
        }
        """;

    private const string DoorRows = """

            verify "go" {
              Go(Door.Fresh) is { Phase: Phase.Shut }
              Go(Door { Phase: Phase.Open, N: 0 }) rejects DoorError.Bad
            }

            verify "bump" {
              Bump(Door.Fresh, 1) is { N: 2 }
              Bump(Door.Fresh, 100) rejects DoorError.Big
            }
        """;

    private const string GoClauses = """
              check N > 0 rejects DoorError.Bad
              with { N: N + 1 }
        """;

    private const string BumpClauses = """
              check j < 100 rejects DoorError.Big
              with { N: N + j }
        """;

    private static AnalysisResult Analyze(string source) => SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);

    private static int LineOf(string source, string text) =>
        Array.FindIndex(source.Split('\n'), line => line.Contains(text, StringComparison.Ordinal)) + 1;

    private static int LineIs(string source, string text) =>
        Array.IndexOf(source.Split('\n'), text) + 1;

    [Fact]
    public void TheFixture_AnalysesClean()
    {
        Assert.DoesNotContain(Analyze(Door(GoClauses, BumpClauses)).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ABlockOverAUnionOfCreationTransitionsOnly_Decorates_AndTakesItsUnionsEntry()
    {
        // The union lends the shape no arrow: its every transition creates.
        // The block still decorates, so its graph is the union's: its final
        // states are the union's, and none of them is unreachable.
        var source = """
            module Test.CreationOnly

            union Phase {
              Draft
              Done

              transitions {
                Start: init => Draft
                Skip: init => Done
              }
            }

            shape Job {
              Status: Phase

              transitions on Status { }
            }
            """;
        var analysis = Analyze(source);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Code == DiagnosticCodes.UnreachableState);

        var union = analysis.Modules[0].Declarations.OfType<UnionDecl>().Single();
        var block = analysis.Modules[0].Declarations.OfType<ShapeDecl>().Single().Transitions!;
        Assert.Empty(block.Entries);
        Assert.True(TransitionDecoration.Decorates(block));
        Assert.Equal(["Draft", "Done"], TransitionGraph.Of(block, union).StartStates);
        Assert.Equal(["Draft", "Done"], TransitionGraph.Of(block, union).FinalStates);
        Assert.Contains("Start", DocumentationMarkdownEmitter.Emit(analysis.Modules[0]).Split("### `Job`")[1], StringComparison.Ordinal);
    }

    [Fact]
    public void ABlockThatWritesNothing_OverAUnionWithArrows_Decorates()
    {
        var source = Door("", "", rows: "")
            .Replace("    Go\n\n", "", StringComparison.Ordinal)
            .Replace("    Bump(j: Integer)\n", "", StringComparison.Ordinal);
        Assert.Equal(-1, source.IndexOf("Bump(j", StringComparison.Ordinal));
        var analysis = Analyze(source);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var block = analysis.Modules[0].Declarations.OfType<ShapeDecl>().Single().Transitions!;
        Assert.True(TransitionDecoration.Decorates(block));
        // A block as written, before the expansion, does not.
        var written = TrulicParser.Parse(source).Declarations.OfType<ShapeDecl>().Single().Transitions!;
        Assert.False(TransitionDecoration.Decorates(written));
    }
}
