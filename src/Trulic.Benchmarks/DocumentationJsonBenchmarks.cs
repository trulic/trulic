using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class DocumentationJsonBenchmarks
{
    private ModuleDecl[] _singleModule = null!;
    private AnalysisResult _singleResult = null!;
    private ModuleDecl[] _multiModule = null!;
    private AnalysisResult _multiResult = null!;

    [GlobalSetup]
    public void Setup()
    {
        var small = TrulicParser.Parse(BenchmarkHelpers.GenerateModule("Bench.Doc",
            types: 5, shapes: 3, unions: 2, functions: 5, traits: 1, tags: 2));
        _singleModule = [small];
        _singleResult = SemanticAnalyzer.Analyze(_singleModule);

        var modules = BenchmarkHelpers.GenerateModules(5)
            .Select(TrulicParser.Parse).ToArray();
        _multiModule = modules;
        _multiResult = SemanticAnalyzer.Analyze(modules);
    }

    [Benchmark(Description = "JSON Doc: single module")]
    public string SingleModule() =>
        DocumentationJsonEmitter.Emit(_singleModule, _singleResult);

    [Benchmark(Description = "JSON Doc: 5 modules")]
    public string MultiModule() =>
        DocumentationJsonEmitter.Emit(_multiModule, _multiResult);
}
