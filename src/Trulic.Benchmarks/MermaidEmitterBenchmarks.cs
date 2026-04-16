using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class MermaidEmitterBenchmarks
{
    private ShapeDecl _smallShape = null!;
    private UnionDecl _smallUnion = null!;
    private ShapeDecl _largeShape = null!;
    private UnionDecl _largeUnion = null!;

    [GlobalSetup]
    public void Setup()
    {
        (_smallShape, _smallUnion) = ParseShapeAndUnion(5);
        (_largeShape, _largeUnion) = ParseShapeAndUnion(20);
    }

    [Benchmark(Description = "Mermaid: 5 states")]
    public string Small() => MermaidEmitter.Emit(_smallShape, _smallUnion).Diagram;

    [Benchmark(Description = "Mermaid: 20 states")]
    public string Large() => MermaidEmitter.Emit(_largeShape, _largeUnion).Diagram;

    private static (ShapeDecl, UnionDecl) ParseShapeAndUnion(int stateCount)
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

        var module = TrulicParser.Parse(sb.ToString());
        var shape = module.Declarations.OfType<ShapeDecl>().First(s => s.Transitions is not null);
        var union = module.Declarations.OfType<UnionDecl>().First();
        return (shape, union);
    }
}
