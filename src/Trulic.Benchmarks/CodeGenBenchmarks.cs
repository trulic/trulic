using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class CodeGenBenchmarks
{
    private ModuleDecl _sharedModule = null!;
    private ModuleDecl _smallModule = null!;
    private ModuleDecl _mediumModule = null!;
    private ModuleDecl _largeModule = null!;
    private ModuleDecl _withVerifyModule = null!;
    private string _sharedSource = null!;
    private ModuleDecl _v03Module = null!;

    [GlobalSetup]
    public void Setup()
    {
        _v03Module = TrulicParser.Parse(
            BenchmarkHelpers.GenerateModuleWithV03Features("Bench.V03"));

        _sharedSource = File.ReadAllText(Path.Combine("examples", "Shared.trulic"));
        _sharedModule = TrulicParser.Parse(_sharedSource);

        _smallModule = TrulicParser.Parse(BenchmarkHelpers.GenerateModule("Bench.Small",
            types: 5, shapes: 3, unions: 2, functions: 3, traits: 1, tags: 1, errors: 1));
        _mediumModule = TrulicParser.Parse(BenchmarkHelpers.GenerateModule("Bench.Medium",
            types: 15, shapes: 8, unions: 5, functions: 8, traits: 2, tags: 2, errors: 2));
        _largeModule = TrulicParser.Parse(BenchmarkHelpers.GenerateModule("Bench.Large",
            types: 50, shapes: 20, unions: 10, functions: 20, traits: 4, tags: 3, errors: 4));

        // Module with verify blocks for TestEmitter benchmarking
        _withVerifyModule = TrulicParser.Parse(BenchmarkHelpers.GenerateModule("Bench.Verify",
            functions: 5, errors: 2, withVerify: true));
    }

    // CSharpEmitter scaling
    [Benchmark(Baseline = true)]
    public object Emit_Shared() => CSharpEmitter.Emit(_sharedModule).ToList();

    [Benchmark]
    public object Emit_Small() => CSharpEmitter.Emit(_smallModule).ToList();

    [Benchmark]
    public object Emit_Medium() => CSharpEmitter.Emit(_mediumModule).ToList();

    [Benchmark]
    public object Emit_Large() => CSharpEmitter.Emit(_largeModule).ToList();

    // ManifestEmitter — with actual verify blocks (replaces XUnitTestEmitter)
    [Benchmark]
    public object ManifestEmit_WithVerify() => ManifestEmitter.Emit(_withVerifyModule).ToList();

    [Benchmark]
    public object ManifestEmit_NoVerify() => ManifestEmitter.Emit(_sharedModule).ToList();

    // v0.3: generics, implement blocks, indexed paths, emits
    [Benchmark]
    public object Emit_V03Features() => CSharpEmitter.Emit(_v03Module).ToList();

    // Full pipeline (no I/O — source pre-loaded)
    [Benchmark]
    public object FullPipeline_Shared()
    {
        var module = TrulicParser.Parse(_sharedSource);
        SemanticAnalyzer.Analyze([module]);
        return CSharpEmitter.Emit(module).ToList();
    }
}
