using System.Text;
using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

/// <summary>
/// End-to-end pipeline benchmarks: .trulic source -> C# output,
/// including scaling tests with synthetic module counts.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class FullPipelineBenchmarks
{
    private string _coreSource = null!;
    private string[] _syntheticModules1 = null!;
    private string[] _syntheticModules5 = null!;
    private string[] _syntheticModules10 = null!;
    private string[] _syntheticModules50 = null!;

    [GlobalSetup]
    public void Setup()
    {
        _coreSource = File.ReadAllText(Path.Combine("examples", "Core.trulic"));
        _syntheticModules1 = GenerateSyntheticModules(1);
        _syntheticModules5 = GenerateSyntheticModules(5);
        _syntheticModules10 = GenerateSyntheticModules(10);
        _syntheticModules50 = GenerateSyntheticModules(50);
    }

    [Benchmark(Baseline = true)]
    public object EndToEnd_SingleFile()
    {
        var module = TrulicParser.Parse(_coreSource);
        var analyzer = new SemanticAnalyzer();
        analyzer.Analyze([module]);
        return CSharpEmitter.Emit(module).ToList();
    }

    [Benchmark]
    public object EndToEnd_AllExamples()
    {
        var sources = new[]
        {
            File.ReadAllText(Path.Combine("examples", "Shared.trulic")),
            File.ReadAllText(Path.Combine("examples", "Core.trulic")),
            File.ReadAllText(Path.Combine("examples", "EventsAndProjections.trulic")),
            File.ReadAllText(Path.Combine("examples", "AdvancedPatterns.trulic")),
            File.ReadAllText(Path.Combine("examples", "Governance.trulic")),
        };

        var modules = sources.Select(TrulicParser.Parse).ToList();
        var analyzer = new SemanticAnalyzer();
        analyzer.Analyze(modules);
        return modules.SelectMany(CSharpEmitter.Emit).ToList();
    }

    [Benchmark]
    public object EndToEnd_Synthetic_1Module() => RunSyntheticPipeline(_syntheticModules1);

    [Benchmark]
    public object EndToEnd_Synthetic_5Modules() => RunSyntheticPipeline(_syntheticModules5);

    [Benchmark]
    public object EndToEnd_Synthetic_10Modules() => RunSyntheticPipeline(_syntheticModules10);

    [Benchmark]
    public object EndToEnd_Synthetic_50Modules() => RunSyntheticPipeline(_syntheticModules50);

    private static object RunSyntheticPipeline(string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var analyzer = new SemanticAnalyzer();
        analyzer.Analyze(modules);
        return modules.SelectMany(CSharpEmitter.Emit).ToList();
    }

    private static string[] GenerateSyntheticModules(int count)
    {
        var modules = new string[count];
        for (int i = 0; i < count; i++)
        {
            modules[i] = GenerateModule($"Bench.Module{i}", typesPerModule: 10, shapesPerModule: 3);
        }
        return modules;
    }

    private static string GenerateModule(string name, int typesPerModule, int shapesPerModule)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"module {name}");
        sb.AppendLine();

        for (int i = 0; i < typesPerModule; i++)
        {
            sb.AppendLine($"type Type{i}: String");
            sb.AppendLine($"  check value.length > 0 rejects InvalidType{i}(\"Cannot be empty\")");
            sb.AppendLine();
        }

        for (int i = 0; i < shapesPerModule; i++)
        {
            sb.AppendLine($"shape Shape{i} {{");
            sb.AppendLine("  Id: String");
            sb.AppendLine("  Name: String");
            sb.AppendLine("  Value: Integer");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        sb.AppendLine("pure Transform(input: String): String {");
        sb.AppendLine("  return input");
        sb.AppendLine("}");

        return sb.ToString();
    }
}
