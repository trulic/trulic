using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

/// <summary>
/// Benchmarks for SemanticAnalyzer.Analyze with varying module counts
/// and declaration densities.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class AnalysisBenchmarks
{
    private ModuleDecl _sharedModule = null!;
    private ModuleDecl _coreModule = null!;
    private ModuleDecl _eventsModule = null!;
    private ModuleDecl _advancedModule = null!;
    private ModuleDecl _governanceModule = null!;

    private ModuleDecl _smallModule = null!;
    private ModuleDecl _mediumModule = null!;
    private ModuleDecl _largeModule = null!;

    [GlobalSetup]
    public void Setup()
    {
        _sharedModule = TrulicParser.Parse(
            File.ReadAllText(Path.Combine("examples", "Shared.trulic")));
        _coreModule = TrulicParser.Parse(
            File.ReadAllText(Path.Combine("examples", "Core.trulic")));
        _eventsModule = TrulicParser.Parse(
            File.ReadAllText(Path.Combine("examples", "EventsAndProjections.trulic")));
        _advancedModule = TrulicParser.Parse(
            File.ReadAllText(Path.Combine("examples", "AdvancedPatterns.trulic")));
        _governanceModule = TrulicParser.Parse(
            File.ReadAllText(Path.Combine("examples", "Governance.trulic")));

        _smallModule = TrulicParser.Parse(GenerateModule("Bench.Small", 5));
        _mediumModule = TrulicParser.Parse(GenerateModule("Bench.Medium", 25));
        _largeModule = TrulicParser.Parse(GenerateModule("Bench.Large", 100));
    }

    [Benchmark]
    public object Analyze_SingleModule_Shared()
    {
        var analyzer = new SemanticAnalyzer();
        return analyzer.Analyze([_sharedModule]);
    }

    [Benchmark]
    public object Analyze_SingleModule_Core()
    {
        var analyzer = new SemanticAnalyzer();
        return analyzer.Analyze([_coreModule]);
    }

    [Benchmark]
    public object Analyze_TwoModules_SharedAndCore()
    {
        var analyzer = new SemanticAnalyzer();
        return analyzer.Analyze([_sharedModule, _coreModule]);
    }

    [Benchmark]
    public object Analyze_AllExampleModules()
    {
        var analyzer = new SemanticAnalyzer();
        return analyzer.Analyze([
            _sharedModule, _coreModule, _eventsModule,
            _advancedModule, _governanceModule
        ]);
    }

    [Benchmark]
    public object Analyze_SmallDeclarationCount()
    {
        var analyzer = new SemanticAnalyzer();
        return analyzer.Analyze([_smallModule]);
    }

    [Benchmark]
    public object Analyze_MediumDeclarationCount()
    {
        var analyzer = new SemanticAnalyzer();
        return analyzer.Analyze([_mediumModule]);
    }

    [Benchmark]
    public object Analyze_LargeDeclarationCount()
    {
        var analyzer = new SemanticAnalyzer();
        return analyzer.Analyze([_largeModule]);
    }

    private static string GenerateModule(string name, int typeCount)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"module {name}");
        sb.AppendLine();
        for (int i = 0; i < typeCount; i++)
        {
            sb.AppendLine($"type Type{i}: String");
            sb.AppendLine($"  check value.length > 0 rejects InvalidType{i}(\"Cannot be empty\")");
            sb.AppendLine();
        }
        // Add a shape referencing some types
        sb.AppendLine("shape Container {");
        sb.AppendLine("  Id: String");
        sb.AppendLine("  Name: String");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
