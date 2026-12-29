using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Config;
using Trulic.Verification;
using Trulic.Verification.Smt;

namespace Trulic.Benchmarks;

/// <summary>
/// Benchmarks for project-wide exploration (<see cref="ProjectExploration.Run"/>),
/// the default exploration pass in <c>trulic compile</c> (#2056, #2066, #2070, #2074, #2084).
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class ProjectExplorationBenchmarks
{
    private VerifyRun _examplesRun = null!;
    private VerifyRun _ordersRun = null!;

    [GlobalSetup]
    public void Setup()
    {
        var examplesDir = Path.Combine(AppContext.BaseDirectory, "examples");
        var exampleFiles = Directory.GetFiles(examplesDir, "*.trulic", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToArray();
        _examplesRun = VerifyRunner.RunFiles(exampleFiles, cacheRoot: null, config: TrulicProjectConfig.Empty, configDirectory: examplesDir);
        _ordersRun = VerifyRunner.RunFiles(
            [Path.Combine(examplesDir, "Orders.trulic")],
            cacheRoot: null,
            config: TrulicProjectConfig.Empty,
            configDirectory: examplesDir);

        if (Explore_Examples_Default1000() == 0)
            throw new InvalidOperationException("ProjectExploration over examples/ produced 0 checks.");
        if (Explore_Orders_Histories() == 0)
            throw new InvalidOperationException("ProjectExploration over Orders.trulic produced 0 checks.");
    }

    [Benchmark(Baseline = true, Description = "ProjectExploration: Orders.trulic (transitions + rules, budget 200)")]
    public int Explore_Orders_Histories() =>
        ProjectExploration.Run(_ordersRun, new ExplorationConfig(Budget: 200, Seed: 42), CancellationToken.None).Count;

    [Benchmark(Description = "ProjectExploration: examples/ (20 modules, default budget 1000)")]
    public int Explore_Examples_Default1000() =>
        ProjectExploration.Run(_examplesRun, new ExplorationConfig(Budget: 1000, Seed: 42), CancellationToken.None).Count;
}
