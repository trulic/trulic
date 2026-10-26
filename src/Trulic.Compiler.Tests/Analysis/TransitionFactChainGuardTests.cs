using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A fact's arrows are read top down across every member that names its
/// variant (#744, PR 4), so an arrow runs only where no earlier arrow of the
/// variant fired from its state. Its roots are analysed under those earlier
/// guards' negations, as a command's later arrows are: a divisor an earlier
/// member's guard rules out is guarded. An earlier arrow from one state
/// guards nothing for a `_` arrow, which also runs from the others.
/// </summary>
public class TransitionFactChainGuardTests
{
    private static List<Diagnostic> Divisions(string source) =>
        [.. DivisionGuardAnalyzer.Analyze(TrulicParser.Parse(source))];

    private static string Dashboard(string facts) => $$"""
        module Test.FactChains

        union Ping {
          Tick
        }

        shape Dashboard {
          Total: Decimal
          Count: Decimal
          Average: Decimal

          transitions {
            init { Total: 0.0, Count: 0.0, Average: 0.0 }
            handles Ping {
        {{facts}}
            }
          }
        }
        """;

    [Fact]
    public void ALaterMembersArrow_IsGuardedByAnEarlierMembersGuard()
    {
        Assert.Empty(Divisions(Dashboard("""
                  Tick: _ => unchanged when Count == 0.0
                  Tick: _ => with { Average: Total / Count }
            """)));
    }

    [Fact]
    public void ALaterArrowOfOneMember_IsGuardedByItsEarlierGuard()
    {
        Assert.Empty(Divisions(Dashboard("""
                  Tick {
                    _ => unchanged when Count == 0.0
                    _ => with { Average: Total / Count }
                  }
            """)));
    }

    [Fact]
    public void AnEarlierArrowFromOneState_DoesNotGuardAnAnySourceArrow()
    {
        var diagnostic = Assert.Single(Divisions("""
            module Test.FactChains

            union Ping {
              Tick
            }

            union Lamp {
              On
              Off
            }

            shape Panel {
              Status: Lamp
              Total: Decimal
              Count: Decimal

              transitions on Status {
                init { Status: Lamp.Off, Total: 0.0, Count: 0.0 }
                handles Ping {
                  Tick: On => Off when Count == 0.0
                  Tick: _ => unchanged when Total / Count > 1.0
                  Tick: _ => unchanged
                }
              }
            }
            """));
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, diagnostic.Code);
    }

    [Fact]
    public void ACommandsLaterArrow_IsGuardedByItsEarlierGuard()
    {
        Assert.Empty(Divisions("""
            module Test.FactChains

            union St {
              Draft
              Done(Amount: Decimal)
            }

            shape Doc {
              Status: St

              transitions on Status {
                Go(a: Decimal, b: Decimal) {
                  Draft => Draft when b == 0.0
                  Draft => Done(a / b)
                }
              }
            }
            """));
    }
}
