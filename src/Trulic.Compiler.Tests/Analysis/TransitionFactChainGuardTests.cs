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
            Ping {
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
                Ping {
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

    private static string Meter(string facts) => $$"""
        module Test.FactChains

        union Ev {
          Reading(First: Decimal, Second: Decimal)
        }

        shape Meter {
          Total: Decimal
          Count: Decimal
          Average: Decimal

          transitions {
            init { Total: 0.0, Count: 0.0, Average: 0.0 }
            Ev {
        {{facts}}
            }
          }
        }
        """;

    /// <summary>
    /// An earlier member's guard reads the fact through that member's names
    /// (#744; Codex 4397704914 on d6450973). A later member that binds the
    /// same names to other fields reads it through its own: `a == 0.0` over
    /// `First` rules out a zero `First`, which the later member calls `b`,
    /// and says nothing of its `a`, which is `Second`.
    /// </summary>
    [Fact]
    public void AnEarlierMembersGuard_IsReadThroughTheLaterMembersNames()
    {
        var diagnostic = Assert.Single(Divisions(Meter("""
                  Reading { First: a, Second: b }: _ => unchanged when a == 0.0
                  Reading { First: b, Second: a }: _ => with { Average: 1.0 / a }
            """)));
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, diagnostic.Code);
        Assert.Empty(Divisions(Meter("""
                  Reading { First: a, Second: b }: _ => unchanged when a == 0.0
                  Reading { First: b, Second: a }: _ => with { Average: 1.0 / b }
            """)));
    }

    /// <summary>
    /// A whole binding and a field binder name one path into the fact, so a
    /// guard over <c>r.First</c> guards the later member's <c>x</c>, and one
    /// over <c>r.Second</c> does not.
    /// </summary>
    [Fact]
    public void AnEarlierGuard_FollowsThePathItsNameReads()
    {
        Assert.Empty(Divisions(Meter("""
                  Reading r: _ => unchanged when r.First == 0.0
                  Reading { First: x, Second: _ }: _ => with { Average: 1.0 / x }
            """)));
        var diagnostic = Assert.Single(Divisions(Meter("""
                  Reading r: _ => unchanged when r.Second == 0.0
                  Reading { First: x, Second: _ }: _ => with { Average: 1.0 / x }
            """)));
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, diagnostic.Code);
    }

    /// <summary>
    /// A command's arrows from one state may bind its payload in different
    /// shapes too: the earlier guard is read through the later source's names.
    /// </summary>
    [Fact]
    public void ACommandsEarlierSourceGuard_IsReadThroughTheLaterSourcesNames()
    {
        string Gauge(string divisor) => $$"""
            module Test.FactChains

            union Gauge {
              Off
              Two(First: Decimal, Second: Decimal)

              transitions {
                init Off
                Go {
                  Two { First: a, Second: b } => Off when a == 0.0
                  Two { First: b, Second: a } => Two { First: 1.0 / {{divisor}}, Second: 1.0 }
                }
              }
            }
            """;
        var diagnostic = Assert.Single(Divisions(Gauge("a")));
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, diagnostic.Code);
        Assert.Empty(Divisions(Gauge("b")));
    }
}
