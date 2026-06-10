using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class AnalysisBenchmarks
{
    private ModuleDecl _sharedModule = null!;
    private ModuleDecl _smallModule = null!;
    private ModuleDecl _mediumModule = null!;
    private ModuleDecl _largeModule = null!;
    private ModuleDecl[] _fiveModules = null!;
    private ModuleDecl _withImportModule = null!;
    private ModuleDecl _v03Module = null!;

    [GlobalSetup]
    public void Setup()
    {
        _v03Module = TrulicParser.Parse(
            BenchmarkHelpers.GenerateModuleWithV03Features("Bench.V03"));

        _sharedModule = TrulicParser.Parse(
            File.ReadAllText(Path.Combine("examples", "Shared.trulic")));

        _smallModule = TrulicParser.Parse(BenchmarkHelpers.GenerateModule("Bench.Small",
            types: 5, shapes: 2, unions: 1, functions: 2, traits: 1));
        _mediumModule = TrulicParser.Parse(BenchmarkHelpers.GenerateModule("Bench.Medium",
            types: 25, shapes: 10, unions: 5, functions: 10, traits: 3, errors: 2));
        _largeModule = TrulicParser.Parse(BenchmarkHelpers.GenerateModule("Bench.Large",
            types: 100, shapes: 30, unions: 15, functions: 30, traits: 5, errors: 5, tags: 3));

        _fiveModules = BenchmarkHelpers.GenerateModules(5)
            .Select(TrulicParser.Parse).ToArray();

        // Module that imports from Shared. Declared under Examples.* because
        // only examples may import the examples corpus (#277, TRULIC2051).
        _withImportModule = TrulicParser.Parse("""
            module Examples.BenchImporter

            import Examples.Shared { Money, Email }

            shape Order {
              Id: Uuid
              Total: Money
              Contact: Email
            }
            """);
    }

    [Benchmark(Baseline = true)]
    public object Analyze_Shared() => SemanticAnalyzer.Analyze([_sharedModule]);

    [Benchmark]
    public object Analyze_Small() => SemanticAnalyzer.Analyze([_smallModule]);

    [Benchmark]
    public object Analyze_Medium() => SemanticAnalyzer.Analyze([_mediumModule]);

    [Benchmark]
    public object Analyze_Large() => SemanticAnalyzer.Analyze([_largeModule]);

    [Benchmark]
    public object Analyze_FiveModules() => SemanticAnalyzer.Analyze(_fiveModules);

    // Cross-module import resolution
    [Benchmark]
    public object Analyze_WithImport() =>
        SemanticAnalyzer.Analyze([_sharedModule, _withImportModule]);

    // v0.3: generics, implement blocks, table exhaustiveness, event call-graph
    [Benchmark]
    public object Analyze_V03Features() => SemanticAnalyzer.Analyze([_v03Module]);
}
