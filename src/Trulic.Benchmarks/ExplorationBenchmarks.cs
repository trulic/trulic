using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class ExplorationBenchmarks
{
    private BoundModule _module = null!;
    private BoundFunctionDecl _fee = null!;
    private EngineBatch _precompiledBatch = null!;

    [GlobalSetup]
    public void Setup()
    {
        _module = EngineModules.Bind(TrulicParser.Parse("""
            module Bench.Delivery

            pure Fee(amount: Integer, premium: Boolean, day: Integer): Integer {
              return amount >= 10000 && premium && day < 30 ? 5 : 0

              verify "ordinary" { (amount: 0, premium: false, day: 1) == 0 }
            }
            """));
        _fee = _module.DeclarationsOf<BoundFunctionDecl>().Single();
        _precompiledBatch = new EngineBatch(_module, ["Delivery.trulic"]);
        // Warm up the emitted stage once so CompareEngines_10000 measures dual-engine fuzzing throughput.
        var warmup = _precompiledBatch.Run(_fee, new(1, 42, true));
        if (warmup.Checked != 1 || warmup.Trials[0].Engines?.State != Trulic.Verification.ExplorationPolicy.ComparisonState.Agreement)
            throw new InvalidOperationException("Precompiled EngineBatch warmup must agree.");
    }

    [GlobalCleanup]
    public void Cleanup() => _precompiledBatch.Dispose();

    [Benchmark(Baseline = true)]
    public int Independent() => Outcomes(false, 50);

    [Benchmark]
    public int Guided() => Outcomes(true, 50);

    [Benchmark]
    public int Guided_10000() => Outcomes(true, 10_000);

    [Benchmark]
    public int CompareEngines()
    {
        using var batch = new EngineBatch(_module, ["Delivery.trulic"]);
        var search = batch.Run(_fee, new(50, 42));
        if (search.Checked != 50 || search.Trials.Any(t => t.Engines?.State != Trulic.Verification.ExplorationPolicy.ComparisonState.Agreement))
            throw new InvalidOperationException("The engines must agree on all 50 fees.");
        return batch.EmittedCalls;
    }

    [Benchmark]
    public int CompareEngines_10000()
    {
        var search = _precompiledBatch.Run(_fee, new(10_000, 42, true));
        if (search.Checked != 10_000 || search.Trials.Any(t => t.Engines?.State != Trulic.Verification.ExplorationPolicy.ComparisonState.Agreement))
            throw new InvalidOperationException("The engines must agree on all 10,000 fees.");
        return search.Checked;
    }

    private int Outcomes(bool guided, int budget)
    {
        var search = ConjectureSampler.Explore(_fee, _module, new(budget, 42, guided));
        if (search.Checked != budget) throw new InvalidOperationException($"The fee must admit all {budget} inputs.");
        return search.Trials.SelectMany(trial => trial.Taken).Distinct().Count();
    }
}
