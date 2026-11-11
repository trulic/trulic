using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class DocumentationJsonBenchmarks
{
    private DocSystem _single = null!;
    private ModuleDecl[] _multiModule = null!;
    private AnalysisResult _multiResult = null!;
    private DocSystem _multi = null!;

    [GlobalSetup]
    public void Setup()
    {
        var small = TrulicParser.Parse(BenchmarkHelpers.GenerateModule("Bench.Doc",
            types: 5, shapes: 3, unions: 2, functions: 5, traits: 1, tags: 2));
        _single = DocSystemBuilder.Build([small], SemanticAnalyzer.Analyze([small])).System;

        var modules = BenchmarkHelpers.GenerateModules(5)
            .Select(TrulicParser.Parse).ToArray();
        _multiModule = modules;
        _multiResult = SemanticAnalyzer.Analyze(modules);
        _multi = DocSystemBuilder.Build(_multiModule, _multiResult).System;
    }

    [Benchmark(Description = "JSON Doc: single module")]
    public string SingleModule() => DocumentationJsonEmitter.Emit(_single);

    [Benchmark(Description = "JSON Doc: 5 modules")]
    public string MultiModule() => DocumentationJsonEmitter.Emit(_multi);

    /// <summary>The doc model every format renders, built from the modules (#1381).</summary>
    [Benchmark(Description = "Doc model: 5 modules")]
    public DocSystem BuildModel() => DocSystemBuilder.Build(_multiModule, _multiResult).System;
}
