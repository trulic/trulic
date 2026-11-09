using System.Collections.Concurrent;
using Trulic.Compiler.Ast;
using Trulic.Lsp.Verification;
using Trulic.Testing;
using Trulic.Verification;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// Concurrency / lifecycle tests for <see cref="DriverPool"/> (ADR-0004
/// §multi-driver), driven through an injected fake-driver factory so the
/// per-import-closure sharding, the global SMT cap, and superseded-shard
/// disposal can be exercised deterministically without real solver time.
///
/// <para>These pin that the pool serialises its shard maps while routing
/// edits (concurrent edits across files must not corrupt them), that
/// <c>maxParallelSmt</c> is enforced workspace-wide rather than per shard, and
/// that superseded shards are not disposed synchronously on the edit
/// path.</para>
/// </summary>
public class DriverPoolConcurrencyTests
{
    [Fact]
    public async Task ConcurrentEditsAcrossDisjointFiles_DoNotCorruptShardMaps()
    {
        // Two disjoint modules => two shards. Hammering ApplyEditAsync for both
        // files concurrently drives Reconcile (which clears/repopulates the
        // shard maps) from two threads at once. Without the pool lock this
        // throws / corrupts; with it, every edit completes and routes correctly.
        var factory = new RecordingDriverFactory(VcTier.Instant);
        using var pool = NewPool(factory);

        var all = new[] { File("a.trulic", "A"), File("b.trulic", "B") };
        var moduleA = all[0].Module;
        var moduleB = all[1].Module;

        for (int round = 0; round < 40; round++)
        {
            var editA = Task.Run(() => pool.ApplyEditAsync(all, "a.trulic", moduleA, default));
            var editB = Task.Run(() => pool.ApplyEditAsync(all, "b.trulic", moduleB, default));
            var results = await Task.WhenAll(editA, editB);

            // Each edit's Instant tier resolved to exactly its file's obligation.
            Assert.Equal("a.trulic", Assert.Single(results[0]).SourceFile);
            Assert.Equal("b.trulic", Assert.Single(results[1]).SourceFile);
        }

        // Two stable shards, no leaks from the concurrent reconciles.
        Assert.Equal(2, pool.CurrentEntries.Count);
    }

    [Fact]
    public async Task SharedSmtPool_CapsConcurrentDischarges_AcrossShards()
    {
        // maxParallelSmt: 1 over two disjoint shards. The first file's Fast
        // discharge takes the only permit and parks; the second file's must not
        // start until the first releases it — the cap is workspace-wide, not per
        // shard.
        var factory = new RecordingDriverFactory(VcTier.Fast);
        using var pool = NewPool(factory, maxParallelSmt: 1);

        var all = new[] { File("a.trulic", "A"), File("b.trulic", "B") };

        await pool.ApplyEditAsync(all, "a.trulic", all[0].Module, default);
        var driverA = factory.ForFile("a.trulic");
        Assert.True(await driverA.WaitForExecuteEnteredAsync(), "First shard's discharge never started.");

        await pool.ApplyEditAsync(all, "b.trulic", all[1].Module, default);
        var driverB = factory.ForFile("b.trulic");
        await Task.Delay(500);
        Assert.False(driverB.ExecuteEntered,
            "Second shard ran a discharge while the shared SMT permit was held — the cap is per shard, not global.");

        driverA.ReleaseGate();
        Assert.True(await driverB.WaitForExecuteEnteredAsync(),
            "Second shard's discharge did not start once the shared permit was freed.");
        driverB.ReleaseGate();
    }

    [Fact]
    public async Task SupersededShards_AreDisposed_WhenTopologyMerges()
    {
        // Start with two disjoint files (two shards), then edit B so it imports
        // A: the closures merge into one component, superseding both original
        // shards. Their drivers must be disposed (off the edit path) so warm
        // state / assemblies don't leak.
        var factory = new RecordingDriverFactory(VcTier.Instant);
        using var pool = NewPool(factory);

        var disjoint = new[] { File("a.trulic", "A"), File("b.trulic", "B") };
        await pool.ApplyEditAsync(disjoint, "a.trulic", disjoint[0].Module, default);
        await pool.ApplyEditAsync(disjoint, "b.trulic", disjoint[1].Module, default);

        var driverA = factory.ForFile("a.trulic");
        var driverB = factory.ForFile("b.trulic");
        Assert.False(driverA.Disposed);
        Assert.False(driverB.Disposed);

        // B now imports A -> single merged component.
        var bImportsA = File("b.trulic", "B", importsModule: "A");
        var merged = new[] { File("a.trulic", "A"), bImportsA };
        await pool.ApplyEditAsync(merged, "b.trulic", bImportsA.Module, default);

        // Disposal is off-lock (background); poll briefly.
        Assert.True(await SpinUntilAsync(() => driverA.Disposed && driverB.Disposed),
            "Superseded shard drivers were not disposed after the topology merge.");
        // One merged shard now owns both files.
        Assert.Equal(2, pool.CurrentEntries.Count);
        Assert.Single(factory.All, d => !d.Disposed);
    }

    [Fact]
    public async Task RemovingTransitivelyImportedModule_InvalidatesDependents()
    {
        // #401 case 5: a chain Top -> Mid -> Common is one import closure (one
        // shard). Removing the transitively-imported leaf (Common) changes the
        // closure membership, so the shard is superseded — its driver disposed —
        // and the dependents (Mid, Top) are rebuilt on a fresh driver.
        var factory = new RecordingDriverFactory(VcTier.Instant);
        using var pool = NewPool(factory);

        var common = File("common.trulic", "Common");
        var mid = File("mid.trulic", "Mid", importsModule: "Common");
        var top = File("top.trulic", "Top", importsModule: "Mid");
        var all = new[] { common, mid, top };

        await pool.ApplyEditAsync(all, "common.trulic", common.Module, default);
        await pool.ApplyEditAsync(all, "mid.trulic", mid.Module, default);
        await pool.ApplyEditAsync(all, "top.trulic", top.Module, default);

        // One shard owns the whole closure.
        var driverBefore = factory.ForFile("top.trulic");
        Assert.Same(driverBefore, factory.ForFile("mid.trulic"));
        Assert.Same(driverBefore, factory.ForFile("common.trulic"));
        Assert.False(driverBefore.Disposed);

        // Remove the transitively-imported leaf.
        var remaining = new[] { mid, top };
        await pool.RemoveModuleAsync(remaining, "common.trulic");

        Assert.True(await SpinUntilAsync(() => driverBefore.Disposed),
            "Removing a transitively-imported module did not invalidate (dispose) its dependents' shard.");

        // Dependents rebuilt on a fresh, live driver — the invalidation took.
        // (The rebuilt shard is cold until the next edit runs a cycle on it, so
        // its live driver, not a scheduler snapshot, is what evidences the rebuild.)
        var driverAfter = factory.ForFile("top.trulic");
        Assert.NotSame(driverBefore, driverAfter);
        Assert.False(driverAfter.Disposed);
        Assert.Same(driverAfter, factory.ForFile("mid.trulic"));
        // Exactly one live driver remains (the rebuilt Mid+Top shard); the old
        // closure's driver is gone. Common no longer participates.
        Assert.Single(factory.All, d => !d.Disposed);
        Assert.DoesNotContain("Common", driverAfter.ListEntries().Select(e => e.TargetFunction));
    }

    [Fact]
    public async Task Dispose_DisposesLiveShards_AndDoesNotThrow()
    {
        var factory = new RecordingDriverFactory(VcTier.Instant);
        var pool = NewPool(factory);
        var all = new[] { File("a.trulic", "A"), File("b.trulic", "B") };
        await pool.ApplyEditAsync(all, "a.trulic", all[0].Module, default);
        await pool.ApplyEditAsync(all, "b.trulic", all[1].Module, default);

        pool.Dispose();
        pool.Dispose(); // idempotent

        Assert.All(factory.All, d => Assert.True(d.Disposed));
    }

    // ----- helpers --------------------------------------------------------

    private static DriverPool NewPool(RecordingDriverFactory factory, int? maxParallelSmt = null) =>
        new(maxParallelSmt,
            cacheRoot: null,
            publishDecoration: _ => { },
            publishResult: _ => { },
            publishRunDiagnostics: (_, _) => { },
            configuredSeverities: null,
            driverFactory: factory.Create);

    private static (string FilePath, ModuleDecl Module) File(
        string path, string moduleName, string? importsModule = null)
    {
        var imports = importsModule is null
            ? Array.Empty<ImportDecl>()
            : new[] { new ImportDecl(importsModule, null, Array.Empty<string>(), new SourceLocation(1, 1)) };
        var module = new ModuleDecl(
            moduleName, imports, Array.Empty<AstNode>(), null, new SourceLocation(1, 1));
        return (path, module);
    }

    private static async Task<bool> SpinUntilAsync(Func<bool> condition)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < HangGuard.Bound)
            await Task.Delay(20);
        return condition();
    }

    /// <summary>
    /// Builds one <see cref="RecordingFakeDriver"/> per component and records it
    /// keyed by every member file, so a test can recover the driver a given
    /// file was routed to and assert on its lifecycle.
    /// </summary>
    private sealed class RecordingDriverFactory
    {
        private readonly VcTier _tier;
        private readonly ConcurrentDictionary<string, RecordingFakeDriver> _byFile = new(StringComparer.Ordinal);
        public ConcurrentBag<RecordingFakeDriver> All { get; } = new();

        public RecordingDriverFactory(VcTier tier) => _tier = tier;

        public RecordingFakeDriver Create(IReadOnlyList<(string FilePath, ModuleDecl Module)> modules)
        {
            var driver = new RecordingFakeDriver(modules, _tier);
            All.Add(driver);
            foreach (var (file, _) in modules)
                _byFile[file] = driver;
            return driver;
        }

        public RecordingFakeDriver ForFile(string file) => _byFile[file];
    }

    /// <summary>
    /// An <see cref="IIncrementalDriver"/> reporting one entry per owned file.
    /// Instant entries resolve immediately; Fast entries park at a gate (like
    /// the scheduler concurrency suite's fake) so a test can hold a discharge
    /// in flight and assert on cross-shard SMT-pool contention.
    /// </summary>
    private sealed class RecordingFakeDriver : IIncrementalDriver
    {
        private readonly VcTier _tier;
        private readonly SemaphoreSlim _executeEntered = new(0);
        private readonly SemaphoreSlim _gate = new(0);
        private readonly Dictionary<string, ulong> _hashes = new(StringComparer.Ordinal);
        private List<(string File, string Target)> _entries;
        private ulong _bump;

        public volatile bool Disposed;
        public volatile bool ExecuteEntered;

        public RecordingFakeDriver(IReadOnlyList<(string FilePath, ModuleDecl Module)> modules, VcTier tier)
        {
            _tier = tier;
            _entries = modules.Select(m => (m.FilePath, m.Module.Name)).ToList();
            foreach (var (_, target) in _entries)
                _hashes[target] = ++_bump;
        }

        public Task<bool> WaitForExecuteEnteredAsync() => _executeEntered.WaitAsync(HangGuard.Bound);
        public void ReleaseGate() => _gate.Release();

        public void ApplyEdit(string filePath, ModuleDecl newModule)
        {
            // Track the (possibly new) file -> target mapping and bump its hash
            // so the scheduler marks it affected this cycle.
            var target = newModule.Name;
            if (_entries.All(e => !string.Equals(e.File, filePath, StringComparison.Ordinal)))
                _entries.Add((filePath, target));
            else
                _entries = _entries
                    .Select(e => string.Equals(e.File, filePath, StringComparison.Ordinal) ? (filePath, target) : e)
                    .ToList();
            _hashes[target] = ++_bump;
        }

        public void RemoveModule(string filePath)
        {
            foreach (var e in _entries.Where(e => string.Equals(e.File, filePath, StringComparison.Ordinal)).ToList())
                _hashes.Remove(e.Target);
            _entries = _entries.Where(e => !string.Equals(e.File, filePath, StringComparison.Ordinal)).ToList();
        }

        public IReadOnlyList<EntryDescriptor> ListEntries() =>
            _entries.Select(e => new EntryDescriptor(
                e.Target + "_v", e.File, Line: 1, Column: 1, TargetFunction: e.Target,
                Kind: EntryKind.Verify, Tier: _tier, LogicHash: _hashes[e.Target])).ToList();

        public IReadOnlyDictionary<string, ulong> CurrentTargetHashes() =>
            new Dictionary<string, ulong>(_hashes, StringComparer.Ordinal);

        public DriverRun ExecuteEntries(
            IEnumerable<EntryDescriptor> requested, CancellationToken cancellationToken = default)
        {
            var list = requested.ToList();
            if (!list.All(d => d.Tier == VcTier.Instant))
            {
                ExecuteEntered = true;
                _executeEntered.Release();
                var index = WaitHandle.WaitAny(
                    new[] { _gate.AvailableWaitHandle, cancellationToken.WaitHandle },
                    HangGuard.GateBound);
                if (index == WaitHandle.WaitTimeout)
                    throw new TimeoutException("the test never released the gate");
                if (index == 1 || cancellationToken.IsCancellationRequested)
                    cancellationToken.ThrowIfCancellationRequested();
            }
            return new DriverRun(Array.Empty<CompilerDiagnostic>(), Results(list));
        }

        private static List<VerificationResult> Results(IReadOnlyList<EntryDescriptor> batch) =>
            batch.Select(e => new VerificationResult(
                e.Name, e.SourceFile, e.Line, e.Column,
                VerificationState.Verified, TargetFunction: e.TargetFunction)).ToList();

        public void Dispose() => Disposed = true;
    }
}
