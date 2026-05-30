using System.Diagnostics.CodeAnalysis;

namespace Trulic.Benchmarks;

/// <summary>
/// In-process smoke runner for the live-verification benchmark. Drives
/// <c>GlobalSetup</c>, every <c>[Benchmark]</c> method once (plus the
/// iteration-setup reset), and <c>GlobalCleanup</c>, returning a non-zero exit
/// code if anything throws.
///
/// <para>BenchmarkDotNet catches benchmark exceptions and still exits 0, so a
/// <c>--job Dry</c> run can't gate "the benchmark actually executes". This can:
/// CI invokes <c>Trulic.Benchmarks --smoke</c> so a broken benchmark (e.g.
/// setup reading a path never written to disk, the bug a review caught) fails
/// the build. Kept out of the test projects on purpose — referencing the
/// benchmark assembly from a test project would drag its harness code into the
/// coverage denominator.</para>
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Dev/CI smoke harness, exercised via `Trulic.Benchmarks --smoke` in CI, not by unit tests.")]
internal static class BenchmarkSmoke
{
    public static async Task<int> RunAsync()
    {
        var bench = new LspLiveVerificationBenchmarks();
        try
        {
            await bench.SetupAsync().ConfigureAwait(false);

            // SLO-surface benchmarks (async edit round trips).
            bench.ResetEditBaseline(); // [IterationSetup] for the edit benchmark
            await bench.EditFunctionBody_AffectsOneFunctionAsync().ConfigureAwait(false);
            await bench.EditUnrelatedComment_CacheHitOnlyAsync().ConfigureAwait(false);
            await bench.AddProofBlock_TriggersColdSmtAsync().ConfigureAwait(false);

            // Per-phase diagnostic benchmarks (synchronous).
            bench.Phase_ParseOnly();
            bench.Phase_SemanticOnly();
            bench.Phase_LogicHasher();
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"Benchmark smoke FAILED: {ex}").ConfigureAwait(false);
            return 1;
        }
        finally
        {
            bench.Cleanup();
        }

        await Console.Out.WriteLineAsync(
            "Benchmark smoke OK: LspLiveVerificationBenchmarks ran one iteration of each method.").ConfigureAwait(false);
        return 0;
    }
}
