using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

namespace Trulic.Benchmarks;

/// <summary>
/// Benchmarks for CSharpEmitter.Emit and XUnitTestEmitter.Emit.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class CodeGenBenchmarks
{
    private ModuleDecl _sharedModule = null!;
    private ModuleDecl _coreModule = null!;
    private ModuleDecl _eventsModule = null!;
    private ModuleDecl _advancedModule = null!;
    private ModuleDecl _governanceModule = null!;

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
    }

    // CSharpEmitter benchmarks per file
    [Benchmark]
    public object Emit_Shared() => CSharpEmitter.Emit(_sharedModule).ToList();

    [Benchmark]
    public object Emit_Core() => CSharpEmitter.Emit(_coreModule).ToList();

    [Benchmark]
    public object Emit_EventsAndProjections() => CSharpEmitter.Emit(_eventsModule).ToList();

    [Benchmark]
    public object Emit_AdvancedPatterns() => CSharpEmitter.Emit(_advancedModule).ToList();

    [Benchmark]
    public object Emit_Governance() => CSharpEmitter.Emit(_governanceModule).ToList();

    // XUnitTestEmitter benchmarks for files with verify blocks
    [Benchmark]
    public object TestEmit_Core() => XUnitTestEmitter.Emit(_coreModule).ToList();

    [Benchmark]
    public object TestEmit_EventsAndProjections() => XUnitTestEmitter.Emit(_eventsModule).ToList();

    [Benchmark]
    public object TestEmit_AdvancedPatterns() => XUnitTestEmitter.Emit(_advancedModule).ToList();

    // Full pipeline: parse -> analyze -> emit
    [Benchmark]
    public object FullPipeline_Core()
    {
        var source = File.ReadAllText(Path.Combine("examples", "Core.trulic"));
        var module = TrulicParser.Parse(source);
        var analyzer = new Trulic.Compiler.Analysis.SemanticAnalyzer();
        analyzer.Analyze([module]);
        return CSharpEmitter.Emit(module).ToList();
    }

    [Benchmark]
    public object FullPipeline_Governance()
    {
        var source = File.ReadAllText(Path.Combine("examples", "Governance.trulic"));
        var module = TrulicParser.Parse(source);
        var analyzer = new Trulic.Compiler.Analysis.SemanticAnalyzer();
        analyzer.Analyze([module]);
        return CSharpEmitter.Emit(module).ToList();
    }
}
