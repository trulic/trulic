using BenchmarkDotNet.Attributes;

namespace Trulic.Benchmarks;

/// <summary>Native policy assessment with a prepared baseline and populated outcome cache.</summary>
[MemoryDiagnoser]
[ShortRunJob]
public class NativePolicyMutationCacheBenchmarks
{
    private string _root = null!;
    private NativePolicyMutationFixture _cli = null!;
    private NativePolicyMutationFixture _lsp = null!;

    [GlobalSetup]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "trulic-native-cache-bench-" + Guid.NewGuid().ToString("N"));
        _cli = NativePolicyMutationFixture.Create("cli");
        _lsp = NativePolicyMutationFixture.Create("lsp");
        Populate(_cli, Path.Combine(_root, "cli"));
        Populate(_lsp, Path.Combine(_root, "lsp"));
    }

    private static void Populate(NativePolicyMutationFixture fixture, string root)
    {
        var variants = fixture.RunValidated(Environment.ProcessorCount, root);
        var entries = Directory.GetFiles(Path.Combine(root, ".trulic", "mutation-cache"), "*.json");
        if (entries.Length != variants)
            throw new InvalidOperationException("Every variant must have an outcome cache entry before measurement.");
    }

    [Benchmark]
    public int CliWarm() => _cli.RunValidated(Environment.ProcessorCount, Path.Combine(_root, "cli"));

    [Benchmark]
    public int LspWarm() => _lsp.RunValidated(Environment.ProcessorCount, Path.Combine(_root, "lsp"));

    [GlobalCleanup]
    public void Cleanup() => BenchmarkHelpers.DeleteDirectoryBestEffort(_root);
}
