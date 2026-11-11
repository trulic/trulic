using BenchmarkDotNet.Attributes;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class MermaidEmitterBenchmarks
{
    private DocTransitionGraph _small = null!;
    private DocTransitionGraph _large = null!;

    [GlobalSetup]
    public void Setup()
    {
        _small = Graph(5);
        _large = Graph(20);
    }

    [Benchmark(Description = "Mermaid: 5 states")]
    public string Small() => MermaidEmitter.Emit(_small);

    [Benchmark(Description = "Mermaid: 20 states")]
    public string Large() => MermaidEmitter.Emit(_large);

    private static DocTransitionGraph Graph(int stateCount)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("module Bench.Mermaid");
        sb.AppendLine();
        sb.AppendLine("union Status {");
        for (int i = 0; i < stateCount; i++)
            sb.AppendLine($"  State{i}");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("shape Item {");
        sb.AppendLine("  Status: Status");
        sb.AppendLine("  transitions on Status {");
        for (int i = 0; i < stateCount - 1; i++)
        {
            sb.AppendLine($"    T{i}() {{");
            sb.AppendLine($"      State{i} => State{i + 1}");
            sb.AppendLine("    }");
        }
        sb.AppendLine("  }");
        sb.AppendLine("}");

        var docs = DocSystemBuilder.Build([TrulicParser.Parse(sb.ToString())]).System;
        return docs.Modules[0].Shapes.Single().TransitionGraph!;
    }
}
