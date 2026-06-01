using BenchmarkDotNet.Attributes;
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
/// <para>Setup runs the real pipeline once per corpus so the results carry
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

        (_smallModules, _smallResults) = ExecuteCorpus("small.trulic", BuildBranchingModule("Bench.TraceSmall", functions: 10));
        (_largeModules, _largeResults) = ExecuteCorpus("large.trulic", BuildBranchingModule("Bench.TraceLarge", functions: 100));
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>10 branching functions × 3 executed rows.</summary>
    [Benchmark(Baseline = true, Description = "Trace coverage check: 10 functions")]
    public object Check_10Functions() => TraceCoverageChecker.Check(_smallModules, _smallResults);

    /// <summary>100 branching functions × 3 executed rows.</summary>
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
        return ([module!], run.Results);
    }

    /// <summary>
    /// <paramref name="functions"/> branching functions whose three verify
    /// rows exercise both branches, so every function records distinct traces
    /// the way TCC-compliant real code does.
    /// </summary>
    private static string BuildBranchingModule(string moduleName, int functions)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"module {moduleName}");
        sb.AppendLine();
        for (int i = 0; i < functions; i++)
        {
            sb.AppendLine($"pure Classify{i}(a: Integer, b: Integer): Integer");
            sb.AppendLine("  verify \"both branches\" {");
            sb.AppendLine("    (3, 1) == 4");
            sb.AppendLine("    (1, 3) == 3");
            sb.AppendLine("    (0, 0) == 0");
            sb.AppendLine("  }");
            sb.AppendLine("{");
            sb.AppendLine("  if (a > b) {");
            sb.AppendLine("    return a + b;");
            sb.AppendLine("  } else {");
            sb.AppendLine("    return a * b;");
            sb.AppendLine("  }");
            sb.AppendLine("}");
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
