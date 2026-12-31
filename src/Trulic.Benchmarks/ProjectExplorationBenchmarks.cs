using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Config;
using Trulic.Verification;
using Trulic.Verification.Smt;

namespace Trulic.Benchmarks;

/// <summary>
/// Benchmarks for project-wide exploration (<see cref="ProjectExploration.RunProject"/>),
/// the default exploration pass in <c>trulic compile</c> (#2056, #2066, #2070, #2074, #2084, #2105).
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class ProjectExplorationBenchmarks
{
    private VerifyRun _examplesRun = null!;
    private VerifyRun _ordersRun = null!;
    private VerifyRun _lockRun = null!;
    private VerifyRun _quorumRun = null!;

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

        _lockRun = Machine("Lock", "First", "Second");
        _quorumRun = Machine("Quorum", [.. Enumerable.Range(1, 14).Select(i => "Member" + i)]);

        if (Explore_Examples_Default1000() == 0)
            throw new InvalidOperationException("ProjectExploration over examples/ produced 0 checks.");
        if (Explore_Orders_Histories() == 0)
            throw new InvalidOperationException("ProjectExploration over Orders.trulic produced 0 checks.");
        if (Explore_Lock() != 1 || Explore_Quorum() != 1)
            throw new InvalidOperationException("ProjectExploration must check each machine.");
    }

    // A door that opens after every approval. Each approval doubles the number of states.
    private static VerifyRun Machine(string name, params string[] approvals) => VerifyRunner.RunParsed(
        [ParsedSource.Parse(name + ".trulic", $$"""
            module Bench.{{name}}
            union DoorState { Locked, Open }
            error DoorError { Missing }
            shape Door {
              State: DoorState
              {{string.Join("\n  ", approvals.Select(a => a + ": Boolean"))}}
              transitions on State {
                init { State: Locked, {{string.Join(", ", approvals.Select(a => a + ": false"))}} }
                {{string.Join("\n    ", approvals.Select(a => $"Approve{a}: Locked => unchanged with {{ {a}: true }}"))}}
                Unlock: Locked => Open check {{string.Join(" && ", approvals)}} rejects DoorError.Missing
              }
            }
            """)], null, null, null, null, default, execute: false);

    [Benchmark(Baseline = true, Description = "ProjectExploration: Orders.trulic (transitions + rules, budget 200)")]
    public int Explore_Orders_Histories() =>
        ProjectExploration.RunProject(_ordersRun, new ExplorationConfig(Budget: 200, Seed: 42), CancellationToken.None).Count;

    [Benchmark(Description = "ProjectExploration: examples/ (20 modules, default budget 1000)")]
    public int Explore_Examples_Default1000() =>
        ProjectExploration.RunProject(_examplesRun, new ExplorationConfig(Budget: 1000, Seed: 42), CancellationToken.None).Count;

    [Benchmark(Description = "ProjectExploration: a lock with 2 approvals")]
    public int Explore_Lock() =>
        ProjectExploration.RunProject(_lockRun, new ExplorationConfig(Budget: 1000, Seed: 42), CancellationToken.None).Count;

    [Benchmark(Description = "ProjectExploration: a lock with 14 approvals")]
    public int Explore_Quorum() =>
        ProjectExploration.RunProject(_quorumRun, new ExplorationConfig(Budget: 1000, Seed: 42), CancellationToken.None).Count;
}
