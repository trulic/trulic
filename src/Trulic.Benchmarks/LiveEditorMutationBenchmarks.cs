using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Config;
using Trulic.Lsp;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using Policy = Trulic.Lsp.MutationFeedbackPolicy;

namespace Trulic.Benchmarks;

/// <summary>
/// Larger-workspace live editor mutation benchmarks over the full root system
/// (<c>src/</c>, <c>examples/</c>, <c>stdlib/</c>) for each edit class (#1463).
/// Records every stage — plan, baseline rows, prepare, cache lookup, evaluator check,
/// execute, and publish — and verifies that pure edits reuse the warm driver's
/// instrumented baseline with zero second baseline compile.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class LiveEditorMutationBenchmarks : IDisposable
{
    private string _repoRoot = null!;
    private string _coldCacheRoot = null!;
    private string _warmCacheRoot = null!;
    private TrulicProjectConfig _config = null!;

    private TrulicWorkspace _workspace = null!;
    private EditCase _leafCase = null!;
    private EditCase _crossFileCase = null!;
    private EditCase _hostCase = null!;
    private readonly Dictionary<string, LiveMutationRunRecord> _stageRecords = new(StringComparer.Ordinal);

    /// <summary>
    /// Runs every edit class once (after setup) and prints the 7-stage timing
    /// breakdown (plan, baseline rows, prepare, cache lookup, evaluator check, execute,
    /// publish) as a Markdown table.
    /// </summary>
    internal static async Task<int> PrintStageBreakdownAsync()
    {
        var sw = Stopwatch.StartNew();
        using var bench = new LiveEditorMutationBenchmarks();
        await Console.Error.WriteLineAsync($"[{sw.Elapsed.TotalSeconds:F1}s] SetupAsync...").ConfigureAwait(false);
        await bench.SetupAsync().ConfigureAwait(false);
        await Console.Error.WriteLineAsync($"[{sw.Elapsed.TotalSeconds:F1}s] PureLeafEdit_ColdCacheAsync...").ConfigureAwait(false);
        await bench.PureLeafEdit_ColdCacheAsync().ConfigureAwait(false);
        await Console.Error.WriteLineAsync($"[{sw.Elapsed.TotalSeconds:F1}s] PureLeafEdit_WarmCacheAsync...").ConfigureAwait(false);
        await bench.PureLeafEdit_WarmCacheAsync().ConfigureAwait(false);
        await Console.Error.WriteLineAsync($"[{sw.Elapsed.TotalSeconds:F1}s] PureCrossFileEdit_WithCallersAsync...").ConfigureAwait(false);
        await bench.PureCrossFileEdit_WithCallersAsync().ConfigureAwait(false);
        await Console.Error.WriteLineAsync($"[{sw.Elapsed.TotalSeconds:F1}s] HostScopeEdit_ExternInScopeAsync...").ConfigureAwait(false);
        await bench.HostScopeEdit_ExternInScopeAsync().ConfigureAwait(false);
        await Console.Error.WriteLineAsync($"[{sw.Elapsed.TotalSeconds:F1}s] Done.").ConfigureAwait(false);

        await Console.Out.WriteLineAsync(
            "| Edit class | Warm driver | Baseline loads | Compiled modules | Rows | Plan ms | Baseline ms | Prepare ms | Cache ms | Check ms | Execute ms | Publish ms | Total ms |")
            .ConfigureAwait(false);
        await Console.Out.WriteLineAsync(
            "|---|---|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|")
            .ConfigureAwait(false);

        foreach (var (name, record) in bench._stageRecords)
        {
            var t = record.Timings;
            var total = t.PlanMs + t.BaselineRowsMs + t.PrepareMs + t.CacheLookupMs + t.CheckMs + t.ExecuteMs + t.PublishMs;
            var line = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "| {0} | {1} | {2} | {3} | {4} | {5:F2} | {6:F2} | {7:F2} | {8:F2} | {9:F2} | {10:F2} | {11:F2} | {12:F2} |",
                name, record.UsedWarmDriver, record.BaselineLoadCount, record.CompiledModules.Count, record.ExecutedRows.Count,
                t.PlanMs, t.BaselineRowsMs, t.PrepareMs, t.CacheLookupMs, t.CheckMs, t.ExecuteMs, t.PublishMs, total);
            await Console.Out.WriteLineAsync(line).ConfigureAwait(false);
        }
        return 0;
    }

    [GlobalSetup]
    public async Task SetupAsync()
    {
        _repoRoot = FindRepoRoot();
        _coldCacheRoot = Path.Combine(Path.GetTempPath(), "trulic-bench-live-mut-cold-" + Guid.NewGuid().ToString("N"));
        _warmCacheRoot = Path.Combine(Path.GetTempPath(), "trulic-bench-live-mut-warm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_coldCacheRoot);
        Directory.CreateDirectory(_warmCacheRoot);

        var configPath = Path.Combine(_repoRoot, TrulicProjectConfigLoader.FileName);
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        _config = config;

        _workspace = new TrulicWorkspace { WorkspaceFolder = _repoRoot, ProjectConfig = _config };
        _workspace.InitializeRoot(_repoRoot, _config.Exclude, configPath);

        _leafCase = PrepareEditCase(
            Path.Combine(_repoRoot, "src", "Trulic.Lsp", "ProgressPolicy.trulic"),
            "secondsSinceUpdate <= 30",
            "secondsSinceUpdate < 31",
            "Trulic.Lsp.ProgressPolicy",
            "MutationProgressIsLive",
            warmDriver: true);

        _crossFileCase = PrepareEditCase(
            Path.Combine(_repoRoot, "examples", "Shared.trulic"),
            "if (value < min)",
            "if (value <= min)",
            "Examples.Shared",
            "Clamp",
            warmDriver: true);

        _hostCase = PrepareEditCase(
            Path.Combine(_repoRoot, "stdlib", "Digests.trulic"),
            "check value.Length == 32 rejects InvalidSha256Digest",
            "check value.Length >= 32 rejects InvalidSha256Digest",
            "Standard.Digests",
            "Sha256Digest",
            warmDriver: false);

        // Pre-populate the warm cache directory with one run of the leaf edit.
        _ = await RunEditCaseAsync("warmup", _leafCase, _warmCacheRoot).ConfigureAwait(false);
        _stageRecords.Remove("warmup");
    }

    [GlobalCleanup]
    public void Cleanup() => Dispose();

    public void Dispose()
    {
        BenchmarkHelpers.DeleteDirectoryBestEffort(_coldCacheRoot);
        BenchmarkHelpers.DeleteDirectoryBestEffort(_warmCacheRoot);
        GC.SuppressFinalize(this);
    }

    [Benchmark(Description = "Live mutation: pure leaf edit (cold cache, root system)")]
    public async Task<int> PureLeafEdit_ColdCacheAsync()
    {
        var freshCache = Path.Combine(_coldCacheRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(freshCache);
        try
        {
            return await RunEditCaseAsync(nameof(PureLeafEdit_ColdCacheAsync), _leafCase, freshCache)
                .ConfigureAwait(false);
        }
        finally
        {
            BenchmarkHelpers.DeleteDirectoryBestEffort(freshCache);
        }
    }

    [Benchmark(Description = "Live mutation: pure leaf edit (warm cache hit, root system)")]
    public Task<int> PureLeafEdit_WarmCacheAsync() =>
        RunEditCaseAsync(nameof(PureLeafEdit_WarmCacheAsync), _leafCase, _warmCacheRoot);

    [Benchmark(Description = "Live mutation: cross-file pure edit with callers (root system)")]
    public async Task<int> PureCrossFileEdit_WithCallersAsync()
    {
        var freshCache = Path.Combine(_coldCacheRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(freshCache);
        try
        {
            return await RunEditCaseAsync(nameof(PureCrossFileEdit_WithCallersAsync), _crossFileCase, freshCache)
                .ConfigureAwait(false);
        }
        finally
        {
            BenchmarkHelpers.DeleteDirectoryBestEffort(freshCache);
        }
    }

    [Benchmark(Description = "Live mutation: host C# scope edit (uncached whole-system)")]
    public Task<int> HostScopeEdit_ExternInScopeAsync() =>
        RunEditCaseAsync(nameof(HostScopeEdit_ExternInScopeAsync), _hostCase, _coldCacheRoot);

    private EditCase PrepareEditCase(
        string filePath,
        string find,
        string replace,
        string moduleName,
        string declName,
        bool warmDriver)
    {
        var uri = TrulicWorkspace.PathToUri(filePath);
        var original = _workspace.GetDocumentContent(uri)
            ?? throw new InvalidOperationException($"{filePath} missing from root system.");
        var edited = original.Replace(find, replace, StringComparison.Ordinal);
        if (edited == original)
            throw new InvalidOperationException($"Failed to prepare edit for {filePath}.");

        return new EditCase(uri, original, edited, moduleName, declName, warmDriver);
    }

    private async Task<int> RunEditCaseAsync(string name, EditCase editCase, string cacheRoot)
    {
        var runs = new ConcurrentQueue<LiveMutationRunRecord>();

        _workspace.OpenDocument(editCase.Uri, editCase.Original, version: 1);
        IncrementalDriver? warmDriver = null;
        HashSet<string>? shardModules = null;

        try
        {
            using var executor = new WarmDriverExecutor(
                () => (warmDriver, shardModules),
                cacheRoot);
            using var mutation = new LiveMutationCoordinator(
                executor,
                TimeProvider.System,
                idleDelay: TimeSpan.Zero,
                maxWorkers: LiveMutationCoordinator.DefaultMaxWorkers,
                onBatchCompleted: runs.Enqueue);

            mutation.Initialize(_workspace);

            _workspace.UpdateDocument(editCase.Uri, editCase.Edited, version: 2);
            if (editCase.ExpectWarmDriver)
            {
                var allModules = TrulicLanguageServer.CollectWorkspaceModules(_workspace);
                var component = ImportGraphPartitioner.Partition(allModules)
                    .First(c => c.Members.Any(m => string.Equals(m.FilePath, editCase.Uri, StringComparison.Ordinal)));
                warmDriver = IncrementalDriver.Create(
                    component.Members,
                    configuredSeverities: () => _config);
                var instant = warmDriver.ListEntries().Where(e => e.Kind == EntryKind.Verify).ToList();
                _ = warmDriver.ExecuteEntries(instant);
                shardModules = component.Members.Select(m => m.Module.Name).ToHashSet(StringComparer.Ordinal);
            }

            mutation.OnWorkspaceChanged(_workspace, editCase.Uri);

            var deadline = System.DateTime.UtcNow + TimeSpan.FromSeconds(120);
            while (true)
            {
                var currentState = mutation.GetLiveEvidence(_workspace, editCase.ModuleName, editCase.DeclName).State;
                if (currentState is Policy.LiveEvidenceState.Variants.Current)
                    break;
                if (currentState is Policy.LiveEvidenceState.Variants.UnavailableClosureErrors
                    or Policy.LiveEvidenceState.Variants.UnavailableOwnRowsFailed
                    or Policy.LiveEvidenceState.Variants.UnavailableFolderModuleNames
                    or Policy.LiveEvidenceState.Variants.UnavailableNoRoot
                    or Policy.LiveEvidenceState.Variants.UnavailableCheckFailed)
                {
                    throw new InvalidOperationException(
                        $"Live mutation benchmark '{name}' reached {currentState} instead of Current for {editCase.ModuleName}.{editCase.DeclName}.");
                }
                if (System.DateTime.UtcNow > deadline)
                    throw new TimeoutException($"Live mutation benchmark '{name}' did not settle within 120s (last state: {currentState}).");
                await Task.Delay(5).ConfigureAwait(false);
            }
            await mutation.WorkIdle.ConfigureAwait(false);
        }
        finally
        {
            warmDriver?.Dispose();
            _workspace.CloseDocument(editCase.Uri);
        }

        var targetFqn = editCase.ModuleName + "." + editCase.DeclName;
        var matching = runs.FirstOrDefault(r => r.Targets.Contains(targetFqn, StringComparer.Ordinal))
            ?? throw new InvalidOperationException($"No batch record found for {targetFqn} in '{name}'.");

        if (editCase.ExpectWarmDriver && !matching.UsedWarmDriver)
            throw new InvalidOperationException($"Expected warm driver reuse for '{name}'.");
        if (editCase.ExpectWarmDriver && matching.BaselineLoadCount != 1)
            throw new InvalidOperationException(
                $"Expected zero second baseline compile (load count 1) for '{name}', got {matching.BaselineLoadCount}.");

        _stageRecords[name] = matching;
        return matching.ExecutedRows.Count;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, TrulicProjectConfigLoader.FileName))
                && Directory.Exists(Path.Combine(dir.FullName, "src"))
                && Directory.Exists(Path.Combine(dir.FullName, "examples"))
                && Directory.Exists(Path.Combine(dir.FullName, "stdlib")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Trulic repository root containing trulic.json, src/, examples/, and stdlib/.");
    }

    private sealed record EditCase(
        string Uri,
        string Original,
        string Edited,
        string ModuleName,
        string DeclName,
        bool ExpectWarmDriver);

    private sealed class WarmDriverExecutor : ILiveMutationExecutor
    {
        private readonly LiveMutationExecutor _inner;
        private readonly string _cacheRoot;

        public WarmDriverExecutor(
            Func<(IncrementalDriver? Driver, HashSet<string>? ShardModules)> driverProvider,
            string cacheRoot)
        {
            _cacheRoot = cacheRoot;
            _inner = new LiveMutationExecutor((runModules, configDir, ct) =>
            {
                var (driver, shardModules) = driverProvider();
                if (driver is not null
                    && shardModules is not null
                    && shardModules.IsSupersetOf(runModules))
                {
                    return Task.FromResult<WarmMutationBaseline?>(
                        driver.CaptureMutationBaseline(runModules, configDir, ct));
                }
                return Task.FromResult<WarmMutationBaseline?>(null);
            });
        }

        public Task<LiveMutationBatchOutput> ExecuteAsync(
            LiveMutationBatchRequest request,
            CancellationToken cancellationToken) =>
            _inner.ExecuteAsync(request with { RootPath = _cacheRoot }, cancellationToken);

        public void Dispose() => _inner.Dispose();
    }
}
