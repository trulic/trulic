using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Spectre.Console.Cli;
using Trulic.Cli;
using Trulic.Runtime;
using Trulic.Verification;
using Trulic.Verification.Smt;

namespace Trulic.Benchmarks;

[ShortRunJob]
public class VerificationWorkBenchmarks
{
    private string _root = null!;

    [GlobalSetup]
    public void Setup()
    {
        _root = Directory.CreateTempSubdirectory("trulic-overlap-").FullName;
        File.WriteAllText(Path.Combine(_root, "Fee.trulic"), """
            module Bench.Shipping

            pure Fee(kg: Integer): Integer {
              return kg > 20 ? 12 : 5

              verify "rates" {
                (10) == 5
                (20) == 5
                (30) == 12
              }
              verify "standard" forall (kg) where kg <= 20 {
                (kg) == 5
              }
              verify "upper limit" forall (kg) {
                (kg) <= 12
              }
            }
            """);
    }

    [GlobalCleanup]
    public void Cleanup() => BenchmarkHelpers.DeleteDirectoryBestEffort(_root);

    [Benchmark]
    public void OverlappingClaims()
    {
        using var counters = new Counters();
        var run = VerifyRunner.Run(_root);
        if (run.Results.Count != 5 || run.Results.Any(r => r.State != VerificationState.Verified)
            || counters.Total("project.rows") != 3 || counters.Total("project.csharp") != 3
            || counters.Total("project.proofCheck.exampleOverlap") != 3
            || counters.Total("project.proofCheck.repeat") == 0 || counters.Total("project.query") != 2)
            throw new InvalidOperationException(JsonSerializer.Serialize(counters.Counts));
    }

    internal static async Task<int> MeasureAsync()
    {
        var app = new CommandApp();
        app.Configure(CliApp.Configure);
        using var counters = new Counters();
        var allocated = GC.GetTotalAllocatedBytes(true);
        var timer = Stopwatch.StartNew();
        var exit = await app.RunAsync(CliApp.Arguments(["compile"])).ConfigureAwait(false);
        timer.Stop();
        var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
        await Console.Error.WriteLineAsync(JsonSerializer.Serialize(new
        {
            exit, elapsedMs = timer.ElapsedMilliseconds, allocatedBytes = bytes,
            work = new SortedDictionary<string, int>(counters.Counts, StringComparer.Ordinal),
        })).ConfigureAwait(false);
        return exit;
    }

    private sealed class Counters : VerificationWork, IDisposable
    {
        private readonly AsyncLocal<string?> _phase = new();
        private readonly ConcurrentDictionary<(string Phase, string Function, object Argument), int> _seen = new();
        private readonly VerificationWork? _previous = Current.Value;

        public Counters() => Current.Value = this;

        public ConcurrentDictionary<string, int> Counts { get; } = new(StringComparer.Ordinal);

        public int Total(string key) => Counts.GetValueOrDefault(key);

        public void Dispose() => Current.Value = _previous;

        internal override IDisposable Scope(string phase)
        {
            var previous = _phase.Value;
            _phase.Value = previous is null ? phase : previous + "." + phase;
            if (phase == "project") _seen.Clear();
            return new Restore(() => _phase.Value = previous);
        }

        private sealed class Restore(Action restore) : IDisposable
        {
            public void Dispose() => restore();
        }

        internal override void Count(string operation, int count = 1) =>
            Counts.AddOrUpdate((_phase.Value ?? "build") + "." + operation, count, (_, n) => n + count);

        internal override Action<object?[]> StartComparison()
        {
            // One set per original/variant pair. Only count tuples with exact structural equality.
            var seen = new Hashtable(StructuralComparisons.StructuralEqualityComparer);
            return tuple =>
            {
                Count("pairs");
                if (tuple.Any(value => value is not (BigInteger or long or bool or string or Rational or decimal
                    or ConjectureSampler.VariantValue { Payload: null }))) return;
                var key = tuple.Select(value => value is decimal d ? decimal.GetBits(d) : value).ToArray();
                Count("scalarPairs");
                if (seen.ContainsKey(key)) Count("repeatPairs");
                else seen.Add(key, null);
            };
        }

        internal override void Call(string function, object?[] arguments, int capabilityCount, bool evaluator)
        {
            var phase = _phase.Value ?? "build";
            if (function.StartsWith("check:", StringComparison.Ordinal))
            {
                Count("check");
                return;
            }
            var interpreted = evaluator || phase is "mutation.parity" or "mutation.parity.trace" or "mutation.variant";
            Count(interpreted ? "evaluator" : "csharp");
            // Restrict overlap to exact, single scalar inputs in one project. Variant identity and
            // capability state are unavailable here. A repeat is a candidate, never permission to skip.
            if (phase is not ("project" or "project.sample" or "project.proofCheck" or "mutation.parity")
                || capabilityCount != 0 || arguments is not [long or bool or string])
                return;
            Count("scalar");
            if (!_seen.TryAdd((phase, function, arguments[0]!), 0)) Count("repeat");
            else if (phase != "project" && _seen.ContainsKey(("project", function, arguments[0]!)))
                Count("exampleOverlap");
        }
    }
}
