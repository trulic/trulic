using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A transition's target that computes the value it enters (#744 with #1241,
/// D8; Codex 4401337120): the result of a function, bare, with arguments or
/// through a module alias, or an <c>if</c> or a <c>match</c> whose branches
/// call one. Such a target enters a type case, which the typed table reads,
/// so analysis does not read the function's name as a state (TRULIC2006),
/// and the emitter calls the function where it lowers the target, on a
/// union's own block and on a field it types.
/// </summary>
public class TransitionValueTargetE2ETests
{
    private const string Library = """
        module Tc.Cards

        shape Card {
          Number: Integer
        }

        pure Deal(n: Integer): Card
          verify "deal" {
            (2) == Card { Number: 2 }
          }
        {
          return Card { Number: n };
        }
        """;

    private const string Functions = """
        pure Build(): Card
          verify "build" {
            () == Card { Number: 1 }
          }
        {
          return Card { Number: 1 };
        }

        pure Pick(n: Integer): Card
          verify "pick" {
            (2) == Card { Number: 2 }
          }
        {
          return Card { Number: n };
        }
        """;

    private const string UnionBlock = $$"""
        module Tc.Seats

        import Tc.Cards as Cards { Card, Deal }

        {{Functions}}

        union Seat(Card) {
          Idle
          Done

          transitions {
            init Idle
            Park: Idle => Build()
            Choose(n: Integer): Idle => Pick(n)
            Hand(n: Integer): Idle => Cards.Deal(n)
            Branch(n: Integer): Idle => if (n > 0) { Pick(n) } else { Build() }
            Sort(n: Integer): Idle => match n {
              0 => Build()
              _ => Pick(n)
            }
            Finish: Card => Done

            verify "seat" {
              Park(Idle) == Card { Number: 1 }
              Choose(Idle, 4) == Card { Number: 4 }
              Hand(Idle, 5) == Card { Number: 5 }
              Branch(Idle, 3) == Card { Number: 3 }
              Branch(Idle, 0) == Card { Number: 1 }
              Sort(Idle, 0) == Card { Number: 1 }
              Sort(Idle, 6) == Card { Number: 6 }
              Finish(Card { Number: 1 }) == Done
            }
          }
        }
        """;

    private const string FieldMachine = $$"""
        module Tc.Desks

        import Tc.Cards as Cards { Card, Deal }

        {{Functions}}

        union Slot(Card) {
          Empty
          Closed
        }

        shape Desk {
          Spot: Slot
          Seen: Integer

          transitions on Spot {
            init { Spot: Slot.Empty, Seen: 0 }
            Fill: Empty => Build()
            Choose(n: Integer): Empty => Pick(n)
            Hand(n: Integer): Empty => Cards.Deal(n)
            Branch(n: Integer): Empty => if (n > 0) { Pick(n) } else { Build() }
            Close: Card => Slot.Closed

            verify "desk" {
              Fill(Desk { Spot: Slot.Empty, Seen: 0 }) is { Spot: Card { Number: 1 } }
              Choose(Desk { Spot: Slot.Empty, Seen: 0 }, 4) is { Spot: Card { Number: 4 } }
              Hand(Desk { Spot: Slot.Empty, Seen: 0 }, 5) is { Spot: Card { Number: 5 } }
              Branch(Desk { Spot: Slot.Empty, Seen: 0 }, 0) is { Spot: Card { Number: 1 } }
              Close(Desk { Spot: Card { Number: 1 }, Seen: 0 }) is { Spot: Slot.Closed }
            }
          }
        }
        """;

    [Theory]
    [InlineData(UnionBlock)]
    [InlineData(FieldMachine)]
    public void ATargetThatComputesItsValue_IsNoStateName(string source)
    {
        var reported = SemanticAnalyzer.Analyze([TrulicParser.Parse(Library), TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .Select(d => $"{d.Severity} {d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}");

        Assert.Equal([], reported);
    }

    [Fact]
    public void ATargetThatComputesItsValue_CallsTheFunction_OnAUnionsBlock()
    {
        var rows = ListSlotElementGridTests.RunRows([Library, UnionBlock], withActual: true)
            .Where(row => !row.StartsWith("deal", StringComparison.Ordinal)
                          && !row.StartsWith("build", StringComparison.Ordinal)
                          && !row.StartsWith("pick", StringComparison.Ordinal));

        Assert.Equal(
            ["Case1: Pass", "Case2: Pass", "Case3: Pass", "Case4: Pass", "Case5: Pass", "Case6: Pass", "Case7: Pass", "Case8: Pass"],
            rows);
    }

    [Fact]
    public void ATargetThatComputesItsValue_CallsTheFunction_OnAField()
    {
        var rows = ListSlotElementGridTests.RunRows([Library, FieldMachine], withActual: true)
            .Where(row => !row.StartsWith("deal", StringComparison.Ordinal)
                          && !row.StartsWith("build", StringComparison.Ordinal)
                          && !row.StartsWith("pick", StringComparison.Ordinal));

        Assert.Equal(["Case1: Pass", "Case2: Pass", "Case3: Pass", "Case4: Pass", "Case5: Pass"], rows);
    }
}
