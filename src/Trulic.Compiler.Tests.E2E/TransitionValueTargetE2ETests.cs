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

    /// <summary>
    /// The computed targets the emitter's rewrite did not reach (#744;
    /// Codex 4406570139 sweep): a call through a value receiver
    /// (<c>n.ToCard()</c>, the UFCS spelling of <c>ToCard(n)</c>) and a
    /// UFCS call inside an arithmetic, an index or a member read. Each reached
    /// the host as <c>n.ToCard()</c>, a member the host's <c>long</c> does
    /// not have (TRULIC0001). A target that is not a state's spelling takes
    /// the rewrite whole, as a <c>with</c> value does.
    /// </summary>
    private const string ReceiverCalls = """
        module Tc.Receivers

        shape Card {
          Number: Integer
        }

        shape Hand {
          Top: Card
        }

        pure ToCard(n: Integer): Card
          verify "to card" {
            (2) == Card { Number: 2 }
          }
        {
          return Card { Number: n };
        }

        pure Twice(n: Integer): Integer
          verify "twice" {
            (2) == 4
          }
        {
          return n * 2;
        }

        pure Bump(c: Card): Card
          verify "bump" {
            (Card { Number: 1 }) == Card { Number: 2 }
          }
        {
          return Card { Number: c.Number + 1 };
        }

        union Seat(Card, Integer) {
          Idle
          Done

          transitions {
            init Idle
            Deal(n: Integer): Idle => n.ToCard()
            Sum(n: Integer): Idle => (n.Twice() + 1)
            At(xs: List<Integer>, n: Integer): Idle => xs[n.Twice()]
            Top(h: Hand): Idle => h.Top.Bump()
            Read(h: Hand): Idle => h.Top.Bump().Number
            Pick(n: Integer): Idle => match n {
              0 => n.ToCard()
              _ => n.Twice().ToCard()
            }
            Finish: Card => Done

            verify "seat" {
              Deal(Idle, 4) == Card { Number: 4 }
              Sum(Idle, 3) == 7
              At(Idle, [5, 6, 7], 1) == 7
              Top(Idle, Hand { Top: Card { Number: 8 } }) == Card { Number: 9 }
              Read(Idle, Hand { Top: Card { Number: 8 } }) == 9
              Pick(Idle, 0) == Card { Number: 0 }
              Pick(Idle, 3) == Card { Number: 6 }
              Finish(Card { Number: 1 }) == Done
            }
          }
        }
        """;

    private const string ReceiverField = """
        module Tc.ReceiverDesk

        shape Card {
          Number: Integer
        }

        pure ToCard(n: Integer): Card
          verify "to card" {
            (2) == Card { Number: 2 }
          }
        {
          return Card { Number: n };
        }

        union Slot(Card) {
          Empty
          Closed
        }

        union Ev {
          Dealt(N: Integer)
        }

        shape Desk {
          Spot: Slot
          Seen: Integer

          transitions on Spot {
            init { Spot: Slot.Empty, Seen: 0 }
            Deal(n: Integer): Empty => n.ToCard()
            Close: Card => Slot.Closed
            Ev {
              Dealt d: Empty => d.N.ToCard()
              Dealt: _ => unchanged
            }

            verify "desk" {
              Deal(Desk { Spot: Slot.Empty, Seen: 0 }, 4) is { Spot: Card { Number: 4 } }
              Close(Desk { Spot: Card { Number: 1 }, Seen: 0 }) is { Spot: Slot.Closed }
              [Ev.Dealt { N: 5 }] is { Spot: Card { Number: 5 } }
            }
          }
        }
        """;

    [Fact]
    public void ATargetThatCallsThroughAReceiver_CallsTheFunction_OnAUnionsBlock()
    {
        var rows = ListSlotElementGridTests.RunRows([ReceiverCalls], withActual: true)
            .Where(row => row.StartsWith("Case", StringComparison.Ordinal));

        Assert.Equal(
            ["Case1: Pass", "Case2: Pass", "Case3: Pass", "Case4: Pass", "Case5: Pass", "Case6: Pass", "Case7: Pass", "Case8: Pass"],
            rows);
    }

    [Fact]
    public void ATargetThatCallsThroughAReceiver_CallsTheFunction_OnAFieldAndAFact()
    {
        var rows = ListSlotElementGridTests.RunRows([ReceiverField], withActual: true)
            .Where(row => row.StartsWith("Case", StringComparison.Ordinal));

        Assert.Equal(["Case1: Pass", "Case2: Pass", "Case3: Pass"], rows);
    }

    /// <summary>
    /// A computed target that calls a function needing a capability the
    /// block holds is emitted with the capability passed, on a union's own
    /// block and through a receiver (#744; Codex 4406570139): the refusal
    /// for a block that lacks it does not reach this program.
    /// </summary>
    [Fact]
    public void ATargetThatCallsAContextualFunction_TheBlockHolds_PassesTheCapability()
    {
        const string source = """
            module Tc.Stamped

            shape Card {
              Number: Integer
            }

            contextual Stamp(n: Integer): Card
              using [Moment]
              verify "stamp" {
                (2) == Card { Number: 2 }
              }
            {
              return Card { Number: n };
            }

            union Seat(Card) {
              Idle
              Done

              transitions {
                using [Moment]
                init Idle
                Park(n: Integer): Idle => Stamp(n)
                Mark(n: Integer): Idle => n.Stamp()
                Finish: Card => Done

                verify "seat" {
                  Park(Idle, 3) == Card { Number: 3 }
                  Mark(Idle, 4) == Card { Number: 4 }
                  Finish(Card { Number: 1 }) == Done
                }
              }
            }
            """;

        var rows = ListSlotElementGridTests.RunRows([source], withActual: true)
            .Where(row => row.StartsWith("Case", StringComparison.Ordinal));

        Assert.Equal(["Case1: Pass", "Case2: Pass", "Case3: Pass"], rows);
    }

    /// <summary>A module whose function shares a state's name.</summary>
    private const string Twice = """
        module Tc.Twice

        pure Held(n: Integer): Integer
          verify "held" {
            (1) == 2
          }
        {
          return n * 2;
        }
        """;

    /// <summary>
    /// A target whose head names a state while a function of that name is in
    /// scope, local or imported, builds the state, as the rewriter and the
    /// emitter read it, on a union with a type case of the function's result
    /// too (#744; Codex 4408041126): the typed table read the head as the
    /// function's, so the target entered the type case and the emitter
    /// lowered a call the rewriter had left unqualified (CS0103, "The name
    /// 'Held' does not exist"). A rejecting function made it TRULIC2141.
    /// A call through the module's qualifier is the function's, whose value
    /// enters the type case (CS0234 before: the head was emitted as a state
    /// under the module's namespace), through an import's qualifier or the
    /// module's own name.
    /// </summary>
    [Theory]
    [InlineData("", "pure Held(n: Integer): Integer\n  verify \"held\" {\n    (1) == 2\n  }\n{\n  return n * 2;\n}", "(Integer)", "Held(3)", "State.Held(3)")]
    [InlineData("import Tc.Twice { Held }", "", "(Integer)", "Held(3)", "State.Held(3)")]
    [InlineData("import Tc.Twice as Lib", "", "(Integer)", "Lib.Held(3)", "6")]
    [InlineData("", "pure Held(n: Integer): Integer\n  verify \"held\" {\n    (1) == 2\n  }\n{\n  return n * 2;\n}", "(Integer)", "Tc.Clash.Held(3)", "6")]
    [InlineData("", "error HoldError {\n  Bad\n}\n\npure Held(n: Integer): Integer\n  rejects HoldError\n  check n >= 0 rejects HoldError.Bad\n  verify \"held\" {\n    (1) == 1\n    (-1) rejects HoldError.Bad\n  }\n{\n  return n;\n}", "", "Held(3)", "State.Held(3)")]
    public void ATargetNamingAStateLikeAFunction_BuildsTheState_AndAModuleQualifiedCallCallsIt(
        string import, string declarations, string cases, string target, string expected)
    {
        var source = $$"""
            module Tc.Clash

            {{import}}

            {{declarations}}

            union State{{cases}} {
              Idle
              Held(N: Integer)
              Done

              transitions {
                init Idle
                Go: Idle => {{target}}
                Finish: Held => Done

                verify "s" {
                  Go(Idle) == {{expected}}
                  Finish(State.Held(1)) == Done
                }
              }
            }
            """;

        // Every row passes: the block's two and each function's own.
        var rows = ListSlotElementGridTests.RunRows([Twice, source], withActual: true);

        Assert.Contains("Case1: Pass", rows);
        Assert.Contains("Case2: Pass", rows);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }
    /// <summary>
    /// A verify row's value that calls a function named like a case of the
    /// union it returns is the function's call (#744; Codex 4408706838 sweep),
    /// as the body and the proof tier read it (probe 763): the manifest
    /// left the call bare where a visible case shares the name, so the row
    /// named nothing in the manifest's class and the host refused it
    /// (TRULIC0001, "The name 'Held' does not exist in the current
    /// context"), on main too. Each row passes only if the call is the
    /// function's; read as the case it would fail. A transition's target of
    /// that spelling builds the state.
    /// </summary>
    [Theory]
    [InlineData("""
        module Tc.Rows

        union Choice {
          Empty
          Held(N: Integer)
          Other(N: Integer)
        }

        pure Held(n: Integer): Choice
          verify "h" {
            (1) == Choice.Other(1)
          }
        {
          return Choice.Other(n);
        }

        pure Wrap(n: Integer): Choice
          verify "w" {
            (1) == Held(1)
          }
        {
          return Held(n);
        }
        """)]
    [InlineData("""
        module Tc.Rows

        pure Hold(n: Integer): Room
          verify "h" {
            (1) == Room.Hold(2)
          }
        {
          return Room.Hold(n + 1);
        }

        union Room {
          Free
          Hold(Until: Integer)

          transitions {
            init Free
            Park(n: Integer): Free => Hold(n)
            Leave: Hold => Free

            verify "v" {
              Park(Free, 1) == Hold(0)
              Leave(Room.Hold(2)) == Free
            }
          }
        }
        """)]
    public void ARowCallingAFunctionNamedLikeACase_CallsTheFunction(string source)
    {
        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);

        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }
}
