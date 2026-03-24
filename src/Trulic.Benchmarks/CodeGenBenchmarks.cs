using System.Text;
using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

namespace Trulic.Benchmarks;

/// <summary>
/// Benchmarks for CSharpEmitter.Emit and XUnitTestEmitter.Emit
/// using MVP-supported syntax.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class CodeGenBenchmarks
{
    private ModuleDecl _sharedModule = null!;
    private ModuleDecl _smallModule = null!;
    private ModuleDecl _mediumModule = null!;
    private ModuleDecl _largeModule = null!;
    private string _smallSource = null!;

    [GlobalSetup]
    public void Setup()
    {
        _sharedModule = TrulicParser.Parse(
            File.ReadAllText(Path.Combine("examples", "Shared.trulic")));

        _smallSource = GenerateModule("Bench.Small", types: 5, shapes: 3, unions: 2, functions: 3);
        _smallModule = TrulicParser.Parse(_smallSource);
        _mediumModule = TrulicParser.Parse(
            GenerateModule("Bench.Medium", types: 15, shapes: 8, unions: 5, functions: 8));
        _largeModule = TrulicParser.Parse(
            GenerateModule("Bench.Large", types: 50, shapes: 20, unions: 10, functions: 20));
    }

    // CSharpEmitter benchmarks
    [Benchmark]
    public object Emit_Shared() => CSharpEmitter.Emit(_sharedModule).ToList();

    [Benchmark]
    public object Emit_Small() => CSharpEmitter.Emit(_smallModule).ToList();

    [Benchmark]
    public object Emit_Medium() => CSharpEmitter.Emit(_mediumModule).ToList();

    [Benchmark]
    public object Emit_Large() => CSharpEmitter.Emit(_largeModule).ToList();

    // XUnitTestEmitter benchmarks
    [Benchmark]
    public object TestEmit_Shared() => XUnitTestEmitter.Emit(_sharedModule).ToList();

    [Benchmark]
    public object TestEmit_Small() => XUnitTestEmitter.Emit(_smallModule).ToList();

    [Benchmark]
    public object TestEmit_Medium() => XUnitTestEmitter.Emit(_mediumModule).ToList();

    // Full pipeline: parse -> analyze -> emit
    [Benchmark]
    public object FullPipeline_Small()
    {
        var module = TrulicParser.Parse(_smallSource);
        SemanticAnalyzer.Analyze([module]);
        return CSharpEmitter.Emit(module).ToList();
    }

    [Benchmark]
    public object FullPipeline_Shared()
    {
        var source = File.ReadAllText(Path.Combine("examples", "Shared.trulic"));
        var module = TrulicParser.Parse(source);
        SemanticAnalyzer.Analyze([module]);
        return CSharpEmitter.Emit(module).ToList();
    }

    private static string GenerateModule(string name, int types, int shapes, int unions, int functions)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"module {name}");
        sb.AppendLine();

        for (int i = 0; i < types; i++)
        {
            sb.AppendLine($"type Alias{i}: String");
            sb.AppendLine();
        }

        for (int i = 0; i < shapes; i++)
        {
            sb.AppendLine($"shape Shape{i} {{");
            sb.AppendLine("  Id: Uuid");
            sb.AppendLine("  Name: String");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        for (int i = 0; i < unions; i++)
        {
            sb.AppendLine($"union Status{i} {{");
            sb.AppendLine("  Active");
            sb.AppendLine("  Inactive");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        for (int i = 0; i < functions; i++)
        {
            sb.AppendLine($"pure Compute{i}(a: Integer, b: Integer): Integer {{");
            sb.AppendLine("  return a + b");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        return sb.ToString();
    }
}
