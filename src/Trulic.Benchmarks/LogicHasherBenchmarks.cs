using System.Text;
using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

/// <summary>
/// Scaling guard for <see cref="LogicHasher.ComputeTargetHashes"/> (#362).
/// <para>
/// The transitive Logic Hash runs once per project emit, on every source
/// generator invocation — i.e. every keystroke in the IDE — and again in
/// <c>trulic compile</c>. It condenses the graph into strongly-connected
/// components and folds each component's closure once, rather than re-walking
/// the reference graph once per declaration. Sweeping <see cref="Declarations"/>
/// across an order of magnitude makes the growth curve visible, so a regression
/// back to a per-declaration walk shows up as a super-linear jump between rows
/// rather than as a uniformly slower single number.
/// </para>
/// <para>
/// Three graph shapes, because the cost is driven by closure size, not
/// declaration count alone: <c>Sparse</c> is the realistic case (small
/// closures), <c>Chain</c> is the worst case (every closure is a suffix of the
/// whole graph), and <c>Cycle</c> is what the condensation exists for (one
/// component, folded once and shared by every member).
/// </para>
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class LogicHasherBenchmarks
{
    /// <summary>Top-level declarations in the synthetic project.</summary>
    [Params(100, 400, 1600)]
    public int Declarations { get; set; }

    private IReadOnlyList<ModuleDecl> _sparse = null!;
    private IReadOnlyList<ModuleDecl> _chain = null!;
    private IReadOnlyList<ModuleDecl> _cycle = null!;

    [GlobalSetup]
    public void Setup()
    {
        _sparse = Build(Declarations, Shape.Sparse);
        _chain = Build(Declarations, Shape.Chain);
        _cycle = Build(Declarations, Shape.Cycle);
    }

    [Benchmark(Description = "ComputeTargetHashes: sparse graph")]
    public object Sparse() => LogicHasher.ComputeTargetHashes(_sparse);

    [Benchmark(Description = "ComputeTargetHashes: deep chain")]
    public object Chain() => LogicHasher.ComputeTargetHashes(_chain);

    [Benchmark(Description = "ComputeTargetHashes: one large cycle")]
    public object Cycle() => LogicHasher.ComputeTargetHashes(_cycle);

    /// <summary>
    /// Declarations per dependency cluster in the sparse shape. References stay
    /// inside a cluster, so every closure is bounded by this — the realistic
    /// case, where a declaration depends on its neighbours and not on the whole
    /// project.
    /// </summary>
    private const int ClusterSize = 8;

    private enum Shape
    {
        /// <summary>
        /// Forward references bounded to a cluster of <see cref="ClusterSize"/>,
        /// so closures stay small no matter how many declarations there are.
        /// </summary>
        Sparse,

        /// <summary>F(i) calls F(i+1): every closure is a suffix of the whole graph.</summary>
        Chain,

        /// <summary>F(i) calls F(i+1) mod n: one strongly-connected component.</summary>
        Cycle,
    }

    /// <summary>
    /// A synthetic project of <paramref name="count"/> functions spread over
    /// modules of 20, wired into the requested reference shape. Modules import
    /// each other so the cross-module edges — and the import fingerprint the own
    /// hash folds — are exercised, not just intra-module references.
    /// </summary>
    private static List<ModuleDecl> Build(int count, Shape shape)
    {
        const int perModule = 20;
        var moduleCount = (count + perModule - 1) / perModule;
        var sources = new List<string>(moduleCount);

        for (var m = 0; m < moduleCount; m++)
        {
            var sb = new StringBuilder();
            sb.Append("module Bench.Hash.M").Append(m).AppendLine();
            // Import every other module so a reference can resolve anywhere.
            for (var other = 0; other < moduleCount; other++)
                if (other != m)
                    sb.Append("import Bench.Hash.M").Append(other).AppendLine();

            for (var k = 0; k < perModule; k++)
            {
                var i = m * perModule + k;
                if (i >= count) break;
                sb.Append("pure F").Append(i).AppendLine("(n: Integer): Integer {");
                sb.Append("  return ").Append(BodyOf(i, count, shape)).AppendLine(";");
                sb.AppendLine("}");
            }
            sources.Add(sb.ToString());
        }

        return sources.Select(TrulicParser.Parse).ToList();
    }

    private static string BodyOf(int i, int count, Shape shape)
    {
        switch (shape)
        {
            case Shape.Chain:
                return i + 1 < count ? $"F{i + 1}(n)" : "n";
            case Shape.Cycle:
                return $"F{(i + 1) % count}(n)";
            default:
                // Two forward edges, but never across a cluster boundary — the
                // closure of any declaration stays under ClusterSize.
                var clusterEnd = Math.Min(((i / ClusterSize) + 1) * ClusterSize, count);
                var targets = new[] { i + 1, i + 2 }.Where(t => t < clusterEnd).ToList();
                return targets.Count == 0
                    ? "n"
                    : string.Join(" + ", targets.Select(t => $"F{t}(n)"));
        }
    }
}
