using System.Text;
using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

/// <summary>
/// Benchmarks for SemanticAnalyzer.Analyze with varying module counts
/// and declaration densities using MVP-supported syntax.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class AnalysisBenchmarks
{
    private ModuleDecl _sharedModule = null!;
    private ModuleDecl _smallModule = null!;
    private ModuleDecl _mediumModule = null!;
    private ModuleDecl _largeModule = null!;
    private ModuleDecl[] _multipleModules = null!;

    [GlobalSetup]
    public void Setup()
    {
        _sharedModule = TrulicParser.Parse(
            File.ReadAllText(Path.Combine("examples", "Shared.trulic")));

        _smallModule = TrulicParser.Parse(GenerateModule("Bench.Small", types: 5, shapes: 2, unions: 1, functions: 2));
        _mediumModule = TrulicParser.Parse(GenerateModule("Bench.Medium", types: 25, shapes: 10, unions: 5, functions: 10));
        _largeModule = TrulicParser.Parse(GenerateModule("Bench.Large", types: 100, shapes: 30, unions: 15, functions: 30));

        _multipleModules = new ModuleDecl[5];
        for (int i = 0; i < 5; i++)
        {
            _multipleModules[i] = TrulicParser.Parse(
                GenerateModule($"Bench.Multi{i}", types: 10, shapes: 5, unions: 3, functions: 5));
        }
    }

    [Benchmark]
    public object Analyze_SingleModule_Shared()
    {
        return SemanticAnalyzer.Analyze([_sharedModule]);
    }

    [Benchmark]
    public object Analyze_SmallDeclarationCount()
    {
        return SemanticAnalyzer.Analyze([_smallModule]);
    }

    [Benchmark]
    public object Analyze_MediumDeclarationCount()
    {
        return SemanticAnalyzer.Analyze([_mediumModule]);
    }

    [Benchmark]
    public object Analyze_LargeDeclarationCount()
    {
        return SemanticAnalyzer.Analyze([_largeModule]);
    }

    [Benchmark]
    public object Analyze_FiveModules()
    {
        return SemanticAnalyzer.Analyze(_multipleModules);
    }

    [Benchmark]
    public object Analyze_SharedPlusSynthetic()
    {
        return SemanticAnalyzer.Analyze([_sharedModule, _smallModule, _mediumModule]);
    }

    private static string GenerateModule(string name, int types, int shapes, int unions, int functions)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"module {name}");
        sb.AppendLine();

        for (int i = 0; i < types; i++)
        {
            sb.AppendLine($"type Type{i}: String");
            sb.AppendLine($"  check value.length > 0 rejects InvalidType{i}(\"Cannot be empty\")");
            sb.AppendLine();
        }

        for (int i = 0; i < shapes; i++)
        {
            sb.AppendLine($"shape Shape{i} {{");
            sb.AppendLine("  Id: String");
            sb.AppendLine("  Name: String");
            sb.AppendLine("  Value: Integer");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        for (int i = 0; i < unions; i++)
        {
            sb.AppendLine($"union Status{i} {{");
            sb.AppendLine("  Active");
            sb.AppendLine("  Inactive");
            sb.AppendLine($"  Pending(Reason: String)");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        for (int i = 0; i < functions; i++)
        {
            sb.AppendLine($"pure Func{i}(a: Integer, b: Integer): Integer {{");
            sb.AppendLine("  let result = a + b");
            sb.AppendLine("  return result");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        return sb.ToString();
    }
}
