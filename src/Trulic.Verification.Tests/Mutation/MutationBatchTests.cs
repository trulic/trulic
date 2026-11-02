using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Ast;
using Trulic.Runtime.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// The batch path of <see cref="MutationRunner"/> (ADR-0037) against the
/// per-variant path it replaces: the same results on real baselines, a
/// negative control that shows the comparison can fail, the wall clock on a
/// batch run, the batch lifecycle under cancel and dispose, and the variant
/// outcome cache (hits, the edits that must miss, and each kind of corrupt
/// entry).
/// </summary>
public sealed class MutationBatchTests : IDisposable
{
    private static readonly TimeSpan WaitBudget = TimeSpan.FromSeconds(30);

    private readonly string _tempDir;

    public MutationBatchTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-mutbatch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private const string Grade = """
        module Probe.BatchGrade

        pure Grade(n: Integer): Integer
          verify "graded" {
            (5) == 0
            (20) == 1
          }
        {
          if (n < 10) {
            return 0;
          }
          return 1;
        }
        """;

    private const string Share = """
        module Probe.BatchShare

        pure Share(n: Decimal): Decimal
          verify "share" {
            (0.0) == 0.0
            (4.0) == 25.0
          }
        {
          if (n > 0.0) {
            return 100.0 / n;
          }
          return 0.0;
        }
        """;

    private const string Step = """
        module Probe.BatchStep

        pure Step(n: Integer): Integer
          verify "step" {
            (1) == 2
            (-1) == -2
          }
        {
          if (n > 0) {
            return n + 1;
          } else {
            return n - 1;
          }
        }
        """;

    private MutationBaseline Baseline(params string[] sources)
    {
        var directory = Path.Combine(_tempDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var paths = new List<string>();
        for (var i = 0; i < sources.Length; i++)
        {
            var path = Path.Combine(directory, $"m{i}.trulic");
            File.WriteAllText(path, sources[i]);
            paths.Add(path);
        }
        var result = MutationBaseline.Run(paths);
        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");
        return result.Value;
    }

    private static List<string> Render(MutationRunReport report) => report.Variants
        .Select(v => string.Join("|",
            v.Variant.TargetFqn, v.Variant.Location.Line, v.Variant.Location.Column,
            v.Variant.Op, v.Variant.Original, v.Variant.Replacement,
            v.Outcome, v.OracleRowCount, v.DisqualifiedRowCount, v.ExecutedRowCount, v.SiteReached))
        .ToList();

    private static MutationRunOptions Options(string? cacheRoot = null) => new()
    {
        CheckEquivalence = false,
        CacheRoot = cacheRoot,
    };

    /// <summary>The production stage, per-variant only: it does not offer a batch.</summary>
    private sealed class PerVariantStage : IVariantExecutionStage
    {
        private readonly ExecutionStageAdapter _inner = new();

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken) =>
            _inner.Run(modules, modulePaths, config, references, entryFilter, cancellationToken);
    }

    /// <summary>The production stage with counters on both paths. With
    /// <c>dispatch</c> false its batch never sets the switch.</summary>
    private sealed class CountingStage(bool dispatch = true) : IVariantExecutionStage, IVariantBatchStage
    {
        private readonly ExecutionStageAdapter _inner = new();
        private int _perVariant;
        private int _batched;

        public int PerVariantRuns => Volatile.Read(ref _perVariant);

        public int BatchRuns => Volatile.Read(ref _batched);

        public int Executions => PerVariantRuns + BatchRuns;

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _perVariant);
            return _inner.Run(modules, modulePaths, config, references, entryFilter, cancellationToken);
        }

        public IVariantBatch Prepare(
            MutationBaseline baseline,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            IReadOnlyList<VariantBatchRequest> requests,
            ParallelOptions parallelOptions,
            CancellationToken cancellationToken) =>
            new CountingBatch(
                MutationSchemaStage.Prepare(
                    baseline, config, references, requests, parallelOptions, cancellationToken, dispatch),
                this);

        private sealed class CountingBatch(IVariantBatch inner, CountingStage owner) : IVariantBatch
        {
            public bool Contains(int id) => inner.Contains(id);

            public ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref owner._batched);
                return inner.Run(id, cancellationToken);
            }

            public void Dispose() => inner.Dispose();
        }
    }

    /// <summary>The production stage, per-variant only, keeping every row a
    /// variant run gave.</summary>
    private sealed class RowKeepingStage : IVariantExecutionStage
    {
        private readonly ExecutionStageAdapter _inner = new();

        public System.Collections.Concurrent.ConcurrentBag<VerificationResult> Rows { get; } = new();

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken)
        {
            var fragment = _inner.Run(modules, modulePaths, config, references, entryFilter, cancellationToken);
            foreach (var row in fragment.Results) Rows.Add(row);
            return fragment;
        }
    }

    /// <summary>The production stage, batched, keeping every row a variant
    /// run gave.</summary>
    private sealed class BatchRowKeepingStage : IVariantExecutionStage, IVariantBatchStage
    {
        private readonly ExecutionStageAdapter _inner = new();

        public System.Collections.Concurrent.ConcurrentBag<VerificationResult> Rows { get; } = new();

        public int PerVariantRuns;

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref PerVariantRuns);
            return _inner.Run(modules, modulePaths, config, references, entryFilter, cancellationToken);
        }

        public IVariantBatch Prepare(
            MutationBaseline baseline,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            IReadOnlyList<VariantBatchRequest> requests,
            ParallelOptions parallelOptions,
            CancellationToken cancellationToken) =>
            new KeepingBatch(_inner.Prepare(baseline, config, references, requests, parallelOptions, cancellationToken), this);

        private sealed class KeepingBatch(IVariantBatch inner, BatchRowKeepingStage owner) : IVariantBatch
        {
            public bool Contains(int id) => inner.Contains(id);

            public ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken)
            {
                var fragment = inner.Run(id, cancellationToken);
                foreach (var row in fragment.Results) owner.Rows.Add(row);
                return fragment;
            }

            public void Dispose() => inner.Dispose();
        }
    }

    [Fact]
    public void AVariantRun_RecordsNoCalls_OnEitherPath()
    {
        // Review N10: a variant's rows are scored, and nothing reads their call
        // records, so neither the per-variant stage nor the batch records any.
        // The baseline's rows of the same function do.
        var baseline = Baseline(Grade);
        Assert.All(baseline.Results, row => Assert.NotNull(row.Calls));

        var perVariant = new RowKeepingStage();
        using (var runner = new MutationRunner(perVariant))
            runner.Run(baseline, Options());
        var batched = new BatchRowKeepingStage();
        using (var runner = new MutationRunner(batched))
            runner.Run(baseline, Options());

        Assert.NotEmpty(perVariant.Rows);
        Assert.NotEmpty(batched.Rows);
        Assert.Equal(0, batched.PerVariantRuns);
        Assert.Equal(
            ["per-variant: 0 rows with calls", "batch: 0 rows with calls"],
            new[] { ("per-variant", perVariant.Rows), ("batch", batched.Rows) }
                .Select(path => $"{path.Item1}: {path.Item2.Count(row => row.Calls is not null)} rows with calls"));
    }

    [Fact]
    public void TheBatch_GivesThePerVariantResults_AndTheControlWithoutDispatchDoesNot()
    {
        var baseline = Baseline(Grade, Share, Step);

        using var perVariant = new MutationRunner(new PerVariantStage());
        var expected = Render(perVariant.Run(baseline, Options()));

        var batchStage = new CountingStage();
        using var batch = new MutationRunner(batchStage);
        var actual = Render(batch.Run(baseline, Options()));

        using var control = new MutationRunner(new CountingStage(dispatch: false));
        var controlled = Render(control.Run(baseline, Options()));

        Assert.True(expected.Count >= 6, string.Join("\n", expected));
        Assert.Equal(expected, actual);
        Assert.Equal(0, batchStage.PerVariantRuns);
        Assert.True(batchStage.BatchRuns > 0);
        // Without dispatch every variant runs the baseline, so no row tells one apart.
        Assert.NotEqual(expected, controlled);
        Assert.DoesNotContain(controlled, line => line.Contains("|DistinguishedByRowFailure|", StringComparison.Ordinal));
        Assert.Contains(expected, line => line.Contains("|DistinguishedByRowFailure|", StringComparison.Ordinal));
    }

    [Fact]
    public void AProjectWithHostCode_RunsEveryVariantOnItsOwn_AndIsNotCached()
    {
        var directory = Path.Combine(_tempDir, "host");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Ext.trulic"), """
            extern module Probe.Ext impl "Ext.impl.cs"

            public extern Offset(n: Integer): Integer
            """);
        File.WriteAllText(Path.Combine(directory, "Ext.impl.cs"), """
            namespace Probe.Ext;

            public static partial class ExtFunctions
            {
                private static partial long Offset__Impl(long n) => n + 1;
            }
            """);
        var gradePath = Path.Combine(directory, "Grade.trulic");
        File.WriteAllText(gradePath, Grade);
        var result = MutationBaseline.Run([Path.Combine(directory, "Ext.trulic"), gradePath]);
        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");

        // Host code can keep state across rows, so an outcome can depend on their order.
        var cacheRoot = Path.Combine(_tempDir, "cache");
        var stage = new CountingStage();
        using (var runner = new MutationRunner(stage))
            runner.Run(result.Value, Options(cacheRoot));
        var again = new CountingStage();
        using (var runner = new MutationRunner(again))
            runner.Run(result.Value, Options(cacheRoot));

        Assert.True(stage.PerVariantRuns > 0);
        Assert.Equal(0, stage.BatchRuns);
        Assert.Equal(stage.Executions, again.Executions);
        Assert.False(Directory.Exists(Path.Combine(cacheRoot, ".trulic", "mutation-cache")));
    }

    /// <summary>A batch that holds every variant run until released.</summary>
    private sealed class GatedBatchStage : IVariantExecutionStage, IVariantBatchStage
    {
        public ManualResetEventSlim Entered { get; } = new(false);

        public ManualResetEventSlim Release { get; } = new(false);

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Every variant belongs to the batch.");

        public IVariantBatch Prepare(
            MutationBaseline baseline,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            IReadOnlyList<VariantBatchRequest> requests,
            ParallelOptions parallelOptions,
            CancellationToken cancellationToken) => new Gated(this);

        private sealed class Gated(GatedBatchStage owner) : IVariantBatch
        {
            public bool Contains(int id) => true;

            public ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken)
            {
                owner.Entered.Set();
                owner.Release.Wait(CancellationToken.None);
                throw new InvalidOperationException("Released after the wall clock; the result is discarded.");
            }

            public void Dispose() { }
        }
    }

    [Fact]
    public async Task ANonReturningBatchRun_CostsTheVariantItsAssessment_NotTheRun()
    {
        var baseline = Baseline(Grade);
        var stage = new GatedBatchStage();
        using var runner = new MutationRunner(stage);

        var run = Task.Run(() => runner.Run(
            baseline, Options() with { VariantWallClock = TimeSpan.FromMilliseconds(200) }));
        Assert.True(stage.Entered.Wait(WaitBudget), "the batch was never entered");
        try
        {
            var winner = await Task.WhenAny(run, Task.Delay(WaitBudget));
            Assert.True(ReferenceEquals(winner, run), "the runner hung on a non-returning batch run");
            var report = await run;
            Assert.Contains(report.Variants, v => v.Outcome == MutationVariantOutcome.Unassessed);
            Assert.All(report.Variants, v => Assert.True(
                v.Outcome == MutationVariantOutcome.Unassessed || v.ExecutedRowCount == 0,
                $"{v.Variant.Op} executed rows without the batch"));
        }
        finally
        {
            stage.Release.Set();
        }
    }

    [Fact]
    public void ASecondRun_ReadsEveryExecutedVariantFromTheCache()
    {
        var baseline = Baseline(Grade, Step);
        var cacheRoot = Path.Combine(_tempDir, "cache");

        var first = new CountingStage();
        using var firstRunner = new MutationRunner(first);
        var fresh = Render(firstRunner.Run(baseline, Options(cacheRoot)));

        var second = new CountingStage();
        using var secondRunner = new MutationRunner(second);
        var cached = Render(secondRunner.Run(baseline, Options(cacheRoot)));

        Assert.True(first.Executions > 0);
        Assert.Equal(0, second.Executions);
        Assert.Equal(fresh, cached);
        Assert.Equal(first.Executions, Directory.GetFiles(Path.Combine(cacheRoot, ".trulic", "mutation-cache"), "*.json").Length);
    }

    /// <summary>A per-variant stage whose every run lost its execution.</summary>
    private sealed class LosingStage : IVariantExecutionStage
    {
        private int _runs;

        public int Runs => Volatile.Read(ref _runs);

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _runs);
            return new ExecutionStage.RunFragment(
                [new Trulic.Compiler.Diagnostics.Diagnostic(
                    Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratedCodeCompileFailure, "lost",
                    Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error, new SourceLocation(0, 0))],
                [], new Dictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>>(), Executed: false);
        }
    }

    [Fact]
    public void ALostRun_IsNotStored()
    {
        var baseline = Baseline(Grade);
        var cacheRoot = Path.Combine(_tempDir, "cache");

        var first = new LosingStage();
        using (var runner = new MutationRunner(first))
            runner.Run(baseline, Options(cacheRoot));
        var second = new LosingStage();
        using (var runner = new MutationRunner(second))
            runner.Run(baseline, Options(cacheRoot));

        Assert.True(first.Runs > 0);
        Assert.Equal(first.Runs, second.Runs);
    }

    [Fact]
    public void AnotherGlobalization_MovesTheKey()
    {
        // Invariant mode cannot be switched inside one process; the identity stands for it.
        var modules = Baseline(Grade).Modules;
        (string, string)[] selected = [("Probe.BatchGrade.Grade", "graded")];
        var icu = MutationOutcomeCache.ForRoot(_tempDir, hasHostCode: false, "\u0131")!;
        var invariant = MutationOutcomeCache.ForRoot(_tempDir, hasHostCode: false, "i")!;

        Assert.Equal(
            icu.Key(modules, "Probe.BatchGrade.Grade", selected),
            MutationOutcomeCache.ForRoot(_tempDir, hasHostCode: false, "\u0131")!.Key(modules, "Probe.BatchGrade.Grade", selected));
        Assert.NotEqual(
            icu.Key(modules, "Probe.BatchGrade.Grade", selected),
            invariant.Key(modules, "Probe.BatchGrade.Grade", selected));
        Assert.Equal(MutationOutcomeCache.GlobalizationIdentity(), MutationOutcomeCache.GlobalizationIdentity());
    }

    [Fact]
    public void AMissingTarget_HasNoOutcomeCacheKey()
    {
        var baseline = Baseline(Grade);
        var cache = MutationOutcomeCache.ForRoot(_tempDir, hasHostCode: false)!;

        Assert.Null(cache.Key(baseline.Modules, "Probe.BatchGrade.Unknown", []));
    }

    [Fact]
    public void AnEditedRowExpectation_MissesTheCache_AndAnUnrelatedEditDoesNot()
    {
        var cacheRoot = Path.Combine(_tempDir, "cache");
        using (var warm = new MutationRunner(new CountingStage()))
            warm.Run(Baseline(Grade, Step), Options(cacheRoot));

        // The same row names with another expectation: the Logic Hash stays, the outcome may not.
        var regraded = Grade.Replace("(20) == 1", "(30) == 1", StringComparison.Ordinal);
        var afterRowEdit = new CountingStage();
        using (var runner = new MutationRunner(afterRowEdit))
        {
            var cached = Render(runner.Run(Baseline(regraded, Step), Options(cacheRoot)));
            using var uncached = new MutationRunner(new PerVariantStage());
            Assert.Equal(Render(uncached.Run(Baseline(regraded, Step), Options())), cached);
        }

        var unrelated = new CountingStage();
        using (var runner = new MutationRunner(unrelated))
            runner.Run(Baseline(Grade, Step + "\n// unrelated\n"), Options(cacheRoot));

        Assert.True(afterRowEdit.Executions > 0, "an edited row expectation replayed a stored outcome");
        Assert.Equal(0, unrelated.Executions);
    }

    /// <summary>Each case damages one part of a real warmed entry and keeps the rest,
    /// so only the check named by the case can turn it into a miss.</summary>
    [Theory]
    [InlineData(nameof(Corruption.NotJson))]
    [InlineData(nameof(Corruption.NullRow))]
    [InlineData(nameof(Corruption.UnknownState))]
    [InlineData(nameof(Corruption.MissingState))]
    [InlineData(nameof(Corruption.MissingEntryName))]
    [InlineData(nameof(Corruption.MissingExecuted))]
    [InlineData(nameof(Corruption.NotExecuted))]
    [InlineData(nameof(Corruption.NoRows))]
    [InlineData(nameof(Corruption.MissingRow))]
    [InlineData(nameof(Corruption.OtherRow))]
    [InlineData(nameof(Corruption.DuplicateRow))]
    public void ACorruptEntry_IsAMiss_AndTheRunRewritesIt(string corruptionName)
    {
        var corruption = Enum.Parse<Corruption>(corruptionName);
        var baseline = Baseline(Grade);
        var cacheRoot = Path.Combine(_tempDir, "cache");
        List<string> fresh;
        using (var warm = new MutationRunner(new CountingStage()))
            fresh = Render(warm.Run(baseline, Options(cacheRoot)));
        var entries = Directory.GetFiles(Path.Combine(cacheRoot, ".trulic", "mutation-cache"), "*.json");
        Assert.NotEmpty(entries);
        foreach (var entry in entries)
        {
            var node = JsonNode.Parse(File.ReadAllText(entry))!.AsObject();
            var rows = node["Rows"]!.AsArray();
            // Grade's one verify block has two cases, and every variant selects both.
            Assert.Equal(2, rows.Count);
            Assert.All(rows, r => Assert.StartsWith("Grade_graded_Case", (string?)r!["EntryName"], StringComparison.Ordinal));
            var first = rows[0]!.AsObject();
            switch (corruption)
            {
                case Corruption.NotJson: File.WriteAllText(entry, "{ not json"); continue;
                case Corruption.NullRow: rows[0] = null; break;
                case Corruption.UnknownState: first["State"] = 99; break;
                case Corruption.MissingState: first.Remove("State"); break;
                case Corruption.MissingEntryName: first.Remove("EntryName"); break;
                case Corruption.MissingExecuted: node.Remove("Executed"); break;
                case Corruption.NotExecuted: node["Executed"] = false; break;
                case Corruption.NoRows: rows.Clear(); break;
                case Corruption.MissingRow: rows.RemoveAt(0); break;
                case Corruption.OtherRow: first["EntryName"] = "Grade_graded_Case3"; break;
                case Corruption.DuplicateRow: rows[1] = first.DeepClone(); break;
            }
            File.WriteAllText(entry, node.ToJsonString());
        }

        var stage = new CountingStage();
        using var runner = new MutationRunner(stage);
        var rewritten = Render(runner.Run(baseline, Options(cacheRoot)));

        Assert.Equal(entries.Length, stage.Executions);
        Assert.Equal(fresh, rewritten);
        var reread = new CountingStage();
        using var again = new MutationRunner(reread);
        Assert.Equal(fresh, Render(again.Run(baseline, Options(cacheRoot))));
        Assert.Equal(0, reread.Executions);
    }

    public enum Corruption
    {
        NotJson,
        NullRow,
        UnknownState,
        MissingState,
        MissingEntryName,
        MissingExecuted,
        NotExecuted,
        NoRows,
        MissingRow,
        OtherRow,
        DuplicateRow,
    }

    /// <summary>A batch the test holds mid-flight, which records when each run
    /// returns and when the batch is disposed.</summary>
    private sealed class ObservedBatchStage : IVariantExecutionStage, IVariantBatchStage
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _events = new();

        public ManualResetEventSlim Entered { get; } = new(false);

        public ManualResetEventSlim Release { get; } = new(false);

        /// <summary>Set when a held run's token is cancelled: the moment the
        /// runner's <c>Dispose</c> has asked the run to stop.</summary>
        public ManualResetEventSlim Cancelled { get; } = new(false);

        public IReadOnlyList<string> Events => _events.ToList();

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Every variant belongs to the batch.");

        public IVariantBatch Prepare(
            MutationBaseline baseline,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            IReadOnlyList<VariantBatchRequest> requests,
            ParallelOptions parallelOptions,
            CancellationToken cancellationToken) => new Observed(this);

        private sealed class Observed(ObservedBatchStage owner) : IVariantBatch
        {
            public bool Contains(int id) => true;

            public ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken)
            {
                using var cancelled = cancellationToken.Register(owner.Cancelled.Set);
                owner.Entered.Set();
                owner.Release.Wait(CancellationToken.None);
                owner._events.Enqueue("returned");
                cancellationToken.ThrowIfCancellationRequested();
                return new ExecutionStage.RunFragment(
                    [], [], new Dictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>>(), Executed: true);
            }

            public void Dispose() => owner._events.Enqueue("disposed");
        }
    }

    private static void AssertDisposedOnceAfterEveryRun(ObservedBatchStage stage)
    {
        var events = stage.Events;
        Assert.Equal("disposed", events[^1]);
        Assert.Single(events, e => e == "disposed");
        Assert.Contains("returned", events);
    }

    [Fact]
    public async Task CancelMidBatchRun_PropagatesCancellation_AndDisposesTheBatchAfterTheRun()
    {
        var baseline = Baseline(Grade);
        var stage = new ObservedBatchStage();
        using var runner = new MutationRunner(stage);
        using var cts = new CancellationTokenSource();

        var run = Task.Run(() => runner.Run(baseline, Options(), cts.Token));
        Assert.True(stage.Entered.Wait(WaitBudget), "the batch was never entered");
        cts.Cancel();
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        Assert.DoesNotContain("disposed", stage.Events);

        stage.Release.Set();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(WaitBudget));
        AssertDisposedOnceAfterEveryRun(stage);
    }

    [Fact]
    public async Task DisposingTheRunner_DrainsTheBatchRun_BeforeTheBatchIsDisposed()
    {
        var baseline = Baseline(Grade);
        var stage = new ObservedBatchStage();
        var runner = new MutationRunner(stage);

        var run = Task.Run(() => runner.Run(baseline, Options()));
        Assert.True(stage.Entered.Wait(WaitBudget), "the batch was never entered");
        var dispose = Task.Run(runner.Dispose);
        // Task.Run only queues Dispose: on a busy pool it can start after the
        // run is released, and a run that finishes before Dispose cancels it
        // returns its report, as it should. So wait until Dispose has asked the
        // held run to stop; only then is the run in flight under a Dispose.
        Assert.True(stage.Cancelled.Wait(WaitBudget), "Dispose never cancelled the batch run");
        var winner = await Task.WhenAny(dispose, Task.Delay(TimeSpan.FromMilliseconds(200)));
        Assert.False(ReferenceEquals(winner, dispose), "Dispose returned while a batch run was in flight");
        Assert.DoesNotContain("disposed", stage.Events);

        stage.Release.Set();
        await dispose.WaitAsync(WaitBudget);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(WaitBudget));
        AssertDisposedOnceAfterEveryRun(stage);
    }
}
