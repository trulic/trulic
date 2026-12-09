using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Internal;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Contract tests for <see cref="ExecutionStage"/> — the promoted
/// emit → compile → collectible-ALC load → execute stage (ADR-0019 §Layout)
/// that <see cref="VerifyRunner"/> (phases 3–6) and
/// <see cref="IncrementalDriver"/> (phase B + execute) both sit on. Pins the
/// stage's own seams: entry-filter selection by exact executed counts, the
/// structural proof-cache opt-out (a stage run neither runs SMT tiers nor
/// touches a cache directory), and the collectible-ALC unload discipline.
/// Behaviour preservation of the two callers is pinned by their existing
/// suites, which this refactor must not touch.
/// </summary>
public sealed class ExecutionStageTests : IDisposable
{
    private readonly string _tempDir;

    public ExecutionStageTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    // Two targets with a known manifest shape: Classify contributes two
    // entries (one verify block, two assertions → _CaseN split) and carries
    // an `if` so emission records a branch site; Double contributes one.
    private const string TwoTargetSource = """
        module Test.Stage

        pure Classify(n: Integer): Integer
          verify "classify" {
            (5) == 1
            (0) == 0
          }
        {
          if (n > 0) {
            return 1;
          }
          return 0;
        }

        pure Double(n: Integer): Integer
          verify "double" {
            (2) == 4
          }
        {
          return n * 2;
        }
        """;

    // Verify + proof + conjecture on one function: the full VerifyRunner
    // discharges (and caches) the proof tiers; the stage must execute only
    // the verify row.
    private const string ProofSource = """
        module Test.StageCache

        pure Double(n: Integer): Integer
          verify "concrete" { (3) == 6 }
          verify "double is plus self" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n
          }
          verify "double sampled" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n
          }
        {
          return n * 2;
        }
        """;

    /// <summary>
    /// Parse + semantically analyse the fixture, asserting it is
    /// analysis-clean — the stage's contract starts at "analyzed module set
    /// in", and production never feeds it a module set with errors.
    /// </summary>
    private static (List<ModuleDecl> Modules, List<string> Paths) Analyze(
        params (string Path, string Source)[] files)
    {
        var modules = new List<ModuleDecl>();
        var paths = new List<string>();
        foreach (var (path, source) in files)
        {
            var (module, parseDiagnostics) = TrulicParser.TryParse(source);
            Assert.NotNull(module);
            Assert.DoesNotContain(parseDiagnostics, d => d.Severity == DiagnosticSeverity.Error);
            modules.Add(module!);
            paths.Add(path);
        }
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return (analysis.Modules.ToList(), paths);
    }

    private static ExecutionStage.RunFragment RunStage(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> paths,
        Func<Trulic.Runtime.Internal.Verification.VerifyEntry, bool>? entryFilter,
        Action<AssemblyLoadContext>? loadContextObserver = null)
    {
        return ExecutionStage.Run(
            modules, paths, config: null, VerificationPipeline.BuildReferences(),
            entryFilter, CancellationToken.None, loadContextObserver);
    }

    [Fact]
    public void Run_NullFilter_ExecutesEveryManifestEntry_WithExactPerTargetCounts()
    {
        var (modules, paths) = Analyze(("stage.trulic", TwoTargetSource));

        var fragment = RunStage(modules, paths, entryFilter: null);

        Assert.True(fragment.Executed);
        Assert.Empty(fragment.Diagnostics);
        Assert.Equal(3, fragment.Results.Count);
        var byTarget = fragment.Results
            .GroupBy(r => r.TargetFunction)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        Assert.Equal(2, byTarget.Count);
        Assert.Equal(2, byTarget["Test.Stage.Classify"]);
        Assert.Equal(1, byTarget["Test.Stage.Double"]);
        Assert.All(fragment.Results, r => Assert.Equal(VerificationState.Verified, r.State));

        // The emission-time branch tables ride the fragment: Classify's `if`
        // is one recorded decision point with its two outcomes.
        var site = Assert.Single(fragment.BranchTables["Test.Stage.Classify"]);
        Assert.Equal(Trulic.Compiler.Lowering.BranchSiteKind.If, site.Kind);
        Assert.Equal(2, site.Outcomes.Count);
    }

    [Fact]
    public void Run_EntryFilter_ExecutesExactlyTheSelectedEntries()
    {
        var (modules, paths) = Analyze(("stage.trulic", TwoTargetSource));

        var fragment = RunStage(
            modules, paths,
            entryFilter: e => e.TargetFunction == "Test.Stage.Classify");

        Assert.True(fragment.Executed);
        Assert.Equal(2, fragment.Results.Count);
        Assert.All(fragment.Results, r => Assert.Equal("Test.Stage.Classify", r.TargetFunction));
        Assert.DoesNotContain(fragment.Results, r => r.TargetFunction == "Test.Stage.Double");
    }

    [Fact]
    public void LoadedStage_ExecutesRepeatedSelections_AndRefusesUseAfterDispose()
    {
        // The warm half of the contract (the IncrementalDriver shape): one
        // Load, several filtered Execute calls against the same assembly.
        var (modules, paths) = Analyze(("stage.trulic", TwoTargetSource));

        var load = ExecutionStage.Load(
            modules, paths, config: null,
            VerificationPipeline.BuildReferences(), CancellationToken.None);

        Assert.NotNull(load.Stage);
        Assert.Empty(load.Diagnostics);
        try
        {
            var entries = load.Stage!.DiscoverManifestEntries();
            Assert.Equal(3, entries.Count);

            var doubleEntries = entries.Where(e => e.TargetFunction == "Test.Stage.Double").ToList();
            var first = load.Stage.Execute(doubleEntries, CancellationToken.None);
            // Executed names come from the results (the subject); the
            // selection side comes from the manifest — one side derived each.
            Assert.Equal(
                doubleEntries.Select(e => e.Name).ToList(),
                first.Select(r => r.EntryName).ToList());

            var classifyEntries = entries.Where(e => e.TargetFunction == "Test.Stage.Classify").ToList();
            var second = load.Stage.Execute(classifyEntries, CancellationToken.None);
            Assert.Equal(2, second.Count);
        }
        finally
        {
            load.Stage!.Dispose();
        }

        // Manifest delegates point into the unloaded ALC; running them after
        // Dispose must be a loud caller error, not a race with the unload.
        Assert.Throws<ObjectDisposedException>(() => load.Stage!.DiscoverManifestEntries());
        Assert.Throws<ObjectDisposedException>(
            () => load.Stage!.Execute(Array.Empty<Trulic.Runtime.Internal.Verification.VerifyEntry>(), CancellationToken.None));
    }

    [Fact]
    public void Run_NeverTouchesTheProofCache_AndExecutesNoSmtTiers()
    {
        // ADR-0019: the per-variant stage is emit → compile → load → execute.
        // Forall-claim discharge — and with it every proof-cache read
        // and write — stays with the stage's callers, so the stage API takes
        // no cache root at all: opt-out is structural, not a flag. This pins
        // the observable half of that claim: a cache populated by the full
        // runner is left byte-identical by a stage run over the same modules,
        // and no forall results appear in the fragment.
        var sourcePath = Path.Combine(_tempDir, "cached.trulic");
        File.WriteAllText(sourcePath, ProofSource);
        var full = VerifyRunner.RunFiles(new[] { sourcePath }, cacheRoot: _tempDir);
        Assert.Equal(2, full.Results.Count(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal)));
        var cacheDir = Path.Combine(_tempDir, ".trulic", "proof-cache");
        Assert.True(Directory.Exists(cacheDir));

        var before = SnapshotDirectory(_tempDir);
        Assert.Contains(before.Keys, k => k.Contains("proof-cache", StringComparison.Ordinal));

        var (modules, paths) = Analyze((sourcePath, ProofSource));
        var fragment = RunStage(modules, paths, entryFilter: null);

        Assert.True(fragment.Executed);
        // Exactly the one verify row — zero forall results.
        var only = Assert.Single(fragment.Results);
        Assert.Equal("Test.StageCache.Double", only.TargetFunction);
        Assert.Equal(0, fragment.Results.Count(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal)));

        var after = SnapshotDirectory(_tempDir);
        Assert.Equal(before.Keys.OrderBy(k => k, StringComparer.Ordinal),
                     after.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var (file, contents) in before)
            Assert.Equal(contents, after[file]);
    }

    [Fact]
    public void Run_UnloadsCollectibleAlc_ThatGcReclaims()
    {
        // Same collectible-ALC reclamation pattern VerifyRunnerTests pins for
        // the cold runner: observe the ALC via the stage's observer seam,
        // keep only a WeakReference, and assert GC can reclaim it after the
        // one-shot run disposed the stage.
        var alcRef = RunStageAndGetLoadContextWeakRef();

        for (int i = 0; i < 10 && alcRef.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        Assert.False(alcRef.IsAlive,
            "ExecutionStage's AssemblyLoadContext should be collectible and " +
            "reclaimed by GC after the one-shot run — otherwise every stage " +
            "run (and every future mutation variant) leaks an assembly.");
    }

    [Fact]
    public void Run_DisposesTheStage_WhenTheObserverThrows()
    {
        // A throwing observer must not skip disposal. GC reclamation cannot
        // pin this (an unreachable collectible ALC is collected without an
        // explicit Unload), so assert the deterministic half: Dispose must
        // INITIATE unload — observable via the Unloading event — even when
        // the observer throws. That is exactly the case that matters, because
        // a real observer that faults may also be one that captured the ALC,
        // and a captured, never-unloaded ALC is pinned forever.
        var (modules, paths) = Analyze(("stage.trulic", TwoTargetSource));

        AssemblyLoadContext? captured = null;
        var unloadInitiated = false;
        var thrown = Assert.Throws<InvalidOperationException>(() => ExecutionStage.Run(
            modules, paths, config: null, VerificationPipeline.BuildReferences(),
            entryFilter: null, CancellationToken.None,
            loadContextObserver: alc =>
            {
                captured = alc;
                alc.Unloading += _ => unloadInitiated = true;
                throw new InvalidOperationException("observer failure");
            }));

        Assert.Equal("observer failure", thrown.Message);
        Assert.NotNull(captured);
        Assert.True(unloadInitiated,
            "ExecutionStage.Run must dispose the stage (initiating ALC " +
            "unload) even when the loadContextObserver throws — otherwise a " +
            "faulting observer that captured the ALC leaks it forever.");
    }

    // Each row's call record names a value of a type the run's collectible
    // assembly declares: a shape argument, a shape result, an error variant
    // rejected, and an exception thrown in the body (review B3).
    private const string HeldValuesSource = """
        module Test.StageHeld

        shape Box {
          Value: Integer
        }

        error E { Negative }

        pure Wrap(n: Integer): Box
          verify "wrap" {
            (1) is { Value: 1 }
          }
        {
          return Box { Value: n };
        }

        pure Unwrap(b: Box): Integer
          verify "unwrap" {
            (Box { Value: 2 }) == 2
          }
        {
          return b.Value;
        }

        pure Check(n: Integer): Integer
          rejects E
          check n >= 0 rejects E.Negative
          verify "check" {
            (1) == 1
            (-1) rejects E.Negative
          }
        {
          return n;
        }

        pure Square(n: Integer): Integer
          verify "square" {
            (5000000000) == 0
          }
        {
          return n * n;
        }
        """;

    [Fact]
    public void Run_HeldResults_DoNotPinTheCollectibleAlc()
    {
        // Review B3: a caller that keeps the results past the run (the LSP's
        // state store keeps each entry's latest) must not keep the run's
        // collectible ALC alive. The call records are the results' part that
        // names the run's values; they hold the values rendered, not the
        // values.
        var (alcRef, results) = RunStageAndHoldResults();

        for (int i = 0; i < 10 && alcRef.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        Assert.False(alcRef.IsAlive,
            "A kept VerificationResult must not keep its run's collectible " +
            "AssemblyLoadContext alive: each kept result would pin its " +
            "generation's assembly.");
        GC.KeepAlive(results);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, IReadOnlyList<VerificationResult>) RunStageAndHoldResults()
    {
        var (modules, paths) = Analyze(("held.trulic", HeldValuesSource));

        WeakReference? weak = null;
        var fragment = ExecutionStage.Run(
            modules, paths, config: null, VerificationPipeline.BuildReferences(),
            entryFilter: null, CancellationToken.None,
            loadContextObserver: alc => weak = new WeakReference(alc));

        Assert.True(fragment.Executed);
        Assert.Equal(
            ["Test.StageHeld.Wrap(1) Returned Box { Value = 1 }",
             "Test.StageHeld.Unwrap(Box { Value = 2 }) Returned 2",
             "Test.StageHeld.Check(1) Returned 1",
             "Test.StageHeld.Check(-1) Rejected Negative",
             "Test.StageHeld.Square(5000000000) Threw Arithmetic operation resulted in an overflow."],
            fragment.Results.OrderBy(r => r.Line).Select(r => string.Join("; ", (r.Calls ?? []).Select(c =>
                $"{c.Function}({string.Join(", ", c.Arguments)}) {c.Exit} {c.Result}"))));
        return (weak!, fragment.Results);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RunStageAndGetLoadContextWeakRef()
    {
        var (modules, paths) = Analyze(("stage.trulic", TwoTargetSource));

        AssemblyLoadContext? captured = null;
        var fragment = ExecutionStage.Run(
            modules, paths, config: null, VerificationPipeline.BuildReferences(),
            entryFilter: null, CancellationToken.None,
            loadContextObserver: alc => captured = alc);

        Assert.True(fragment.Executed);
        Assert.NotNull(captured);
        Assert.True(captured!.IsCollectible,
            "Stage's ALC must be created with isCollectible: true");
        var weak = new WeakReference(captured);
        captured = null;
        return weak;
    }

    /// <summary>Relative path → file bytes for every file under <paramref name="root"/>.</summary>
    private static Dictionary<string, byte[]> SnapshotDirectory(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(
                p => Path.GetRelativePath(root, p),
                File.ReadAllBytes,
                StringComparer.Ordinal);
}
