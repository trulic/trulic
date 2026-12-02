using BenchmarkDotNet.Attributes;
using Trulic.Verification.Mutation;

namespace Trulic.Benchmarks;

/// <summary>
/// Whole-sweep mutation benchmark (#1014): the missing measurement
/// <see cref="MutationVariantBenchmarks"/> does not provide. That class
/// times one variant; this class times <see cref="MutationRunner.Run"/>
/// over every variant of a small corpus, at the production default
/// (processor count) and at degree 1, so a thread-budget change has a
/// number to move.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class MutationSweepBenchmarks
{
    private string _tempDir = null!;
    private MutationBaseline _baseline = null!;

    [GlobalSetup]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-bench-mut-sweep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);

        var paths = new[]
        {
            WriteSource("lib.trulic", MutationVariantBenchmarks.LibSource),
            WriteSource("app.trulic", MutationVariantBenchmarksApp),
        };
        var result = MutationBaseline.Run(paths);
        if (!result.IsOk)
            throw new InvalidOperationException($"Sweep corpus is not a green baseline: {result.Error}");
        _baseline = result.Value;

        using var probe = new MutationRunner();
        var report = probe.Run(_baseline, new MutationRunOptions { MaxDegreeOfParallelism = 1 });
        AssertSweep(report);
        AssertSweepRejectsChangedReports(report);
        AssertSweep(probe.Run(_baseline));
    }

    internal static void AssertSweep(MutationRunReport report)
    {
        (string Target, string Operator, MutationVariantOutcome Outcome, int Rows, bool Reached, bool InDenominator)[] expected =
        [
            ("Bench.MutationLib.Take", "GuardDeletion", MutationVariantOutcome.DistinguishedByAnalysis, 0, false, false),
            ("Bench.MutationLib.Take", "RelationalSwap", MutationVariantOutcome.DistinguishedByRowFailure, 3, true, true),
            ("Bench.MutationLib.Take", "RejectionKindSwap", MutationVariantOutcome.DistinguishedByAnalysis, 0, false, false),
            ("Bench.MutationLib.Take", "GuardDeletion", MutationVariantOutcome.DistinguishedByAnalysis, 0, false, false),
            ("Bench.MutationLib.Take", "RelationalSwap", MutationVariantOutcome.DistinguishedByRowFailure, 2, true, true),
            ("Bench.MutationLib.Take", "RejectionKindSwap", MutationVariantOutcome.DistinguishedByAnalysis, 0, false, false),
            ("Bench.MutationApp.Lamp", "CheckOperandDrop", MutationVariantOutcome.Indistinguishable, 1, true, true),
            ("Bench.MutationApp.Lamp", "RelationalSwap", MutationVariantOutcome.Indistinguishable, 1, true, true),
            ("Bench.MutationApp.Lamp", "RejectionKindSwap", MutationVariantOutcome.Indistinguishable, 1, true, true),
            ("Bench.MutationApp.Subtotal", "ArithmeticSwap", MutationVariantOutcome.DistinguishedByRowFailure, 2, true, true),
            ("Bench.MutationApp.Grade", "GuardDeletion", MutationVariantOutcome.DistinguishedByRowFailure, 3, true, true),
            ("Bench.MutationApp.Grade", "RelationalSwap", MutationVariantOutcome.DistinguishedByRowFailure, 3, true, true),
        ];
        if (report.Variants.Count != expected.Length)
            throw new InvalidOperationException($"Sweep corpus needs exactly {expected.Length} variants; found {report.Variants.Count}.");
        if (report.EffectiveOracleSize != 9 || report.RefusedVerifyRowCount != 0)
            throw new InvalidOperationException("Sweep corpus needs nine oracle rows and no refused rows.");

        var loss = MutationOutcomePolicy.MutateMeasurementLoss(
            report.Variants.Count(v => v.Outcome == MutationVariantOutcome.Unassessed),
            report.Variants.Count(v => v.Outcome == MutationVariantOutcome.NoIndependentOracle),
            report.DenominatorSize, report.Variants.Count);
        if (!MutationOutcomePolicy.FoldLoss(loss, true, false, false, false))
            throw new InvalidOperationException("Sweep corpus lost mutation assessment work.");

        foreach (var outcome in Enum.GetValues<MutationVariantOutcome>())
        {
            if (report.Variants.Count(v => v.Outcome == outcome) != expected.Count(v => v.Outcome == outcome))
                throw new InvalidOperationException($"Sweep corpus has an unexpected count for outcome {outcome}.");
        }
        for (var index = 0; index < expected.Length; index++)
        {
            var actual = report.Variants[index];
            var entry = expected[index];
            var variant = typeof(MutationVariantResult).GetProperty(nameof(MutationVariantResult.Variant))!
                .GetValue(actual)!;
            // The compiler's variant type is internal and does not grant this assembly access.
            var target = variant.GetType().GetProperty("TargetFqn")!.GetValue(variant)?.ToString();
            var mutationOperator = variant.GetType().GetProperty("Op")!.GetValue(variant)?.ToString();
            if (target != entry.Target || mutationOperator != entry.Operator || actual.Outcome != entry.Outcome
                || actual.ExecutedRowCount != entry.Rows || actual.SiteReached != entry.Reached
                || actual.CountsInDenominator != entry.InDenominator)
            {
                throw new InvalidOperationException(
                    $"Sweep variant {index}: expected {entry}; received {(target, mutationOperator, actual.Outcome, actual.ExecutedRowCount, actual.SiteReached, actual.CountsInDenominator)}.");
            }
        }
        if (report.DenominatorSize != 8 || report.DistinguishedCount != 5 || report.IndistinguishableCount != 3)
            throw new InvalidOperationException("Sweep report counters disagree with its variants.");
    }

    private static void AssertSweepRejectsChangedReports(MutationRunReport report)
    {
        var cases = new List<(string Name, MutationRunReport Report)>
        {
            ("missing variant", report with { Variants = report.Variants.Take(5).ToArray() }),
            ("extra variant", report with { Variants = report.Variants.Append(report.Variants[0]).ToArray() }),
            ("lost oracle row", report with { EffectiveOracleSize = report.EffectiveOracleSize - 1 }),
            ("refused oracle row", report with { RefusedVerifyRowCount = 1 }),
            ("denominator drift", ReplaceVariant(report, 0,
                variant => variant with { CountsInDenominator = !variant.CountsInDenominator })),
        };
        foreach (var outcome in Enum.GetValues<MutationVariantOutcome>())
        {
            if (outcome != report.Variants[0].Outcome)
                cases.Add(($"changed outcome {outcome}", ReplaceVariant(report, 0,
                    variant => variant with { Outcome = outcome })));
        }
        for (var index = 0; index < report.Variants.Count; index++)
        {
            cases.Add(($"changed row count at variant {index}", ReplaceVariant(report, index,
                variant => variant with { ExecutedRowCount = variant.ExecutedRowCount + 1 })));
            cases.Add(($"changed site reach at variant {index}", ReplaceVariant(report, index,
                variant => variant with { SiteReached = !variant.SiteReached })));
        }
        var swapped = ReplaceVariant(report, 1,
            variant => variant with { Outcome = MutationVariantOutcome.Indistinguishable });
        cases.Add(("swapped outcomes with unchanged counts", ReplaceVariant(swapped, 6,
            variant => variant with { Outcome = MutationVariantOutcome.DistinguishedByRowFailure })));
        var swappedIdentities = ReplaceVariant(report, 0, _ => report.Variants[5]);
        cases.Add(("swapped identities with unchanged states", ReplaceVariant(swappedIdentities, 5,
            _ => report.Variants[0])));

        foreach (var (name, changed) in cases)
        {
            var rejected = false;
            try { AssertSweep(changed); }
            catch (InvalidOperationException) { rejected = true; }
            if (!rejected)
                throw new InvalidOperationException($"Sweep validation accepted {name}.");
        }
    }

    private static MutationRunReport ReplaceVariant(
        MutationRunReport report, int index, Func<MutationVariantResult, MutationVariantResult> change)
    {
        var variants = report.Variants.ToArray();
        variants[index] = change(variants[index]);
        return report with { Variants = variants };
    }

    [GlobalCleanup]
    public void Cleanup() => BenchmarkHelpers.DeleteDirectoryBestEffort(_tempDir);

    [Benchmark(Baseline = true, Description = "MutationRunner.Run: full sweep, degree 1")]
    public int Sweep_Serial()
    {
        using var runner = new MutationRunner();
        var report = runner.Run(_baseline, new MutationRunOptions { MaxDegreeOfParallelism = 1 });
        return report.Variants.Count;
    }

    [Benchmark(Description = "MutationRunner.Run: full sweep, default degree")]
    public int Sweep_DefaultParallel()
    {
        using var runner = new MutationRunner();
        var report = runner.Run(_baseline);
        return report.Variants.Count;
    }

    private string WriteSource(string fileName, string source)
    {
        var path = Path.Combine(_tempDir, fileName);
        File.WriteAllText(path, source);
        return path;
    }

    // Keep this corpus aligned with MutationVariantBenchmarks.
    private const string MutationVariantBenchmarksApp = """
        module Bench.MutationApp

        import Bench.MutationLib

        union LampState {
          On
          Off
        }

        error LampError {
          TooBright(Level: Integer)
          TooDim(Level: Integer)
        }

        shape Lamp {
          State: LampState
          Level: Integer
          check Level <= 100 rejects LampError.TooBright(Level)

          example Dim {
            State: LampState.Off
            Level: 10
          }

          transitions on State {
            TurnOn {
              Off => On
            }

            verify "turns on" {
              TurnOn(Lamp.Dim) is { State: LampState.On }
            }
          }
        }

        pure Subtotal(a: Integer, b: Integer): Integer
          verify "adds" {
            (2, 3) == 5
            (10, 0) == 10
          }
        {
          return a + b;
        }

        pure Grade(n: Integer): Integer
          verify "graded" {
            (5) == 0
            (20) == 1
            (10) == 1
          }
        {
          if (n < 10) {
            return 0;
          }
          return 1;
        }
        """;
}
