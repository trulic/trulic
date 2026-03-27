using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class TaintAnalysisBenchmarks
{
    private ModuleDecl _smallModule = null!;
    private ModuleDecl _mediumModule = null!;
    private ModuleDecl _largeModule = null!;
    private SymbolTable _smallSymbols = null!;
    private SymbolTable _mediumSymbols = null!;
    private SymbolTable _largeSymbols = null!;

    [GlobalSetup]
    public void Setup()
    {
        _smallModule = TrulicParser.Parse(GenerateTaintModule("Bench.Small", 2, 2));
        _mediumModule = TrulicParser.Parse(GenerateTaintModule("Bench.Medium", 5, 10));
        _largeModule = TrulicParser.Parse(GenerateTaintModule("Bench.Large", 10, 30));

        _smallSymbols = BuildSymbols(_smallModule);
        _mediumSymbols = BuildSymbols(_mediumModule);
        _largeSymbols = BuildSymbols(_largeModule);
    }

    [Benchmark(Description = "TaintAnalysis: 2 tags, 2 funcs")]
    public IReadOnlyList<Diagnostic> Small() =>
        TaintAnalyzer.Analyze(_smallModule, _smallSymbols);

    [Benchmark(Description = "TaintAnalysis: 5 tags, 10 funcs")]
    public IReadOnlyList<Diagnostic> Medium() =>
        TaintAnalyzer.Analyze(_mediumModule, _mediumSymbols);

    [Benchmark(Description = "TaintAnalysis: 10 tags, 30 funcs")]
    public IReadOnlyList<Diagnostic> Large() =>
        TaintAnalyzer.Analyze(_largeModule, _largeSymbols);

    private static SymbolTable BuildSymbols(ModuleDecl module)
    {
        var table = new SymbolTable(module.Name);
        table.Register(module);
        return table;
    }

    private static string GenerateTaintModule(string name, int tagCount, int funcCount)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"module {name}");
        sb.AppendLine();

        for (int i = 0; i < tagCount; i++)
            sb.AppendLine($"tag Tag{i} propagates");
        sb.AppendLine();

        sb.AppendLine("shape Data {");
        for (int i = 0; i < tagCount; i++)
        {
            sb.AppendLine($"  @Tag{i}");
            sb.AppendLine($"  Field{i}: String");
        }
        sb.AppendLine("}");
        sb.AppendLine();

        for (int i = 0; i < funcCount; i++)
        {
            sb.AppendLine($"pure Transform{i}(input: @Tag{i % tagCount} String): String");
            sb.AppendLine("{");
            sb.AppendLine("  return input;");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        return sb.ToString();
    }
}
