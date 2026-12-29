using System.Diagnostics;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Config;
using Trulic.Verification;

namespace Trulic.Benchmarks;

/// <summary>
/// Cold and warm <c>trulic check</c> (<see cref="FocusedCheck"/>) benchmarks on small (single-module) and
/// multi-module (<c>examples/</c>, 20 modules) projects, including single-edit failure time and full-build comparison
/// (#2112). Run with <c>--focused-check</c> to print cold/warm/full-build wall times, first-actionable-failure
/// latency, and selected-vs-full-build outcome parity.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class FocusedCheckBenchmarks
{
    private string _tempDir = null!;
    private string _smallWarmDir = null!;
    private string _smallColdDir = null!;
    private string _multiWarmDir = null!;
    private string _multiColdDir = null!;
    private string _multiEditedDir = null!;
    private string[] _smallFiles = null!;
    private string[] _multiFiles = null!;
    private string[] _multiEditedFiles = null!;
    private CheckSessionEngine _sessionEngine = null!;

    [GlobalSetup]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-bench-focused-check-" + Guid.NewGuid().ToString("N"));
        var examplesSource = Path.Combine(AppContext.BaseDirectory, "examples");
        if (!Directory.Exists(examplesSource))
            throw new InvalidOperationException("examples/ corpus is missing from the benchmark output directory.");

        _smallColdDir = Path.Combine(_tempDir, "small-cold");
        _smallWarmDir = Path.Combine(_tempDir, "small-warm");
        _multiColdDir = Path.Combine(_tempDir, "multi-cold");
        _multiWarmDir = Path.Combine(_tempDir, "multi-warm");
        _multiEditedDir = Path.Combine(_tempDir, "multi-edited");

        Directory.CreateDirectory(_smallColdDir);
        Directory.CreateDirectory(_smallWarmDir);
        File.Copy(Path.Combine(examplesSource, "Shipping.trulic"), Path.Combine(_smallColdDir, "Shipping.trulic"));
        File.WriteAllText(Path.Combine(_smallColdDir, "trulic.json"), "{}");
        File.Copy(Path.Combine(examplesSource, "Shipping.trulic"), Path.Combine(_smallWarmDir, "Shipping.trulic"));
        File.WriteAllText(Path.Combine(_smallWarmDir, "trulic.json"), "{}");

        CopyExamples(examplesSource, _multiColdDir);
        CopyExamples(examplesSource, _multiWarmDir);
        CopyExamples(examplesSource, _multiEditedDir);

        _smallFiles = Directory.GetFiles(_smallColdDir, "*.trulic");
        _multiFiles = Directory.GetFiles(_multiColdDir, "*.trulic");
        _multiEditedFiles = Directory.GetFiles(_multiEditedDir, "*.trulic");

        // Seed warm snapshots once in setup. Every benchmark runs with SaveSnapshot = false so the snapshot on disk
        // stays pristine across all iterations without any snapshot rewrite inside the timed region.
        var smallSeed = RunCheck(_smallWarmDir, new FocusedCheckRequest([]));
        if (smallSeed.HasAnyFailureOrError)
            throw new InvalidOperationException("Small warm seed failed.");

        var multiSeed = RunCheck(_multiWarmDir, new FocusedCheckRequest([]));
        if (multiSeed.HasAnyFailureOrError)
            throw new InvalidOperationException("Multi warm seed failed.");

        var editedSeed = RunCheck(_multiEditedDir, new FocusedCheckRequest([]));
        if (editedSeed.HasAnyFailureOrError)
            throw new InvalidOperationException("Multi edited seed failed.");

        var shippingPath = Path.Combine(_multiEditedDir, "Shipping.trulic");
        var original = File.ReadAllText(shippingPath);
        var edited = original.Replace(
            "const FreeShippingFrom: Decimal = 100.00",
            "const FreeShippingFrom: Decimal = 100.01",
            StringComparison.Ordinal);
        if (edited == original)
            throw new InvalidOperationException("Failed to edit Shipping.trulic threshold.");
        File.WriteAllText(shippingPath, edited);

        // Verify exact parity between focused check's selected outcomes and the full build on the edited tree.
        VerifySelectedMatchesFullBuild(_multiEditedDir, _multiEditedFiles);

        // Warm the in-memory verification session engine on the multi-module project.
        _sessionEngine = new CheckSessionEngine();
        var sessionSeed = RunSessionCheck(_sessionEngine, _multiWarmDir, new FocusedCheckRequest([], SaveSnapshot: false));
        if (sessionSeed.HasAnyFailureOrError)
            throw new InvalidOperationException("Multi warm session seed failed.");
    }

    [GlobalCleanup]
    public void Cleanup() => BenchmarkHelpers.DeleteDirectoryBestEffort(_tempDir);

    private static void CopyExamples(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.GetFiles(source, "*.trulic"))
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)));
        var configPath = Path.Combine(source, "trulic.json");
        if (File.Exists(configPath))
            File.Copy(configPath, Path.Combine(dest, "trulic.json"));
        else
            File.WriteAllText(Path.Combine(dest, "trulic.json"), "{}");
    }

    private static FocusedCheckResult RunCheck(string dir, FocusedCheckRequest request)
    {
        var root = TrulicRoot.Open(Path.Combine(dir, "trulic.json"));
        return FocusedCheck.RunProjectOnDisk(root, request, CancellationToken.None, sharedWatch: Stopwatch.StartNew());
    }

    private static FocusedCheckResult RunSessionCheck(CheckSessionEngine engine, string dir, FocusedCheckRequest request)
    {
        var root = TrulicRoot.Open(Path.Combine(dir, "trulic.json"));
        return engine.RunProjectOnDisk(root, request, CancellationToken.None, sharedWatch: Stopwatch.StartNew());
    }

    private static void VerifySelectedMatchesFullBuild(string editedDir, string[] editedFiles)
    {
        var focused = RunCheck(editedDir, new FocusedCheckRequest([], SaveSnapshot: false));
        if (focused.FreshResults.Count == 0 || focused.FirstActionableFailureMs is null)
            throw new InvalidOperationException("Expected fresh failing rows on the edited Shipping threshold.");

        var full = VerifyRunner.RunFiles(editedFiles, cacheRoot: null, config: TrulicProjectConfig.Empty, configDirectory: editedDir);
        var fullByKey = full.Results
            .Where(r => r.ClaimKind == Trulic.Runtime.Internal.Verification.ClaimKind.Verify)
            .ToDictionary(r => VerifyRun.ClaimKey(r.TargetFunction, r.EntryName), r => r.State, StringComparer.Ordinal);

        foreach (var r in focused.FreshResults)
        {
            var key = VerifyRun.ClaimKey(r.TargetFunction, r.EntryName);
            if (!fullByKey.TryGetValue(key, out var fullState) || fullState != r.State)
                throw new InvalidOperationException($"Selected outcome mismatch for {key}: focused={r.State}, full={fullState}.");
        }
    }

    [Benchmark(Baseline = true, Description = "Small (1 mod): cold check")]
    public int Small_Cold() =>
        RunCheck(_smallColdDir, new FocusedCheckRequest([], SaveSnapshot: false)).FreshResults.Count;

    [Benchmark(Description = "Small (1 mod): warm unchanged")]
    public int Small_Warm_Unchanged() =>
        RunCheck(_smallWarmDir, new FocusedCheckRequest([], SaveSnapshot: false)).ReusedResults.Count;

    [Benchmark(Description = "Small (1 mod): errors-only warm")]
    public bool Small_ErrorsOnly_Warm() =>
        RunCheck(_smallWarmDir, new FocusedCheckRequest([], ErrorsOnly: true, SaveSnapshot: false)).StoppedBySourceErrors;

    [Benchmark(Description = "Small (1 mod): full build (VerifyRunner)")]
    public int Small_FullBuild() =>
        VerifyRunner.RunFiles(_smallFiles, cacheRoot: null, config: TrulicProjectConfig.Empty, configDirectory: _smallColdDir).Results.Count;

    [Benchmark(Description = "Multi (20 mods): cold check")]
    public int Multi_Cold() =>
        RunCheck(_multiColdDir, new FocusedCheckRequest([], SaveSnapshot: false)).FreshResults.Count;

    [Benchmark(Description = "Multi (20 mods): warm unchanged")]
    public int Multi_Warm_Unchanged() =>
        RunCheck(_multiWarmDir, new FocusedCheckRequest([], SaveSnapshot: false)).ReusedResults.Count;

    [Benchmark(Description = "Multi (20 mods): named rule warm")]
    public int Multi_Named_Warm() =>
        RunCheck(_multiWarmDir, new FocusedCheckRequest(["Commerce.Shipping.ShippingFee"], SaveSnapshot: false)).ReusedResults.Count;

    [Benchmark(Description = "Multi (20 mods): single-rule threshold edit (fail)")]
    public int Multi_Warm_ThresholdEdit()
    {
        var result = RunCheck(_multiEditedDir, new FocusedCheckRequest([], SaveSnapshot: false));
        if (result.FreshResults.Count != 4 || result.FirstActionableFailureMs is null)
            throw new InvalidOperationException($"Expected 4 fresh rows with failure, got {result.FreshResults.Count} fresh.");
        return result.FreshResults.Count;
    }

    [Benchmark(Description = "Multi (20 mods): warm unchanged (in-memory session)")]
    public int Multi_Session_Warm_Unchanged() =>
        RunSessionCheck(_sessionEngine, _multiWarmDir, new FocusedCheckRequest([], SaveSnapshot: false)).ReusedResults.Count;

    [Benchmark(Description = "Multi (20 mods): single-rule threshold edit (in-memory session)")]
    public int Multi_Session_Warm_ThresholdEdit()
    {
        var result = RunSessionCheck(_sessionEngine, _multiEditedDir, new FocusedCheckRequest([], SaveSnapshot: false));
        if (result.FreshResults.Count != 4 || result.FirstActionableFailureMs is null)
            throw new InvalidOperationException($"Expected 4 fresh rows with failure, got {result.FreshResults.Count} fresh.");
        return result.FreshResults.Count;
    }

    [Benchmark(Description = "Multi (20 mods): full build (VerifyRunner)")]
    public int Multi_FullBuild() =>
        VerifyRunner.RunFiles(_multiFiles, cacheRoot: null, config: TrulicProjectConfig.Empty, configDirectory: _multiColdDir).Results.Count;

    /// <summary>Runs the small and multi-module cold/warm/edit/full-build measurements and publishes total latency and
    /// time-to-first-actionable-failure separately alongside selected-vs-full-build outcome parity.</summary>
    public static Task<int> MeasureAsync()
    {
        var bench = new FocusedCheckBenchmarks();
        bench.Setup();
        try
        {
            // Warm up JIT once before recording measurements.
            _ = bench.Small_Cold();
            _ = bench.Multi_Warm_ThresholdEdit();

            static (double TotalMs, double? FirstFailureMs, string Detail) Measure(Func<(long ElapsedMs, long? FirstFailMs, string Detail)> run, int iterations = 5)
            {
                var totals = new List<double>(iterations);
                var firstFails = new List<double>(iterations);
                var detail = "";
                for (var i = 0; i < iterations; i++)
                {
                    var sw = Stopwatch.StartNew();
                    var (_, firstMs, d) = run();
                    sw.Stop();
                    totals.Add(sw.Elapsed.TotalMilliseconds);
                    if (firstMs is { } f) firstFails.Add(f);
                    detail = d;
                }
                totals.Sort();
                firstFails.Sort();
                return (totals[totals.Count / 2], firstFails.Count > 0 ? firstFails[firstFails.Count / 2] : null, detail);
            }

            (string Label, (double TotalMs, double? FirstFailureMs, string Detail) Result)[] rows =
            [
                ("Small (1 mod): cold check", Measure(() => { var r = RunCheck(bench._smallColdDir, new FocusedCheckRequest([], SaveSnapshot: false)); return (r.ElapsedMs, r.FirstActionableFailureMs, $"{r.FreshResults.Count} fresh"); })),
                ("Small (1 mod): warm unchanged", Measure(() => { var r = RunCheck(bench._smallWarmDir, new FocusedCheckRequest([], SaveSnapshot: false)); return (r.ElapsedMs, r.FirstActionableFailureMs, $"{r.ReusedResults.Count} reused"); })),
                ("Small (1 mod): errors-only warm", Measure(() => { var r = RunCheck(bench._smallWarmDir, new FocusedCheckRequest([], ErrorsOnly: true, SaveSnapshot: false)); return (r.ElapsedMs, r.FirstActionableFailureMs, "errors-only"); })),
                ("Small (1 mod): full build (VerifyRunner)", Measure(() => { var r = VerifyRunner.RunFiles(bench._smallFiles, cacheRoot: null, config: TrulicProjectConfig.Empty, configDirectory: bench._smallColdDir); return (0, null, $"{r.Results.Count} claims"); }, iterations: 3)),
                ("Multi (20 mods): cold check", Measure(() => { var r = RunCheck(bench._multiColdDir, new FocusedCheckRequest([], SaveSnapshot: false)); return (r.ElapsedMs, r.FirstActionableFailureMs, $"{r.FreshResults.Count} fresh"); }, iterations: 3)),
                ("Multi (20 mods): warm unchanged", Measure(() => { var r = RunCheck(bench._multiWarmDir, new FocusedCheckRequest([], SaveSnapshot: false)); return (r.ElapsedMs, r.FirstActionableFailureMs, $"{r.ReusedResults.Count} reused"); })),
                ("Multi (20 mods): named rule warm", Measure(() => { var r = RunCheck(bench._multiWarmDir, new FocusedCheckRequest(["Commerce.Shipping.ShippingFee"], SaveSnapshot: false)); return (r.ElapsedMs, r.FirstActionableFailureMs, $"{r.ReusedResults.Count} reused"); })),
                ("Multi (20 mods): threshold edit (fail)", Measure(() => { var r = RunCheck(bench._multiEditedDir, new FocusedCheckRequest([], SaveSnapshot: false)); return (r.ElapsedMs, r.FirstActionableFailureMs, $"{r.FreshResults.Count} fresh, {r.FreshResults.Count(x => x.State == VerificationState.Failed)} failed"); })),
                ("Multi (20 mods): full build (VerifyRunner)", Measure(() => { var r = VerifyRunner.RunFiles(bench._multiFiles, cacheRoot: null, config: TrulicProjectConfig.Empty, configDirectory: bench._multiColdDir); return (0, null, $"{r.Results.Count} claims"); }, iterations: 3)),
            ];

            Console.WriteLine("| Scenario | Median Total (ms) | First Failure (ms) | Detail |");
            Console.WriteLine("| --- | ---: | ---: | --- |");
            foreach (var (label, res) in rows)
            {
                var first = res.FirstFailureMs is { } f ? f.ToString("F1", CultureInfo.InvariantCulture) : "—";
                Console.WriteLine($"| {label} | {res.TotalMs.ToString("F1", CultureInfo.InvariantCulture)} | {first} | {res.Detail} |");
            }
            Console.WriteLine("Selected-vs-full-build parity on edited Shipping threshold: VERIFIED.");
            return Task.FromResult(0);
        }
        finally
        {
            bench.Cleanup();
        }
    }
}
