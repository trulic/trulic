using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class TransitionGraphBenchmarks
{
    private ShapeDecl _smallShape = null!;
    private ShapeDecl _mediumShape = null!;
    private ShapeDecl _largeShape = null!;
    private SymbolTable _smallSymbols = null!;
    private SymbolTable _mediumSymbols = null!;
    private SymbolTable _largeSymbols = null!;

    [GlobalSetup]
    public void Setup()
    {
        (_smallShape, _smallSymbols) = ParseGraph(3);
        (_mediumShape, _mediumSymbols) = ParseGraph(10);
        (_largeShape, _largeSymbols) = ParseGraph(30);
    }

    [Benchmark(Description = "GraphAnalysis: 3 states")]
    public IReadOnlyList<Diagnostic> Small() =>
        TransitionGraphAnalyzer.Analyze(_smallShape, _smallSymbols);

    [Benchmark(Description = "GraphAnalysis: 10 states")]
    public IReadOnlyList<Diagnostic> Medium() =>
        TransitionGraphAnalyzer.Analyze(_mediumShape, _mediumSymbols);

    [Benchmark(Description = "GraphAnalysis: 30 states")]
    public IReadOnlyList<Diagnostic> Large() =>
        TransitionGraphAnalyzer.Analyze(_largeShape, _largeSymbols);

    private static (ShapeDecl, SymbolTable) ParseGraph(int stateCount)
    {
        var source = GenerateTransitionModule(stateCount);
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var shape = module.Declarations.OfType<ShapeDecl>().First(s => s.Transitions is not null);
        return (shape, symbols);
    }

    private static string GenerateTransitionModule(int stateCount)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("module Bench.Graph");
        sb.AppendLine();
        sb.AppendLine("union Status {");
        for (int i = 0; i < stateCount; i++)
            sb.AppendLine($"  State{i}");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("shape Item {");
        sb.AppendLine("  Status: Status");
        sb.AppendLine("  transitions on Status {");

        // Create a chain: State0 => State1 => State2 => ... => State(N-1)
        for (int i = 0; i < stateCount - 1; i++)
        {
            sb.AppendLine($"    Transition{i}() {{");
            sb.AppendLine($"      State{i} => State{i + 1}");
            sb.AppendLine("    }");
        }

        // Add a forbidden transition from last back to first
        if (stateCount > 2)
            sb.AppendLine($"    forbidden State{stateCount - 1} => State0 because \"No revert\"");

        sb.AppendLine("  }");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
