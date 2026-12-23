using BenchmarkDotNet.Attributes;

namespace Trulic.Benchmarks;

/// <summary>Native mutation assessment of the complete dogfooded CLI policy, with CI proof and equivalence settings.</summary>
[MemoryDiagnoser]
[ShortRunJob]
public class CliPolicyMutationBenchmarks
{
    private NativePolicyMutationFixture _fixture = null!;

    [GlobalSetup]
    public void Setup() => _fixture = NativePolicyMutationFixture.Create("cli");

    [Benchmark(Baseline = true)]
    public int Degree1() => _fixture.RunValidated(1);

    [Benchmark]
    public int Degree2() => _fixture.RunValidated(2);

    [Benchmark]
    public int Degree4() => _fixture.RunValidated(4);
}

/// <summary>Native mutation assessment of the complete dogfooded LSP policy, with CI proof and equivalence settings.</summary>
[MemoryDiagnoser]
[ShortRunJob]
public class LspPolicyMutationBenchmarks
{
    private NativePolicyMutationFixture _fixture = null!;

    [GlobalSetup]
    public void Setup() => _fixture = NativePolicyMutationFixture.Create("lsp");

    [Benchmark(Baseline = true)]
    public int Degree1() => _fixture.RunValidated(1);

    [Benchmark]
    public int Degree2() => _fixture.RunValidated(2);

    [Benchmark]
    public int Degree4() => _fixture.RunValidated(4);
}

/// <summary>All WorstOf variants over the complete verification policy baseline; this case does not measure parallel scaling.</summary>
[MemoryDiagnoser]
[ShortRunJob]
public class WorstOfPolicyMutationBenchmarks
{
    private NativePolicyMutationFixture _fixture = null!;

    [GlobalSetup]
    public void Setup() => _fixture = NativePolicyMutationFixture.Create("worstof");

    [Benchmark]
    public int Degree1() => _fixture.RunValidated(1);
}
