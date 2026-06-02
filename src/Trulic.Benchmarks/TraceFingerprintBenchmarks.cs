using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Benchmarks;

/// <summary>
/// Execution-trace fingerprinting benchmarks (#42, ADR-0002): the
/// post-execution <see cref="TraceCoverageChecker"/> pass that groups
/// executed verify rows by target function, hashes their recorded
/// branch-trace sequences, and enforces the TCC-scaled distinct-trace
/// requirement (TRULIC3005).
///
/// <para>The corpus uses deep-branching functions (TCC = 5, so
/// <c>RequiredDistinctTraces = 2</c>): functions below that threshold are
/// skipped by the checker (<c>required &lt;= 1</c>), and a benchmark over
/// them would measure only the grouping preamble, not the fingerprinting
/// work. Setup runs the real pipeline once per corpus so the results carry
/// genuine recorded trace hashes; the benchmarks measure the checker pass
/// itself, which runs after every <c>compile verify</c> and on every live
/// verification cycle (#276).</para>
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class TraceFingerprintBenchmarks
{
    private string _tempDir = null!;
    private IReadOnlyList<ModuleDecl> _smallModules = null!;
    private IReadOnlyList<VerificationResult> _smallResults = null!;
    private IReadOnlyList<ModuleDecl> _largeModules = null!;
    private IReadOnlyList<VerificationResult> _largeResults = null!;

    [GlobalSetup]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-bench-trace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);

        (_smallModules, _smallResults) = ExecuteCorpus("small.trulic",
            BenchmarkHelpers.GenerateModule("Bench.TraceSmall", functions: 10, withVerify: true, deepBranching: true));
        (_largeModules, _largeResults) = ExecuteCorpus("large.trulic",
            BenchmarkHelpers.GenerateModule("Bench.TraceLarge", functions: 100, withVerify: true, deepBranching: true));
    }

    [GlobalCleanup]
    public void Cleanup() => BenchmarkHelpers.DeleteDirectoryBestEffort(_tempDir);

    /// <summary>10 deep-branching functions × 2 executed rows.</summary>
    [Benchmark(Baseline = true, Description = "Trace coverage check: 10 functions")]
    public object Check_10Functions() => TraceCoverageChecker.Check(_smallModules, _smallResults);

    /// <summary>100 deep-branching functions × 2 executed rows.</summary>
    [Benchmark(Description = "Trace coverage check: 100 functions")]
    public object Check_100Functions() => TraceCoverageChecker.Check(_largeModules, _largeResults);

    // ----- Helpers

    /// <summary>
    /// Run the corpus through the full runtime once and keep both the parsed
    /// modules and the executed results (with their recorded trace hashes).
    /// </summary>
    private (IReadOnlyList<ModuleDecl> Modules, IReadOnlyList<VerificationResult> Results) ExecuteCorpus(
        string fileName, string source)
    {
        var path = Path.Combine(_tempDir, fileName);
        File.WriteAllText(path, source);

        var run = VerifyRunner.RunFiles([path]);
        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException(
                $"Trace benchmark corpus '{fileName}' has {errors.Count} compiler error(s); first: {errors[0].Code} {errors[0].Message}");
        if (run.Results.Count == 0 || run.Results.All(r => r.TraceHashes is null))
            throw new InvalidOperationException(
                $"Trace benchmark corpus '{fileName}' produced no trace hashes; the checker would have nothing to fingerprint.");

        var (module, _) = TrulicParser.TryParse(source);

        // Guard the benchmark's claim: every generated function must clear the
        // checker's `required <= 1` skip so the measured region performs real
        // fingerprinting. Without this, a generator change (or a TCC-formula
        // change) could silently turn this back into a benchmark of nothing.
        var belowThreshold = module!.Declarations.OfType<FunctionDecl>()
            .Where(f => ComplexityAnalyzer.RequiredDistinctTraces(f) < 2)
            .Select(f => f.Name)
            .ToList();
        if (belowThreshold.Count > 0)
            throw new InvalidOperationException(
                $"Trace benchmark corpus '{fileName}' has {belowThreshold.Count} function(s) below the " +
                $"distinct-trace threshold (e.g. '{belowThreshold[0]}'); the checker would skip them and " +
                "the benchmark would not measure fingerprinting work.");

        return ([module], run.Results);
    }
}
