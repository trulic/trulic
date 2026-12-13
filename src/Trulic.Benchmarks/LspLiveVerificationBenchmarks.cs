using System.Collections.Concurrent;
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
    private List<(string Path, SourceModule Module)> _corpus = null!;
    private LiveVerificationCoordinator _coordinator = null!;
    private RecordingPublisher _publisher = null!;
    private (string Path, SourceModule ModuleA, SourceModule ModuleB) _editPair;
    private (string Path, SourceModule Comment) _commentPair;
    private SourceModule _proofEditModule = null!;
    private string _proofEditPath = null!;
    private string _proofFeedbackPath = null!;
    private SourceModule _proofFeedbackSeed = null!;
    private int _proofFeedbackCounter;
    // The edited document's source text, kept in memory so the parse-phase
    // benchmark measures parse cost without touching disk (the canonical edit
    // modules are never written to a file).
    private string _editSource = null!;

    [GlobalSetup]
    public async Task SetupAsync()
    {
        _corpus = LoadCorpus();
        _publisher = new RecordingPublisher();
        _coordinator = new LiveVerificationCoordinator(_publisher, configuredSeverities: null);

        // Pre-build the canonical edit modules.
        _editPair = BuildBodyEditPair();
        _commentPair = BuildCommentOnlyEdit();
        (_proofEditPath, _proofEditModule) = BuildProofEdit();
        (_proofFeedbackPath, _proofFeedbackSeed) = BuildProofFeedbackSeed();

        // Seed the corpus AND the canonical edit/comment/proof modules so
        // every benchmark measures a steady-state edit against an already-warm
        // workspace. Without seeding the canonical modules, the first
        // invocation would add a brand-new module (new Logic Hash → full
        // dispatch) instead of exercising the intended re-edit / cache-hit path.
        var seed = _corpus.Select(c => (c.Path, c.Module)).ToList();
        seed.Add((_editPair.Path, _editPair.ModuleA));
        seed.Add((_commentPair.Path, _commentPair.Comment));
        seed.Add((_proofEditPath, _proofEditModule));
        seed.Add((_proofFeedbackPath, _proofFeedbackSeed));
        _coordinator.Initialize(seed);

        // Warm the proof-discharge cache by running each once.
        foreach (var (path, module) in seed)
            await _coordinator.OnDocumentChangedAsync(path, module).ConfigureAwait(false);
        _publisher.Clear();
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
    // Unmeasured: restore ModuleA before each measured op so the benchmark
    // below measures a single edit-to-decoration round trip (A→B), not the
    // B→A pair the #276 SLOs are not stated against. BenchmarkDotNet iteration
    // setup is synchronous, so this one call blocks; it is outside the
    // measured region.
    [IterationSetup(Target = nameof(EditFunctionBody_AffectsOneFunctionAsync))]
    public void ResetEditBaseline()
    {
#pragma warning disable VSTHRD002 // setup only, not the measured async path
        _coordinator.OnDocumentChangedAsync(_editPair.Path, _editPair.ModuleA).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
    }

    [Benchmark(Description = "EditFunctionBody (affected = 1 function)")]
    public async Task EditFunctionBody_AffectsOneFunctionAsync() =>
        await _coordinator.OnDocumentChangedAsync(_editPair.Path, _editPair.ModuleB).ConfigureAwait(false);

    /// <summary>
    /// AC: cache hits sub-10ms. A comment-only edit leaves Logic Hash
    /// invariant, so the scheduler dispatches zero entries and publishes
    /// an empty per-file decoration set immediately.
    /// </summary>
    [Benchmark(Description = "EditUnrelatedComment (cache hit only)")]
    public async Task EditUnrelatedComment_CacheHitOnlyAsync()
    {
        await _coordinator.OnDocumentChangedAsync(_commentPair.Path, _commentPair.Comment).ConfigureAwait(false);
    }

    /// <summary>
    /// AC: cold SMT dispatched to async pool. Editing a body so that an
    /// attached proof becomes non-trivial exercises the SMT discharge path.
    /// Fast-tier execution; should clear P95 budget.
    /// <para>This measures the edit lane only — the inline tier plus the
    /// async dispatch. The discharge itself completes later; its
    /// user-perceived latency is measured by
    /// <see cref="ProofFeedback_EditToSettledDecorationAsync"/>.</para>
    /// </summary>
    [Benchmark(Description = "AddProofBlock (triggers cold SMT)")]
    public async Task AddProofBlock_TriggersColdSmtAsync()
    {
        await _coordinator.OnDocumentChangedAsync(_proofEditPath, _proofEditModule).ConfigureAwait(false);
    }

    /// <summary>
    /// Async proof-feedback latency: edit a proof → the settled (non-Running)
    /// proof decoration is published, including the Fast-tier SMT discharge
    /// that runs off the edit lane. This is the "I added a proof — when does
    /// the checkmark appear?" number a user experiences. No SLO is attached
    /// (ADR-0004's SLOs cover the inline tier only); this is a baseline.
    /// <para>Each invocation uses a fresh claim (the <c>where</c> bound
    /// changes) so the Logic Hash never repeats and the discharge can't be
    /// served from cache. The in-region parse costs ~70 µs against a
    /// multi-ms discharge.</para>
    /// </summary>
    [Benchmark(Description = "EditProof → settled decoration (incl. Fast-tier SMT)")]
    public async Task ProofFeedback_EditToSettledDecorationAsync()
    {
        _proofFeedbackCounter++;
        var source = $$"""
            module Bench.ProofFeedback

            pure Scale(n: Integer): Integer
              verify "basic" {
                (3) == 9
              }
              verify "scaling dominates doubling" forall (n) where n >= {{_proofFeedbackCounter}} && n <= 1000000000 {
                (n) >= n + n
              }
            {
              return n * 3;
            }
            """;
        var module = SourceModule.Parse(source);

        _publisher.Clear();
        await _coordinator.OnDocumentChangedAsync(_proofFeedbackPath, module).ConfigureAwait(false);

        // The inline tier has returned; wait for the Fast-tier discharge to
        // publish the proof's settled decoration. The deadline turns a wiring
        // regression (decoration never published) into a failure instead of a
        // hang.
        var deadline = System.DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (!_publisher.HasSettledProofDecoration("bench-proof-feedback"))
        {
            if (System.DateTime.UtcNow > deadline)
                throw new TimeoutException("Fast-tier proof decoration was not published within 60s.");
            await Task.Yield();
        }
    }

    // ----- Diagnostic per-phase benchmarks (not part of the SLO surface)

    /// <summary>Phase isolation: the editor's parse of a document, no analysis or emission.</summary>
    [Benchmark(Description = "Phase: Parse only")]
    public void Phase_ParseOnly()
    {
        _ = SourceModule.TryParseWithLex(_editSource);
    }

    /// <summary>Phase isolation: semantic analysis on the warm corpus.</summary>
    [Benchmark(Description = "Phase: Semantic analysis")]
    public void Phase_SemanticOnly()
    {
        var modules = _corpus.Select(c => c.Module.Module).ToList();
        _ = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze(modules);
    }

    /// <summary>Phase isolation: target-hash recomputation across the corpus.</summary>
    [Benchmark(Description = "Phase: LogicHasher.ComputeTargetHashes")]
    public void Phase_LogicHasher()
    {
        var modules = _corpus.Select(c => c.Module.Module).ToList();
        _ = Trulic.Compiler.Analysis.LogicHasher.ComputeTargetHashes(modules);
    }

    // ----- Helpers

    private static List<(string Path, SourceModule Module)> LoadCorpus()
    {
        var corpus = new List<(string, SourceModule)>();
        foreach (var dirName in new[] { "examples", "stdlib" })
        {
            var dir = Path.Combine(AppContext.BaseDirectory, dirName);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.GetFiles(dir, "*.trulic", SearchOption.AllDirectories))
            {
                var source = File.ReadAllText(file);
                var (module, _) = SourceModule.TryParse(source);
                if (module is not null)
                    corpus.Add((file, module));
            }
        }
        return corpus;
    }

    private (string Path, SourceModule ModuleA, SourceModule ModuleB) BuildBodyEditPair()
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
        // Keep the source in memory for the parse-phase benchmark (the module
        // is never written to disk, so it can't be re-read from _editPair.Path).
        _editSource = moduleASource;
        return (
            Path.Combine(AppContext.BaseDirectory, "bench-edit.trulic"),
            SourceModule.Parse(moduleASource),
            SourceModule.Parse(moduleBSource));
    }

    private (string Path, SourceModule Comment) BuildCommentOnlyEdit()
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
            SourceModule.Parse(source));
    }

    private (string Path, SourceModule Module) BuildProofEdit()
    {
        const string source = """
            module Bench.Proof

            pure Double(n: Integer): Integer
              verify "Double basic" {
                (3) == 6
              }
              verify "Double sums itself" forall (n) where n >= -1000000000 && n <= 1000000000 {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """;
        return (
            Path.Combine(AppContext.BaseDirectory, "bench-proof.trulic"),
            SourceModule.Parse(source));
    }

    /// <summary>
    /// Seed module for the proof-feedback benchmark; the benchmark itself
    /// replaces the proof claim per invocation (counter starts past the seed).
    /// </summary>
    private static (string Path, SourceModule Module) BuildProofFeedbackSeed()
    {
        const string source = """
            module Bench.ProofFeedback

            pure Scale(n: Integer): Integer
              verify "basic" {
                (3) == 9
              }
              verify "scaling dominates doubling" forall (n) where n >= 0 && n <= 1000000000 {
                (n) >= n + n
              }
            {
              return n * 3;
            }
            """;
        return (
            Path.Combine(AppContext.BaseDirectory, "bench-proof-feedback.trulic"),
            SourceModule.Parse(source));
    }

    private sealed class RecordingPublisher : ILiveDecorationPublisher
    {
        // The coordinator publishes from Fast/Background worker threads as
        // well as the calling thread, so the sink must be thread-safe — a
        // plain List races during measurement.
        private readonly ConcurrentQueue<LiveDecorationsParams> _notifications = new();

        public void Publish(LiveDecorationsParams payload) => _notifications.Enqueue(payload);

        public void Clear() => _notifications.Clear();

        /// <summary>
        /// True once a notification for a URI containing
        /// <paramref name="uriFragment"/> carries a proof decoration in a
        /// settled (non-Running, non-Unknown) state — i.e. the Fast-tier
        /// discharge for that file has published its outcome.
        /// </summary>
        public bool HasSettledProofDecoration(string uriFragment)
        {
            foreach (var notification in _notifications)
            {
                if (!notification.Uri.Contains(uriFragment, StringComparison.Ordinal))
                    continue;
                foreach (var decoration in notification.Decorations)
                {
                    if (decoration.EntryName.StartsWith("forall_", StringComparison.Ordinal) &&
                        decoration.State is not (LiveDecorationState.Running or LiveDecorationState.Unknown))
                        return true;
                }
            }
            return false;
        }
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
            // Honour the summary's configured time unit + culture so the P99
            // column formats identically to the built-in Mean / P95 columns.
            return TimeInterval.FromNanoseconds(p99Ns)
                .ToString(style.TimeUnit, formatProvider: style.CultureInfo);
        }
    }
}
