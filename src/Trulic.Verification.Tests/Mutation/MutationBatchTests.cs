using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
/// batch run, and the variant outcome cache (hits, the edits that must miss,
/// and a corrupt entry).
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

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"Executed\":true,\"Rows\":[null]}")]
    [InlineData("{\"Executed\":true,\"Rows\":[{\"EntryName\":\"graded\",\"TargetFunction\":\"Probe.BatchGrade.Grade\",\"State\":99,\"NoOutcome\":false}]}")]
    [InlineData("{\"Executed\":true,\"Rows\":[{\"TargetFunction\":\"Probe.BatchGrade.Grade\",\"State\":0,\"NoOutcome\":false}]}")]
    // Each variant selects the one row "graded": no row, another row, or the row twice is not its outcome.
    [InlineData("{\"Executed\":true,\"Rows\":[]}")]
    [InlineData("{\"Executed\":true,\"Rows\":[{\"EntryName\":\"other\",\"TargetFunction\":\"Probe.BatchGrade.Grade\",\"State\":0,\"NoOutcome\":false}]}")]
    [InlineData("{\"Executed\":true,\"Rows\":[{\"EntryName\":\"graded\",\"TargetFunction\":\"Probe.BatchGrade.Grade\",\"State\":0,\"NoOutcome\":false},{\"EntryName\":\"graded\",\"TargetFunction\":\"Probe.BatchGrade.Grade\",\"State\":0,\"NoOutcome\":false}]}")]
    [InlineData("{\"Executed\":true,\"Rows\":[{\"EntryName\":\"graded\",\"TargetFunction\":\"Probe.BatchGrade.Grade\",\"NoOutcome\":false}]}")]
    [InlineData("{\"Rows\":[{\"EntryName\":\"graded\",\"TargetFunction\":\"Probe.BatchGrade.Grade\",\"State\":0,\"NoOutcome\":false}]}")]
    [InlineData("{\"Executed\":false,\"Rows\":[{\"EntryName\":\"graded\",\"TargetFunction\":\"Probe.BatchGrade.Grade\",\"State\":0,\"NoOutcome\":false}]}")]
    public void ACorruptEntry_IsAMiss_AndTheRunRewritesIt(string corrupt)
    {
        var baseline = Baseline(Grade);
        var cacheRoot = Path.Combine(_tempDir, "cache");
        using (var warm = new MutationRunner(new CountingStage()))
            warm.Run(baseline, Options(cacheRoot));
        var entries = Directory.GetFiles(Path.Combine(cacheRoot, ".trulic", "mutation-cache"), "*.json");
        Assert.NotEmpty(entries);
        foreach (var entry in entries) File.WriteAllText(entry, corrupt);

        var stage = new CountingStage();
        using var runner = new MutationRunner(stage);
        runner.Run(baseline, Options(cacheRoot));

        Assert.Equal(entries.Length, stage.Executions);
        var reread = new CountingStage();
        using var again = new MutationRunner(reread);
        again.Run(baseline, Options(cacheRoot));
        Assert.Equal(0, reread.Executions);
    }
}
