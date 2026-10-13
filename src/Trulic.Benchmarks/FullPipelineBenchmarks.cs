using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

/// <summary>
/// Measures parsing, analysis, and direct C# emission over independent modules.
/// Excludes project emission orchestration, manifests, Roslyn compilation, and verification.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class FullPipelineBenchmarks
{
    private string _sharedSource = null!;
    private string[] _modules1 = null!;
    private string[] _modules5 = null!;
    private string[] _modules10 = null!;
    private string[] _modules50 = null!;

    [GlobalSetup]
    public void Setup()
    {
        _sharedSource = File.ReadAllText(Path.Combine("examples", "Shared.trulic"));
        _modules1 = BenchmarkHelpers.GenerateModules(1, declsPerModule: 12);
        _modules5 = BenchmarkHelpers.GenerateModules(5, declsPerModule: 12);
        _modules10 = BenchmarkHelpers.GenerateModules(10, declsPerModule: 12);
        _modules50 = BenchmarkHelpers.GenerateModules(50, declsPerModule: 12);
    }

    [Benchmark(Baseline = true, Description = "Parse/analyze/direct emit: Shared")]
    public object EndToEnd_Shared()
    {
        var module = TrulicParser.Parse(_sharedSource);
        SemanticAnalyzer.Analyze([module]);
        return CSharpEmitter.Emit(module).ToList();
    }

    [Benchmark(Description = "Parse/analyze/direct emit: 1 module")]
    public object EndToEnd_1Module() => RunPipeline(_modules1);

    [Benchmark(Description = "Parse/analyze/direct emit: 5 modules")]
    public object EndToEnd_5Modules() => RunPipeline(_modules5);

    [Benchmark(Description = "Parse/analyze/direct emit: 10 modules")]
    public object EndToEnd_10Modules() => RunPipeline(_modules10);

    [Benchmark(Description = "Parse/analyze/direct emit: 50 modules")]
    public object EndToEnd_50Modules() => RunPipeline(_modules50);

    private static object RunPipeline(string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        SemanticAnalyzer.Analyze(modules);
        return modules.SelectMany(m => CSharpEmitter.Emit(m)).ToList();
    }
}
