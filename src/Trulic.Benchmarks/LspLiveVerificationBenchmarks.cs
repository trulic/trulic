using System.IO;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;
using Perfolizer.Horology;
using Perfolizer.Mathematics.SignificanceTesting;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
using Trulic.Verification;

namespace Trulic.Benchmarks;

/// <summary>
/// Edit-to-decoration round-trip benchmarks for the live verification
/// path (#276 / ADR-0004). Reports P50 / P95 / P99 against the canonical
/// SLOs:
///
/// <list type="bullet">
///   <item>P50 &lt; 100 ms for verify + proof tiers 1–4 + cached SMT</item>
///   <item>P95 &lt; 300 ms for the same</item>
///   <item>P99 &lt; 500 ms for the same</item>
///   <item>Cache hits &lt; 10 ms</item>
/// </list>
///
/// <para>Corpus: every <c>.trulic</c> file under <c>examples/</c> and
/// <c>stdlib/</c> (copied into the benchmark output by the csproj).
/// Each <c>[Benchmark]</c> simulates one canonical edit shape mapping
/// 1:1 to an acceptance bullet in #276.</para>
/// </summary>
[MemoryDiagnoser]
[Config(typeof(PercentileConfig))]
public class LspLiveVerificationBenchmarks : IDisposable
{
    private List<(string Path, ModuleDecl Module)> _corpus = null!;
    private LiveVerificationCoordinator _coordinator = null!;
    private RecordingPublisher _publisher = null!;
    private (string Path, ModuleDecl ModuleA, ModuleDecl ModuleB) _editPair;
    private (string Path, ModuleDecl Comment) _commentPair;
    private ModuleDecl _proofEditModule = null!;
    private string _proofEditPath = null!;

    [GlobalSetup]
    public void Setup()
    {
        _corpus = LoadCorpus();
        _publisher = new RecordingPublisher();
        _coordinator = new LiveVerificationCoordinator(_publisher);
        _coordinator.Initialize(_corpus.Select(c => (c.Path, c.Module)).ToList());

        // Warm the proof-discharge cache by running each module once.
        foreach (var (path, module) in _corpus)
            WaitFor(_coordinator.OnDocumentChangedAsync(path, module));
        _publisher.Notifications.Clear();

        // Pre-build the canonical edit modules.
        _editPair = BuildBodyEditPair();
        _commentPair = BuildCommentOnlyEdit();
        (_proofEditPath, _proofEditModule) = BuildProofEdit();
    }

    [GlobalCleanup]
    public void Cleanup() => Dispose();

    /// <inheritdoc/>
    public void Dispose()
    {
        _coordinator?.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// AC: affected-verify targeting via transitive Logic Hash — editing one
    /// function's body re-runs only the verifies whose transitive closure
    /// includes the edited function. Inline tier; should clear P50 budget.
    /// </summary>
    [Benchmark(Description = "EditFunctionBody (affected = 1 function)")]
    public void EditFunctionBody_AffectsOneFunction()
    {
        WaitFor(_coordinator.OnDocumentChangedAsync(_editPair.Path, _editPair.ModuleB));
        WaitFor(_coordinator.OnDocumentChangedAsync(_editPair.Path, _editPair.ModuleA));
    }

    /// <summary>
    /// AC: cache hits sub-10ms. A comment-only edit leaves Logic Hash
    /// invariant, so the scheduler dispatches zero entries and publishes
    /// an empty per-file decoration set immediately.
    /// </summary>
    [Benchmark(Description = "EditUnrelatedComment (cache hit only)")]
    public void EditUnrelatedComment_CacheHitOnly()
    {
        WaitFor(_coordinator.OnDocumentChangedAsync(_commentPair.Path, _commentPair.Comment));
    }

    /// <summary>
    /// AC: cold SMT dispatched to async pool. Editing a body so that an
    /// attached proof becomes non-trivial exercises the SMT discharge path.
    /// Fast-tier execution; should clear P95 budget.
    /// </summary>
    [Benchmark(Description = "AddProofBlock (triggers cold SMT)")]
    public void AddProofBlock_TriggersColdSmt()
    {
        WaitFor(_coordinator.OnDocumentChangedAsync(_proofEditPath, _proofEditModule));
    }

    // ----- Diagnostic per-phase benchmarks (not part of the SLO surface)

    /// <summary>Phase isolation: parse only, no analysis or emission.</summary>
    [Benchmark(Description = "Phase: Parse only")]
    public void Phase_ParseOnly()
    {
        var source = File.ReadAllText(_editPair.Path);
        _ = TrulicParser.TryParse(source);
    }

    /// <summary>Phase isolation: semantic analysis on the warm corpus.</summary>
    [Benchmark(Description = "Phase: Semantic analysis")]
    public void Phase_SemanticOnly()
    {
        var modules = _corpus.Select(c => c.Module).ToList();
        _ = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze(modules);
    }

    /// <summary>Phase isolation: target-hash recomputation across the corpus.</summary>
    [Benchmark(Description = "Phase: LogicHasher.ComputeTargetHashes")]
    public void Phase_LogicHasher()
    {
        var modules = _corpus.Select(c => c.Module).ToList();
        _ = Trulic.Compiler.Analysis.LogicHasher.ComputeTargetHashes(modules);
    }

    // ----- Helpers

    private static List<(string Path, ModuleDecl Module)> LoadCorpus()
    {
        var corpus = new List<(string, ModuleDecl)>();
        foreach (var dirName in new[] { "examples", "stdlib" })
        {
            var dir = Path.Combine(AppContext.BaseDirectory, dirName);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.GetFiles(dir, "*.trulic", SearchOption.AllDirectories))
            {
                var source = File.ReadAllText(file);
                var (module, _) = TrulicParser.TryParse(source);
                if (module is not null)
                    corpus.Add((file, module));
            }
        }
        return corpus;
    }

    private (string Path, ModuleDecl ModuleA, ModuleDecl ModuleB) BuildBodyEditPair()
    {
        const string moduleASource = """
            module Bench.Edit

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """;
        const string moduleBSource = """
            module Bench.Edit

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n * 2 + 0;
            }
            """;
        return (
            Path.Combine(AppContext.BaseDirectory, "bench-edit.trulic"),
            TrulicParser.TryParse(moduleASource).Module!,
            TrulicParser.TryParse(moduleBSource).Module!);
    }

    private (string Path, ModuleDecl Comment) BuildCommentOnlyEdit()
    {
        const string source = """
            module Bench.Comment

            // touched comment
            pure G(n: Integer): Integer
              verify "G basic" {
                (1) == 2
              }
            {
              return n;
            }
            """;
        return (
            Path.Combine(AppContext.BaseDirectory, "bench-comment.trulic"),
            TrulicParser.TryParse(source).Module!);
    }

    private (string Path, ModuleDecl Module) BuildProofEdit()
    {
        const string source = """
            module Bench.Proof

            pure Double(n: Integer): Integer
              verify "Double basic" {
                (3) == 6
              }
              proof "Double sums itself" forall (n) {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """;
        return (
            Path.Combine(AppContext.BaseDirectory, "bench-proof.trulic"),
            TrulicParser.TryParse(source).Module!);
    }

    /// <summary>
    /// Centralised sync-over-async point. The VSTHRD002 analyzer flags
    /// every direct <c>Task.Wait()</c>; routing through one helper keeps
    /// the suppression localised.
    /// </summary>
#pragma warning disable VSTHRD002
    private static void WaitFor(Task task) => task.GetAwaiter().GetResult();
#pragma warning restore VSTHRD002

    private sealed class RecordingPublisher : ILiveDecorationPublisher
    {
        public List<LiveDecorationsParams> Notifications { get; } = new();
        public void Publish(LiveDecorationsParams payload) => Notifications.Add(payload);
    }

    /// <summary>
    /// BenchmarkDotNet config that adds the P50 / P95 / P99 percentile
    /// columns and a short-run job for fast feedback. P99 is a custom
    /// column because BenchmarkDotNet ships no built-in P99 statistic, and
    /// the acceptance SLO includes P99 &lt; 500 ms.
    /// </summary>
    private sealed class PercentileConfig : ManualConfig
    {
        public PercentileConfig()
        {
            AddColumn(BenchmarkDotNet.Columns.StatisticColumn.P50);
            AddColumn(BenchmarkDotNet.Columns.StatisticColumn.P95);
            AddColumn(new P99Column());
            AddJob(BenchmarkDotNet.Jobs.Job.ShortRun);
            SummaryStyle = SummaryStyle.Default;
        }
    }

    /// <summary>
    /// The 99th-percentile latency column. BenchmarkDotNet's
    /// <see cref="BenchmarkDotNet.Columns.StatisticColumn"/> tops out at P95,
    /// so the P99 acceptance SLO needs a custom column reading the result
    /// statistics' 99th percentile.
    /// </summary>
    private sealed class P99Column : IColumn
    {
        public string Id => nameof(P99Column);
        public string ColumnName => "P99";
        public bool AlwaysShow => true;
        public ColumnCategory Category => ColumnCategory.Statistics;
        public int PriorityInCategory => 99;
        public bool IsNumeric => true;
        public UnitType UnitType => UnitType.Time;
        public string Legend => "99th percentile of measurements";

        public bool IsAvailable(Summary summary) => true;
        public bool IsDefault(Summary summary, BenchmarkCase benchmarkCase) => false;

        public string GetValue(Summary summary, BenchmarkCase benchmarkCase) =>
            GetValue(summary, benchmarkCase, summary.Style);

        public string GetValue(Summary summary, BenchmarkCase benchmarkCase, SummaryStyle style)
        {
            var statistics = summary[benchmarkCase]?.ResultStatistics;
            if (statistics is null) return "NA";
            var p99Ns = statistics.Percentiles.Percentile(99);
            return TimeInterval.FromNanoseconds(p99Ns).ToString();
        }
    }
}
