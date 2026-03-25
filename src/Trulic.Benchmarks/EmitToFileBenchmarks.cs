using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

namespace Trulic.Benchmarks;

/// <summary>
/// Measures the full emit-to-file pipeline: parse → analyze → emit C# → write to disk.
/// This is the real-world cost of the MSBuild pre-build approach.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class EmitToFileBenchmarks
{
    private string _sharedSource = null!;
    private string[] _modules5 = null!;
    private string _outputDir = null!;

    [GlobalSetup]
    public void Setup()
    {
        _sharedSource = File.ReadAllText(Path.Combine("examples", "Shared.trulic"));
        _modules5 = BenchmarkHelpers.GenerateModules(5, declsPerModule: 12);
        _outputDir = Path.Combine(Path.GetTempPath(), "trulic-bench-emit");
        Directory.CreateDirectory(_outputDir);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_outputDir))
            Directory.Delete(_outputDir, recursive: true);
    }

    [IterationSetup]
    public void IterationSetup()
    {
        // Clean output dir between iterations for consistent file I/O
        foreach (var file in Directory.GetFiles(_outputDir, "*.cs", SearchOption.AllDirectories))
            File.Delete(file);
    }

    [Benchmark(Baseline = true)]
    public int EmitToMemory_Shared()
    {
        var module = TrulicParser.Parse(_sharedSource);
        SemanticAnalyzer.Analyze([module]);
        return CSharpEmitter.Emit(module).Count();
    }

    [Benchmark]
    public int EmitToFile_Shared()
    {
        var module = TrulicParser.Parse(_sharedSource);
        SemanticAnalyzer.Analyze([module]);
        var count = 0;
        foreach (var (hintName, sourceText) in CSharpEmitter.Emit(module))
        {
            File.WriteAllText(Path.Combine(_outputDir, hintName), sourceText);
            count++;
        }
        return count;
    }

    [Benchmark]
    public int EmitToFile_WithTests_Shared()
    {
        var module = TrulicParser.Parse(_sharedSource);
        SemanticAnalyzer.Analyze([module]);
        var count = 0;
        foreach (var (hintName, sourceText) in CSharpEmitter.Emit(module))
        {
            File.WriteAllText(Path.Combine(_outputDir, hintName), sourceText);
            count++;
        }
        foreach (var (hintName, sourceText) in XUnitTestEmitter.Emit(module))
        {
            File.WriteAllText(Path.Combine(_outputDir, hintName), sourceText);
            count++;
        }
        return count;
    }

    [Benchmark]
    public int EmitToFile_5Modules()
    {
        var modules = _modules5.Select(TrulicParser.Parse).ToList();
        SemanticAnalyzer.Analyze(modules);
        var count = 0;
        foreach (var module in modules)
        {
            foreach (var (hintName, sourceText) in CSharpEmitter.Emit(module))
            {
                File.WriteAllText(Path.Combine(_outputDir, hintName), sourceText);
                count++;
            }
        }
        return count;
    }
}
