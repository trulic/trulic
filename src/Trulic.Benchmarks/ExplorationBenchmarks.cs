using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;

namespace Trulic.Benchmarks;

[ShortRunJob]
public class ExplorationBenchmarks
{
    private BoundModule _module = null!;
    private BoundFunctionDecl _fee = null!;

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
    }

    [Benchmark(Baseline = true)]
    public int Independent() => Outcomes(false);

    [Benchmark]
    public int Guided() => Outcomes(true);

    [Benchmark]
    public int CompareEngines()
    {
        using var batch = new EngineBatch(_module, ["Delivery.trulic"]);
        var search = batch.Run(_fee, new(50, 42));
        if (search.Checked != 50 || search.Trials.Any(t => t.Engines?.State != Trulic.Verification.ExplorationPolicy.ComparisonState.Agreement))
            throw new InvalidOperationException("The engines must agree on all 50 fees.");
        return batch.EmittedCalls;
    }

    private int Outcomes(bool guided)
    {
        var search = ConjectureSampler.Explore(_fee, _module, new(50, 42, guided));
        if (search.Checked != 50) throw new InvalidOperationException("The fee must admit all 50 inputs.");
        return search.Trials.SelectMany(trial => trial.Taken).Distinct().Count();
    }
}
