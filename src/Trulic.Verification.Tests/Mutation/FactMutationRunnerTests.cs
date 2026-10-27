using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// Facts (#744, PR 4) through the real mutation runner. A fact's arrows are
/// edited like a transition's (a swapped target, a dropped or negated guard,
/// a reordered chain; a plain arrow outside a guarded chain keeps its target) and its
/// <c>with</c> values and the block's <c>init { … }</c> values like any
/// expression, and the rows that fold fact sequences tell every edit apart.
/// </summary>
public sealed class FactMutationRunnerTests : IDisposable
{
    private readonly string _tempDir;

    public FactMutationRunnerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-factmut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private MutationRunReport Run(string source)
    {
        var path = Path.Combine(_tempDir, "facts.trulic");
        File.WriteAllText(path, source);
        var baseline = MutationBaseline.Run([path]);
        Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");
        using var runner = new MutationRunner();
        return runner.Run(baseline.Value);
    }

    private const string Lamp = """
        module Probe.FactMutation

        union PowerEvent {
          Surge(Volts: Integer)
          Restored
        }

        union Lamp {
          Off
          On
          Broken

          transitions {
            init Off
            Toggle {
              Off => On
              On => Off
            }
            handles PowerEvent {
              Surge(s) {
                On => Broken when s.Volts > 100
                _ => On
              }
              Restored {
                Broken => Off
                _ => unchanged
              }
            }

            verify "toggle" {
              Toggle(Off) == On
              Toggle(On) == Off
            }
            verify "power" {
              [PowerEvent.Surge(5)] == On
              [PowerEvent.Surge(5), PowerEvent.Surge(100)] == On
              [PowerEvent.Surge(5), PowerEvent.Surge(200)] == Broken
              [PowerEvent.Surge(5), PowerEvent.Surge(200), PowerEvent.Restored] == Off
              [PowerEvent.Surge(5), PowerEvent.Restored] == On
            }
          }
        }
        """;

    [Fact]
    public void AFactsArrows_AreEditedLikeATransitions_AndItsRowsTellThemApart()
    {
        var report = Run(Lamp);

        var arrowEdits = report.Variants
            .Where(v => v.Variant.Op is MutationOp.ArrowTargetSwap or MutationOp.ArrowGuardEdit
                or MutationOp.ArrowReorder)
            .ToList();
        // In run order, by where each edit starts: a reorder at its first
        // arrow, a target swap at the target. Swapping Surge's On => Broken
        // to On => Off leaves an arrow into Off that no row ends in, so the
        // analysis tells it apart (TRULIC3001: a fact owes a row for each
        // distinct target) before a row runs. Surge's `_ => On` is plain but
        // an arm of its guarded chain, so its target is stepped. Toggle's and
        // Restored's arrows are plain: no target is stepped and no pair of
        // them is reordered.
        Assert.Equal(
            """
            ArrowReorder On => Broken when s.Volts > 100; _ => On -> _ => On; On => Broken when s.Volts > 100: DistinguishedByRowFailure
            ArrowTargetSwap On => Broken when s.Volts > 100 -> On => Off when s.Volts > 100: DistinguishedByAnalysis
            ArrowGuardEdit On => Broken when s.Volts > 100 -> On => Broken: DistinguishedByRowFailure
            ArrowGuardEdit when s.Volts > 100 -> when !(s.Volts > 100): DistinguishedByRowFailure
            ArrowTargetSwap _ => On -> _ => Broken: DistinguishedByRowFailure
            """,
            string.Join("\n", arrowEdits.Select(v => $"{v.Variant.Op} {v.Variant.Original} -> {v.Variant.Replacement}: {v.Outcome}")),
            ignoreLineEndingDifferences: true);
        Assert.Equal(0, report.IndistinguishableCount);
    }

    private const string Counter = """
        module Probe.FactMutation

        union CounterEvent {
          Visited
        }

        shape Counter {
          Visits: Integer

          transitions {
            init { Visits: 0 }
            handles CounterEvent {
              Visited: _ => with { Visits: Visits + 1 }
            }

            verify "visits" {
              [CounterEvent.Visited] is { Visits: 1 }
              [CounterEvent.Visited, CounterEvent.Visited] is { Visits: 2 }
            }
          }
        }
        """;

    [Fact]
    public void AFactsWithValue_AndTheRecordSeed_AreMutated_AndKilledByTheRows()
    {
        var report = Run(Counter);

        var swap = Assert.Single(report.Variants, v => v.Variant.Op == MutationOp.ArithmeticSwap);
        Assert.Equal("+", swap.Variant.Original);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, swap.Outcome);
        Assert.NotEmpty(report.Variants);
        Assert.Equal(0, report.IndistinguishableCount);
    }
}
