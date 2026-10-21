using BenchmarkDotNet.Attributes;
using Trulic.Verification;

namespace Trulic.Benchmarks;

/// <summary>
/// Test-explorer / CI export benchmarks: serializing a verification run's
/// <see cref="VerificationResult"/> records into the TRX (Visual Studio Test
/// Explorer, <c>dotnet test</c>) and JUnit (CI) formats. The execution side is
/// covered by <see cref="VerificationRuntimeBenchmarks"/>; this measures the
/// reporting side, which scales with the number of verify/proof entries and so
/// is the part a large project feels at the end of every <c>trulic compile
/// --report</c>. TRX additionally hashes (SHA-256) each entry for a stable
/// per-test id, a real per-entry cost at scale.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class TestResultExportBenchmarks
{
    private IReadOnlyList<VerificationResult> _small = null!;
    private IReadOnlyList<VerificationResult> _large = null!;

    [GlobalSetup]
    public void Setup()
    {
        _small = BuildResults(200);
        _large = BuildResults(5000);
    }

    [Benchmark(Baseline = true, Description = "TRX export: 200 entries")]
    public string Trx_Small() => TrxExporter.ToTrx(_small);

    [Benchmark(Description = "TRX export: 5000 entries")]
    public string Trx_Large() => TrxExporter.ToTrx(_large);

    [Benchmark(Description = "JUnit export: 200 entries")]
    public string JUnit_Small() => JUnitExporter.ToJUnitXml(_small);

    [Benchmark(Description = "JUnit export: 5000 entries")]
    public string JUnit_Large() => JUnitExporter.ToJUnitXml(_large);

    // ----- Helpers

    /// <summary>
    /// A realistic mix of outcomes so the exporters exercise every per-entry
    /// branch: passing rows (the common case), failed rows carrying
    /// Message/Actual/Expected detail, refusals, and unverified rows.
    /// </summary>
    private static VerificationResult[] BuildResults(int count)
    {
        var results = new VerificationResult[count];
        for (var i = 0; i < count; i++)
        {
            var state = (i % 10) switch
            {
                8 => VerificationState.Failed,
                9 => VerificationState.Refused,
                7 => VerificationState.Unverified,
                _ => VerificationState.Verified,
            };
            var moduleIndex = i % 20;
            var entryName = $"Module{moduleIndex}.Function{i}_verify_case{i % 3}";
            var sourceFile = $"src/Module{moduleIndex}.trulic";
            var line = 10 + (i % 40);
            var targetFunction = $"Module{moduleIndex}.Function{i}";

            results[i] = state == VerificationState.Failed
                ? new VerificationResult(
                    EntryName: entryName,
                    SourceFile: sourceFile,
                    Line: line,
                    Column: 5,
                    State: state,
                    Message: "assertion did not hold",
                    Actual: (i * 2).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Expected: (i * 2 + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    TargetFunction: targetFunction)
                : new VerificationResult(
                    EntryName: entryName,
                    SourceFile: sourceFile,
                    Line: line,
                    Column: 5,
                    State: state,
                    Message: state == VerificationState.Refused ? "decimal rounding refusal" : null,
                    TargetFunction: targetFunction);
        }
        return results;
    }
}
