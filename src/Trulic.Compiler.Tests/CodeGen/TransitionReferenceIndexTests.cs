using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The reference index (<c>docs.json</c>'s <c>referenceIndex</c>) over a
/// transitions block's patterns (#744 with #1241, D8 and D16; Codex
/// 4399744373 on 0718aca0, swept as a class): a type a union lists as a type
/// case, a transition's parameter type, a type case a fact's head or an
/// arrow's source names, with its type arguments, and the union that heads a
/// fact group each reference their declaring module. A decorating block in
/// another module than its union references what it writes, and not what
/// the arrows it takes from the union write: those are the union's module's.
/// </summary>
public class TransitionReferenceIndexTests
{
    private const string Types = """
        module Cm.Types

        error MoneyError {
          Negative
        }

        type Money: Integer
          check value >= 0 rejects MoneyError.Negative

        shape Chargeback {
          Amount: Integer
        }

        shape Ticket {
          Id: Integer
        }
        """;

    private const string Events = """
        module Cm.Events

        import Cm.Types { Chargeback, Money }

        union Ev(Chargeback, List<Money>) {
          Captured(Amount: Integer)
          Tick
        }
        """;

    private const string Lots = """
        module Cm.Lots

        import Cm.Types { Chargeback, Ticket }

        union Lot(Chargeback, Ticket) {
          Empty
          Parked(Until: Integer)
          Done

          transitions {
            init Empty
            Park(n: Integer): Empty => Parked(n)
            Hand(given: Chargeback): Empty => given
            Leave {
              Parked { Until: u } => Done when u > 0
              Chargeback c => Empty
              Ticket t => Empty
              Parked => Empty
            }

            verify "lots" {
              Park(Empty, 3) == Parked(3)
              Leave(Parked(3)) == Done
              Leave(Parked(0)) == Empty
            }
          }
        }
        """;

    private const string Desk = """
        module Cm.Desk

        import Cm.Types { Chargeback, Money }
        import Cm.Events { Ev }
        import Cm.Lots { Lot }

        shape Desk {
          Spot: Lot
          Seen: Integer

          transitions on Spot {
            init { Spot: Lot.Empty, Seen: 0 }
            Leave
              with { Seen: Seen + 1 }
            Ev {
              Captured { Amount: a }: Parked { Until: u } => with { Seen: Seen + a + u }
              Captured: _ => unchanged
              Chargeback { Amount: k }: Chargeback held => with { Seen: Seen + k + held.Amount }
              Chargeback: _ => unchanged
              List<Money> xs: _ => unchanged
              Tick: _ => unchanged
            }

            verify "desk" {
              Leave(Desk { Spot: Lot.Parked(3), Seen: 0 }) is { Spot: Lot.Done, Seen: 1 }
              [Chargeback { Amount: 2 }] from Chargeback { Amount: 1 } is { Seen: 3 }
              [Ev.Captured(2)] from Lot.Parked(1) is { Spot: Lot.Parked(1), Seen: 3 }
            }
          }
        }
        """;

    private static readonly string[] Expected =
    [
        "Cm.Events.Ev <- Cm.Desk",
        "Cm.Lots.Lot <- Cm.Desk",
        "Cm.Types.Chargeback <- Cm.Desk, Cm.Events, Cm.Lots",
        "Cm.Types.Money <- Cm.Desk, Cm.Events",
        "Cm.Types.Ticket <- Cm.Lots",
    ];

    private static string[] Edges(IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules) =>
        [.. CrossModuleGraph.Build(modules).Select(edge => $"{edge.Module}.{edge.Name} <- {string.Join(", ", edge.ReferencedBy)}")];

    /// <summary>Over the modules as written, which the docs build reads.</summary>
    [Fact]
    public void ATransitionsBlocksPatternsAndParameters_ReferenceTheirTypes()
    {
        var modules = new[] { Types, Events, Lots, Desk }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        Assert.Equal(Expected, Edges(modules));
    }

    /// <summary>Over the modules analysis hands on, where the decorating
    /// block holds the transitions and arrows it takes from its union: those
    /// are the union's module's references, not the block's.</summary>
    [Fact]
    public void ADecoratingBlock_ReferencesWhatItWrites_NotWhatItTakesFromItsUnion()
    {
        var analysis = SemanticAnalyzer.Analyze([.. new[] { Types, Events, Lots, Desk }.Select(TrulicParser.Parse)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        Assert.Equal(Expected, Edges(analysis.Modules));
    }
}
