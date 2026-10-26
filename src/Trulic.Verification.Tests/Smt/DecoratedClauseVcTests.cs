using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A decorating block's clause (#744, Q5) stands on every arrow and every
/// overload of its transition once the block is expanded, as a copy of the
/// clause written once. Its obligations are the clause's: one table or
/// match VC per written site, not one per copy, and the shape's invariant
/// VCs are named apart for every arrow the shape takes, overloads included,
/// at a place in the shape's own module.
/// </summary>
public class DecoratedClauseVcTests
{
    private const string Lifecycle = """
        module Test.Phase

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
        """;

    private const string DoorModule = """
        module Test.Door

        import Test.Phase { DoorError, Phase }

        shape Door {
          Phase: Phase
          N: Integer

          check N >= 0 rejects DoorError.Bad

          example Fresh {
            Phase: Phase.Open
            N: 1
          }

          transitions on Phase {
            Go(m: Integer)
              check N > 0 rejects DoorError.Bad
              with {
                N: table (m) {
                  (< 10) => 1
                  (_) => 2
                }
              }

            Bump(j: Integer)
              check j < 100 rejects DoorError.Big
              with { N: N + j }

            verify "go" {
              Go(Door.Fresh, 1) is { Phase: Phase.Shut, N: 1 }
              Go(Door { Phase: Phase.Open, N: 0 }, 1) rejects DoorError.Bad
            }

            verify "bump" {
              Bump(Door.Fresh, 1) is { N: 2 }
              Bump(Door.Fresh, 100) rejects DoorError.Big
            }
          }
        }
        """;

    private static ModuleVcGenerator.Output Run()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Lifecycle), TrulicParser.Parse(DoorModule)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return ModuleVcGenerator.Run(analysis.Modules, ["phase.trulic", "door.trulic"]);
    }

    private static int LineOf(string source, string text) =>
        Array.FindIndex(source.Split('\n'), line => line.Contains(text, StringComparison.Ordinal)) + 1;

    [Fact]
    public void EveryVc_HasANameOfItsOwn()
    {
        var output = Run();
        Assert.Empty(output.Results.GroupBy(r => r.EntryName).Where(g => g.Count() > 1).Select(g => g.Key));
    }

    [Fact]
    public void ATableInAClauseOnTwoArrows_OwesOneCoverageVc()
    {
        var output = Run();
        var coverage = Assert.Single(output.Results, r => r.EntryName.StartsWith("vc.table.coverage.", StringComparison.Ordinal));
        Assert.Equal(("door.trulic", LineOf(DoorModule, "N: table (m)")), (coverage.SourceFile, coverage.Line));
        Assert.Equal(2, output.Results.Count(r => r.EntryName.StartsWith("vc.table.reach.", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheShapesInvariant_IsOwedOnEveryArrowItTakes_NamedApart_InItsOwnModule()
    {
        var invariants = Run().Results
            .Where(r => r.EntryName.StartsWith("vc.invariant.", StringComparison.Ordinal))
            .ToList();
        // Go's two arrows and one arrow of each overload of Bump.
        Assert.Equal(
            ["vc.invariant.Door.Bump.0.0", "vc.invariant.Door.Bump.1.0", "vc.invariant.Door.Go.0.0", "vc.invariant.Door.Go.1.0"],
            invariants.Select(r => r.EntryName).Order());
        // At the shape's clause, in the shape's file: the arrows are the union's.
        Assert.All(invariants, r => Assert.Equal("door.trulic", r.SourceFile));
        Assert.Equal(
            [LineOf(DoorModule, "Bump(j: Integer)"), LineOf(DoorModule, "Bump(j: Integer)"),
             LineOf(DoorModule, "Go(m: Integer)"), LineOf(DoorModule, "Go(m: Integer)")],
            invariants.OrderBy(r => r.EntryName).Select(r => r.Line));
    }
}
