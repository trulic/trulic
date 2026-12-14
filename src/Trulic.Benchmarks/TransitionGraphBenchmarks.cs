using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class TransitionGraphBenchmarks
{
    private BoundShapeDecl _smallShape = null!;
    private BoundShapeDecl _mediumShape = null!;
    private BoundShapeDecl _largeShape = null!;
    private BoundModule _smallHir = null!;
    private BoundModule _mediumHir = null!;
    private BoundModule _largeHir = null!;

    [GlobalSetup]
    public void Setup()
    {
        (_smallShape, _smallHir) = ParseGraph(3);
        (_mediumShape, _mediumHir) = ParseGraph(10);
        (_largeShape, _largeHir) = ParseGraph(30);
    }

    [Benchmark(Description = "GraphAnalysis: 3 states")]
    public IReadOnlyList<Diagnostic> Small() =>
        TransitionGraphAnalyzer.Analyze(_smallShape, _smallHir);

    [Benchmark(Description = "GraphAnalysis: 10 states")]
    public IReadOnlyList<Diagnostic> Medium() =>
        TransitionGraphAnalyzer.Analyze(_mediumShape, _mediumHir);

    [Benchmark(Description = "GraphAnalysis: 30 states")]
    public IReadOnlyList<Diagnostic> Large() =>
        TransitionGraphAnalyzer.Analyze(_largeShape, _largeHir);

    private static (BoundShapeDecl, BoundModule) ParseGraph(int stateCount)
    {
        var source = GenerateTransitionModule(stateCount);
        var module = TrulicParser.Parse(source);
        var hir = HirBinder.Bind([module])[0];
        var shape = hir.DeclarationsOf<BoundShapeDecl>().First(s => s.Transitions is not null);
        return (shape, hir);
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

        // Add a never claim from last back to first
        if (stateCount > 2)
            sb.AppendLine($"    never State{stateCount - 1} => State0 because \"No revert\"");

        sb.AppendLine("  }");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
