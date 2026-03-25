using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class EmitToFileBenchmarks
{
    private ModuleDecl _sharedModule = null!;
    private ModuleDecl[] _fiveModules = null!;
    private string _outputDir = null!;

    [GlobalSetup]
    public void Setup()
    {
        var sharedSource = File.ReadAllText(Path.Combine("examples", "Shared.trulic"));
        _sharedModule = TrulicParser.Parse(sharedSource);

        _fiveModules = BenchmarkHelpers.GenerateModules(5, declsPerModule: 12)
            .Select(TrulicParser.Parse)
            .ToArray();

        _outputDir = Path.Combine(Path.GetTempPath(), "trulic_bench");
    }

    [Benchmark(Baseline = true)]
    public int EmitToMemory_Shared()
    {
        return CSharpEmitter.Emit(_sharedModule).Count();
    }

    [Benchmark]
    public int EmitToFile_Shared()
    {
        Directory.CreateDirectory(_outputDir);
        var count = 0;
        foreach (var (hintName, sourceText) in CSharpEmitter.Emit(_sharedModule))
        {
            File.WriteAllText(Path.Combine(_outputDir, hintName), sourceText);
            count++;
        }
        return count;
    }

    [Benchmark]
    public int EmitToFile_WithTests_Shared()
    {
        Directory.CreateDirectory(_outputDir);
        var count = 0;
        foreach (var (hintName, sourceText) in CSharpEmitter.Emit(_sharedModule))
        {
            File.WriteAllText(Path.Combine(_outputDir, hintName), sourceText);
            count++;
        }
        foreach (var (hintName, sourceText) in XUnitTestEmitter.Emit(_sharedModule))
        {
            File.WriteAllText(Path.Combine(_outputDir, hintName), sourceText);
            count++;
        }
        return count;
    }

    [Benchmark]
    public int EmitToFile_5Modules()
    {
        Directory.CreateDirectory(_outputDir);
        var count = 0;
        foreach (var module in _fiveModules)
        {
            foreach (var (hintName, sourceText) in CSharpEmitter.Emit(module))
            {
                File.WriteAllText(Path.Combine(_outputDir, hintName), sourceText);
                count++;
            }
        }
        return count;
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_outputDir))
            Directory.Delete(_outputDir, true);
    }
}
