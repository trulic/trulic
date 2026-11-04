using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A plain arrow (#744) has no guard, no <c>with</c>, no target payload and
/// no <c>check</c>: <c>Off =&gt; On</c> says all there is to say about it.
/// The mutation step preserves a standalone plain arrow's target. Targets
/// in guarded chains remain mutation candidates. Two plain arrows that share
/// a source are not reordered: the
/// reorder leaves an arrow the compiler already reports never taken
/// (TRULIC2049). A pair with a guard is still reordered.
/// </summary>
public class PlainArrowTests
{
    private static IReadOnlyList<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    private static string Lamp(string reading = "", string rows = "      [Ev.Tick, Ev.Reading(11)] == Broken") => $$"""
        module Test.Plain

        union Ev {
          Tick
          Reading(Level: Integer)
        }

        union Lamp {
          Off
          On
          Broken

          transitions {
            init Off
            Switch: Off => On
            Ev {
              Tick {
                Off => On
                On => Off
                _ => unchanged
              }
              Reading r {
                On => Broken when r.Level > 10
        {{reading}}
                _ => unchanged
              }
            }

            verify "lamp" {
        {{rows}}
            }
          }
        }
        """;

    [Fact]
    public void ThePlainArrowFixture_AnalysesClean()
    {
        Assert.Equal([], Errors(Lamp()).Select(d => $"{d.Code} {d.Location.Line}: {d.Message}"));
    }

    /// <summary>A fact arrow whose target is a value that enters a type case
    /// (#744 with #1241, D8; Codex 4401337120), the result of a function, an
    /// <c>if</c> or a <c>match</c>, or a name the source binds, carries a
    /// payload as <c>Locked(evt.Code)</c> does.</summary>
    private static string Lot(string arrow, string rows = "") => $$"""
        module Test.Value

        shape Chargeback {
          Amount: Integer
        }

        pure Charge(n: Integer): Chargeback
          verify "c" {
            (2) == Chargeback { Amount: 2 }
          }
        {
          return Chargeback { Amount: n };
        }

        union Ev(Chargeback) {
          Captured(Amount: Integer)
          Tick
        }

        union Lot(Chargeback) {
          Empty
          Done

          transitions {
            init Empty
            Ev {
        {{arrow}}
              Captured: _ => unchanged
              Chargeback: _ => unchanged
              Tick: _ => unchanged
            }

            verify "lots" {
              [Ev.Tick] == Empty
        {{rows}}
            }
          }
        }
        """;

    public static TheoryData<string, string, string> ValueTargets => new()
    {
        { "      Captured { Amount: a }: Empty => Charge(a)", "Captured", "      [Ev.Captured(2)] == Chargeback { Amount: 2 }" },
        { "      Captured { Amount: a }: Empty => if (a > 1) { Charge(a) } else { Charge(0) }", "Captured", "      [Ev.Captured(2)] == Chargeback { Amount: 2 }" },
        { "      Captured { Amount: a }: Empty => match a {\n        0 => Charge(1)\n        _ => Charge(a)\n      }", "Captured", "      [Ev.Captured(2)] == Chargeback { Amount: 2 }" },
        { "      Chargeback c: Empty => c", "Chargeback", "      [Chargeback { Amount: 2 }] == Chargeback { Amount: 2 }" },
    };

    private static IReadOnlyList<MutationVariant> Variants(string source)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        return MutationVariantGenerator.Generate(analysis.Modules[0], analysis.Modules);
    }

    [Fact]
    public void APlainArrowsTarget_IsNotSwapped_ACommandsNorAFacts()
    {
        var swaps = Variants(Lamp()).Where(v => v.Op == MutationOp.ArrowTargetSwap).Select(v => v.Original).ToList();

        Assert.Equal(["On => Broken when r.Level > 10"], swaps);
    }

    [Fact]
    public void APlainArmOfAGuardedChain_IsStillSwapped()
    {
        var swaps = Variants(Lamp(reading: "        On => Off")).Where(v => v.Op == MutationOp.ArrowTargetSwap).Select(v => v.Original).ToList();

        Assert.Equal(["On => Broken when r.Level > 10", "On => Off"], swaps);
    }

    [Fact]
    public void APlainPair_IsNotReordered_APairWithAGuardIs()
    {
        var reorders = Variants(Lamp()).Where(v => v.Op == MutationOp.ArrowReorder).Select(v => v.Original).ToList();

        Assert.Equal(["On => Broken when r.Level > 10; _ => unchanged"], reorders);
    }
}
