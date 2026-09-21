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
            WriteSource("lib.trulic", MutationVariantBenchmarksLib),
            WriteSource("app.trulic", MutationVariantBenchmarksApp),
        };
        var result = MutationBaseline.Run(paths);
        if (!result.IsOk)
            throw new InvalidOperationException($"Sweep corpus is not a green baseline: {result.Error}");
        _baseline = result.Value;

        using var probe = new MutationRunner();
        var report = probe.Run(_baseline, new MutationRunOptions { MaxDegreeOfParallelism = 1 });
        if (report.Variants.Count < 2)
        {
            throw new InvalidOperationException(
                $"Sweep corpus yielded {report.Variants.Count} variant(s); the benchmark needs a multi-variant sweep.");
        }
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

    // Same site catalog as MutationVariantBenchmarks: relational, arithmetic,
    // boolean-connective, rejection, and transition arrows, so the sweep is
    // the K-fold of that per-variant cost rather than a different corpus.
    private const string MutationVariantBenchmarksLib = """
        module Bench.MutationLib

        error TransferError {
          Empty
          Late
        }

        pure Take(amount: Decimal): Decimal
          rejects TransferError
          verify "take" {
            (5.0) == 5.0
            (0.0) rejects TransferError.Empty
          }
        {
          if (amount <= 0.0) {
            reject TransferError.Empty;
          }
          return amount;
        }
        """;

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
            TurnOn() {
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
