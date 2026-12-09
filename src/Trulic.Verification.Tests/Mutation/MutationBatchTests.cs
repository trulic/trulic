using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Ast;
using Trulic.Runtime.Internal.Verification;
using Trulic.Testing;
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
    private static readonly TimeSpan WaitBudget = HangGuard.Bound;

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

        pure Share(n: Decimal): Rational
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
        private readonly System.Collections.Concurrent.ConcurrentBag<string> _moduleSets = [];
        private int _perVariant;
        private int _batched;

        /// <summary>The module names of each per-variant run and each batch, joined.</summary>
        public IReadOnlyList<string> ModuleSets => _moduleSets.Order(StringComparer.Ordinal).ToList();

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
            _moduleSets.Add("run " + string.Join(",", modules.Select(m => m.Name)));
            return _inner.Run(modules, modulePaths, config, references, entryFilter, cancellationToken);
        }

        public IVariantBatch Prepare(
            MutationScope scope,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            IReadOnlyList<VariantBatchRequest> requests,
            ParallelOptions parallelOptions,
            CancellationToken cancellationToken)
        {
            _moduleSets.Add("batch " + string.Join(",", scope.Modules.Select(m => m.Name)));
            return new CountingBatch(
                MutationSchemaStage.Prepare(
                    scope, config, references, requests, parallelOptions, cancellationToken, dispatch),
                this);
        }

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
            MutationScope scope,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            IReadOnlyList<VariantBatchRequest> requests,
            ParallelOptions parallelOptions,
            CancellationToken cancellationToken) =>
            new KeepingBatch(_inner.Prepare(scope, config, references, requests, parallelOptions, cancellationToken), this);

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

    private const string Lib = """
        module Probe.ScopeLib

        pure Limit(n: Integer): Integer
          verify "limit" {
            (5) == 5
            (20) == 10
          }
        {
          if (n > 10) {
            return 10;
          }
          return n;
        }
        """;

    private const string App = """
        module Probe.ScopeApp

        import Probe.ScopeLib

        pure Fee(n: Integer): Integer
          verify "fee" {
            (5) == 6
            (20) == 11
          }
        {
          return Limit(n) + 1;
        }
        """;

    [Fact]
    public void AVariant_IsAnalyzedAndRunOverTheModulesThatImportItsModule_AndTheirImports()
    {
        var baseline = Baseline(Lib, App, Grade);
        using var perVariant = new MutationRunner(new PerVariantStage());
        var expected = Render(perVariant.Run(baseline, Options()));

        var stage = new CountingStage();
        using var runner = new MutationRunner(stage);
        var actual = Render(runner.Run(baseline, Options()));

        Assert.Equal(expected, actual);
        // Pinned on its own, not only against the per-variant run, which uses the
        // same scope: each Limit variant meets its two "limit" rows and App's two
        // "fee" rows, since Fee calls Limit.
        Assert.Equal(
            [
                "Probe.ScopeLib.Limit|9|3|GuardDeletion|if (n > 10) { … }|(removed)|DistinguishedByRowFailure|4|0|4|True",
                "Probe.ScopeLib.Limit|9|7|RelationalSwap|>|>=|Indistinguishable|4|0|4|True",
                "Probe.ScopeApp.Fee|11|10|ArithmeticSwap|+|-|DistinguishedByRowFailure|2|0|2|True",
                "Probe.BatchGrade.Grade|9|3|GuardDeletion|if (n < 10) { … }|(removed)|DistinguishedByRowFailure|2|0|2|True",
                "Probe.BatchGrade.Grade|9|7|RelationalSwap|<|<=|Indistinguishable|2|0|2|True",
            ],
            actual);
        // Lib's variants share App's scope, which holds both; Grade imports neither.
        Assert.Equal(
            ["batch Probe.BatchGrade", "batch Probe.ScopeLib,Probe.ScopeApp"],
            stage.ModuleSets);
    }

    [Fact]
    public void AScopeOf_TakesTheImportersOfTheModule_AndEverythingTheyImport()
    {
        static ModuleDecl M(string name, params string[] imports) =>
            new(name, [.. imports.Select(i => new ImportDecl(i, null, [], new SourceLocation(1, 1)))], [], null, new SourceLocation(1, 1));
        // A <- B <- C -> F, A <- D, E alone.
        List<ModuleDecl> modules = [M("A"), M("B", "A"), M("C", "B", "F"), M("D", "A"), M("E"), M("F")];

        Assert.Equal([0, 1, 2, 5], MutationScope.IndicesOf(modules, 1));
        Assert.Equal([0, 1, 2, 3, 5], MutationScope.IndicesOf(modules, 0));
        Assert.Equal([4], MutationScope.IndicesOf(modules, 4));
        Assert.Equal([0, 1, 2, 5], MutationScope.IndicesOf(modules, 5));
    }

    [Fact]
    public void AScopeOf_TakesTheModuleOfAnExternThatGivesAnErrorOfTheScopeUnexpected()
    {
        // App imports Lib. Ext imports Lib too, and its Result<Integer, Oops> gives
        // Lib's Oops its Unexpected case, so analysis of App needs Ext although App
        // does not import it. Other declares its own Oops, which no extern reaches.
        List<ModuleDecl> modules =
        [
            Parse("""
                module Probe.CoupledApp

                import Probe.CoupledLib
                """),
            Parse("""
                module Probe.CoupledLib

                error Oops {
                  Bad
                }
                """),
            Parse("""
                extern module Probe.CoupledExt

                import Probe.CoupledLib

                public extern Get(n: Integer): Result<Integer, Oops>
                  because "a test double"
                """),
            Parse("""
                module Probe.CoupledOther

                error Oops {
                  Bad
                }
                """),
        ];

        Assert.Equal([0, 1, 2], MutationScope.IndicesOf(modules, 0));
        Assert.Equal([3], MutationScope.IndicesOf(modules, 3));
    }

    [Fact]
    public void AScopeWithHostCode_RunsOverTheWholeSystem()
    {
        // Host C# can name any emitted module, so the run set cannot follow imports alone.
        List<ModuleDecl> modules =
        [
            Parse("""
                extern module Probe.HostWide impl "HostWide.impl.cs"

                public extern Offset(n: Integer): Integer
                  because "a test double"
                """),
            Parse("""
                module Probe.HostWideUser

                import Probe.HostWide

                pure Shift(n: Integer): Integer {
                  return n;
                }
                """),
            Parse("""
                module Probe.HostWideOther

                pure Same(n: Integer): Integer {
                  return n;
                }
                """),
        ];

        Assert.Equal([0, 1], MutationScope.IndicesOf(modules, 1));
        Assert.Equal([0, 1, 2], MutationScope.RunIndicesOf(modules, MutationScope.IndicesOf(modules, 1)));
        Assert.Equal([2], MutationScope.RunIndicesOf(modules, MutationScope.IndicesOf(modules, 2)));
    }

    [Fact]
    public void ARowOutsideTheScope_DoesNotJudgeTheVariant_ThoughItsSubjectCallsAFunctionOfTheSameName()
    {
        // Twin does not import Lib; its Cap calls its own Limit.
        const string twin = """
            module Probe.ScopeTwin

            pure Limit(n: Integer): Integer
              verify "same" {
                (3) == 3
              }
            {
              return n;
            }

            pure Cap(n: Integer): Integer
              verify "cap" {
                (5) == 5
                (20) == 20
              }
            {
              return Limit(n);
            }
            """;
        var baseline = Baseline(Lib, twin);
        using var runner = new MutationRunner(new CountingStage());

        var lib = runner.Run(baseline, Options()).Variants
            .Where(v => v.Variant.TargetFqn == "Probe.ScopeLib.Limit")
            .ToList();

        Assert.NotEmpty(lib);
        // Lib's own two rows are the only judges; Twin's rows counted among Lib's oracle rows before (#1014).
        Assert.All(lib, v => Assert.Equal(2, v.OracleRowCount + v.DisqualifiedRowCount));
    }

    [Fact]
    public void AScopeOf_TakesHostCodeThatNamesTheModule_AsAnImporter()
    {
        // Caller's C# calls ScopeLib with no Trulic import; Client reaches ScopeLib through Caller.
        var directory = Path.Combine(_tempDir, "host-names");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Caller.impl.cs"), """
            using Probe.ScopeLib;

            namespace Probe.HostCaller;

            public static partial class HostCallerFunctions
            {
                private static partial long Get__Impl(long n) => ScopeLibFunctions.Limit(n);
            }
            """);
        List<ModuleDecl> modules =
        [
            Parse("module Probe.ScopeLib"),
            Parse("""
                extern module Probe.HostCaller impl "Caller.impl.cs"

                public extern Get(n: Integer): Integer
                  because "a test double"
                """),
            Parse("""
                module Probe.HostClient

                import Probe.HostCaller
                """),
            Parse("module Probe.HostOther"),
        ];
        var paths = modules.Select(m => Path.Combine(directory, m.Name + ".trulic")).ToList();

        var hostNames = MutationScope.HostNamesOf(modules, paths);

        Assert.Equal([0], hostNames[1]);
        Assert.Equal([0], MutationScope.IndicesOf(modules, 0));
        Assert.Equal([0, 1, 2], MutationScope.IndicesOf(modules, 0, hostNames));
        Assert.Equal([0, 1, 2, 3], MutationScope.RunIndicesOf(modules, MutationScope.IndicesOf(modules, 0, hostNames)));
        Assert.Equal([3], MutationScope.IndicesOf(modules, 3, hostNames));
    }

    [Fact]
    public void AScope_HoldsADeclaration_ByTheLongestModuleNameThatPrefixesIt()
    {
        var scope = new MutationScope(
            [0], [Parse("module A.B")], ["b.trulic"], ["/b.trulic"], null, [0], ["b.trulic"],
            new HashSet<string>(StringComparer.Ordinal) { "A.B" },
            new HashSet<string>(StringComparer.Ordinal) { "A", "A.B.C" });

        Assert.True(scope.Holds("A.B.F"));
        Assert.True(scope.Holds("A.B.Transitions.Ship"));
        Assert.False(scope.Holds("A.G"));
        Assert.False(scope.Holds("A.B.C.F"));
        Assert.True(scope.Holds("Unknown.F"));
        Assert.True(scope.Holds(""));
    }

    private static ModuleDecl Parse(string source)
    {
        var (module, diagnostics) = Trulic.Compiler.Syntax.TrulicParser.TryParse(source);
        Assert.True(module is not null, string.Join("\n", diagnostics.Select(d => d.Message)));
        return module!;
    }

    [Fact]
    public void AScopeWithHostCode_RunsEachVariantOnItsOwn_AndIsNotCached_AndAnotherScopeIs()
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
        File.WriteAllText(Path.Combine(directory, "Uses.trulic"), """
            module Probe.UsesExt

            import Probe.Ext

            pure Shift(n: Integer): Integer
              rejects ExternFault
              verify "shift" {
                (5) == 6
                (-5) == 0
              }
            {
              if (n < 0) {
                return 0;
              }
              return Offset(n);
            }
            """);
        var gradePath = Path.Combine(directory, "Grade.trulic");
        File.WriteAllText(gradePath, Grade);
        var result = MutationBaseline.Run(
            [Path.Combine(directory, "Ext.trulic"), Path.Combine(directory, "Uses.trulic"), gradePath]);
        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");

        // Host code can keep state across rows, so an outcome can depend on their order.
        var cacheRoot = Path.Combine(_tempDir, "cache");
        var stage = new CountingStage();
        using (var runner = new MutationRunner(stage))
            runner.Run(result.Value, Options(cacheRoot));
        var again = new CountingStage();
        using (var runner = new MutationRunner(again))
            runner.Run(result.Value, Options(cacheRoot));

        // A scope with host code runs over the whole system.
        var hostRuns = stage.ModuleSets.Count(set => set == "run Probe.Ext,Probe.UsesExt,Probe.BatchGrade");
        Assert.True(hostRuns > 0);
        Assert.Equal(stage.PerVariantRuns, hostRuns);
        Assert.True(stage.BatchRuns > 0);
        Assert.Equal(hostRuns, again.Executions);
        Assert.Equal(0, again.BatchRuns);
        Assert.Equal(
            stage.BatchRuns,
            Directory.GetFiles(Path.Combine(cacheRoot, ".trulic", "mutation-cache"), "*.json").Length);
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
            MutationScope scope,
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
                [], new Dictionary<string, IReadOnlyList<Trulic.Compiler.Lowering.EmittedBranchSite>>(), Executed: false);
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
        var icu = MutationOutcomeCache.ForRoot(_tempDir, "\u0131");
        var invariant = MutationOutcomeCache.ForRoot(_tempDir, "i");

        Assert.Equal(
            icu.Key(modules, "Probe.BatchGrade.Grade", selected),
            MutationOutcomeCache.ForRoot(_tempDir, "\u0131").Key(modules, "Probe.BatchGrade.Grade", selected));
        Assert.NotEqual(
            icu.Key(modules, "Probe.BatchGrade.Grade", selected),
            invariant.Key(modules, "Probe.BatchGrade.Grade", selected));
        Assert.Equal(MutationOutcomeCache.GlobalizationIdentity(), MutationOutcomeCache.GlobalizationIdentity());
    }

    [Fact]
    public void AMissingTarget_HasNoOutcomeCacheKey()
    {
        var baseline = Baseline(Grade);
        var cache = MutationOutcomeCache.ForRoot(_tempDir);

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
            MutationScope scope,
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
                    [], [], new Dictionary<string, IReadOnlyList<Trulic.Compiler.Lowering.EmittedBranchSite>>(), Executed: true);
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
