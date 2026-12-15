using System.Reflection;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Benchmarks;

/// <summary>
/// Measures PR 1 hot paths: zero-overhead valid-default alias reads vs guarded alias reads (#1760),
/// <c>Input&lt;T&gt;</c> partial/full parsing (#1761), and type-level record JSON round-trip (#1645, #1669).
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class BoundaryJsonAndAliasBenchmarks
{
    private Func<long> _readValidAlias = null!;
    private Func<long> _readGuardedValueAlias = null!;
    private Func<int> _readGuardedRefAlias = null!;
    private Func<bool> _parseDirect = null!;
    private Func<bool> _parseViaInput = null!;
    private Func<string> _jsonRoundTrip = null!;

    [GlobalSetup]
    public void Setup()
    {
        const string source = """
            module Bench.Boundary

            type NonNegative: Integer
              check value >= 0 rejects Negative

            type Positive: Integer
              check value > 0 rejects NonPositive

            type NonEmptyName: String
              check value.Length > 0 rejects Empty

            shape OrderLine {
              Name: NonEmptyName
              Qty: Positive
              Discount: NonNegative
            }
            """;

        const string harness = """
            using System.Collections.Generic;
            using System.Text.Json;
            using Bench.Boundary;
            using Trulic.Runtime;

            namespace BenchHarness;

            public static class Ops
            {
                private static readonly NonNegative ValidAlias = new(42);
                private static readonly Positive GuardedValue = new(42);
                private static readonly NonEmptyName GuardedRef = new("widget");
                private static readonly Dictionary<string, object?> RawLine = new()
                {
                    ["name"] = "widget",
                    ["qty"] = 3L,
                    ["discount"] = 0L,
                };
                private const string LineJson = "{\"name\":\"widget\",\"qty\":3,\"discount\":0}";

                public static long ReadValidAlias()
                {
                    long sum = 0;
                    for (int i = 0; i < 1000; i++) sum += ValidAlias.Value;
                    return sum;
                }

                public static long ReadGuardedValueAlias()
                {
                    long sum = 0;
                    for (int i = 0; i < 1000; i++) sum += GuardedValue.Value;
                    return sum;
                }

                public static int ReadGuardedRefAlias()
                {
                    int sum = 0;
                    for (int i = 0; i < 1000; i++) sum += GuardedRef.Value.Length;
                    return sum;
                }

                public static bool ParseDirect() => OrderLine.Parse(RawLine).IsSuccess;

                public static bool ParseViaInput()
                {
                    var input = OrderLine.ParseInput(RawLine);
                    return input.IsValid && input.Parse().IsSuccess;
                }

                public static string JsonRoundTrip()
                {
                    var line = JsonSerializer.Deserialize<OrderLine>(LineJson)!;
                    return JsonSerializer.Serialize(line);
                }
            }
            """;

        var module = TrulicParser.Parse(source);
        var (config, _) = TrulicProjectConfigLoader.Parse("""{ "boundary": { "casing": "camel" } }""", "trulic.json");
        var analysis = SemanticAnalyzer.Analyze([module], config);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, [module.Name + ".trulic"], config);
        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .Append(CSharpSyntaxTree.ParseText(harness, path: "BenchHarness.cs"))
            .ToList();
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .Cast<MetadataReference>()
            .Append(MetadataReference.CreateFromFile(typeof(Option).Assembly.Location))
            .ToList();
        var compilation = CSharpCompilation.Create(
            "BenchBoundary_" + Guid.NewGuid().ToString("N"),
            trees,
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var ms = new MemoryStream();
        var emit = compilation.Emit(ms);
        if (!emit.Success)
            throw new InvalidOperationException(string.Join("\n", emit.Diagnostics));

        var ops = Assembly.Load(ms.ToArray()).GetType("BenchHarness.Ops")!;
        _readValidAlias = ops.GetMethod("ReadValidAlias")!.CreateDelegate<Func<long>>();
        _readGuardedValueAlias = ops.GetMethod("ReadGuardedValueAlias")!.CreateDelegate<Func<long>>();
        _readGuardedRefAlias = ops.GetMethod("ReadGuardedRefAlias")!.CreateDelegate<Func<int>>();
        _parseDirect = ops.GetMethod("ParseDirect")!.CreateDelegate<Func<bool>>();
        _parseViaInput = ops.GetMethod("ParseViaInput")!.CreateDelegate<Func<bool>>();
        _jsonRoundTrip = ops.GetMethod("JsonRoundTrip")!.CreateDelegate<Func<string>>();
    }

    [Benchmark(Baseline = true)]
    public long ReadValidAlias1000() => _readValidAlias();

    [Benchmark]
    public long ReadGuardedValueAlias1000() => _readGuardedValueAlias();

    [Benchmark]
    public int ReadGuardedRefAlias1000() => _readGuardedRefAlias();

    [Benchmark]
    public bool ParseDirect() => _parseDirect();

    [Benchmark]
    public bool ParseViaInput() => _parseViaInput();

    [Benchmark]
    public string JsonRoundTripCamel() => _jsonRoundTrip();
}
