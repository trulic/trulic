using System.Text;
using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

/// <summary>
/// Benchmarks for TrulicParser.Parse with synthetic modules using MVP-supported syntax.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class ParserBenchmarks
{
    private string _sharedSource = null!;
    private string _typeAliasOnly = null!;
    private string _shapeOnly = null!;
    private string _unionOnly = null!;
    private string _functionOnly = null!;
    private string _mixedSmall = null!;
    private string _mixedMedium = null!;
    private string _mixedLarge = null!;
    private string _manyTypeAliases = null!;
    private string _manyShapes = null!;

    [GlobalSetup]
    public void Setup()
    {
        _sharedSource = File.ReadAllText(Path.Combine("examples", "Shared.trulic"));

        _typeAliasOnly = """
            module Bench.TypeAlias
            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Cannot be negative")
            type Age: Integer
              check value >= 0 rejects InvalidAge("Cannot be negative")
            type Email: String
              check value.contains("@") rejects InvalidEmail("Bad format")
            """;

        _shapeOnly = """
            module Bench.Shape
            shape Product {
              Id: String
              Name: String
              Price: Decimal
              Quantity: Integer
            }
            """;

        _unionOnly = """
            module Bench.Union
            union OrderStatus {
              Draft
              Confirmed
              Paid
              Shipped
              Cancelled(Reason: String)
            }
            """;

        _functionOnly = """
            module Bench.Function
            pure Add(a: Integer, b: Integer): Integer {
              return a + b
            }
            pure Multiply(a: Integer, b: Integer): Integer {
              return a * b
            }
            """;

        _mixedSmall = GenerateMixedModule("Bench.MixedSmall", types: 3, shapes: 2, unions: 1, functions: 2);
        _mixedMedium = GenerateMixedModule("Bench.MixedMedium", types: 10, shapes: 5, unions: 3, functions: 5);
        _mixedLarge = GenerateMixedModule("Bench.MixedLarge", types: 30, shapes: 15, unions: 10, functions: 15);
        _manyTypeAliases = GenerateTypeAliasModule("Bench.ManyTypes", count: 50);
        _manyShapes = GenerateShapeModule("Bench.ManyShapes", count: 20);
    }

    // Real example file (Shared.trulic is the only one the parser handles)
    [Benchmark]
    public object Parse_Shared() => TrulicParser.Parse(_sharedSource);

    // Individual construct benchmarks
    [Benchmark]
    public object Parse_TypeAliasOnly() => TrulicParser.Parse(_typeAliasOnly);

    [Benchmark]
    public object Parse_ShapeOnly() => TrulicParser.Parse(_shapeOnly);

    [Benchmark]
    public object Parse_UnionOnly() => TrulicParser.Parse(_unionOnly);

    [Benchmark]
    public object Parse_FunctionOnly() => TrulicParser.Parse(_functionOnly);

    // Scaling benchmarks
    [Benchmark]
    public object Parse_MixedSmall() => TrulicParser.Parse(_mixedSmall);

    [Benchmark]
    public object Parse_MixedMedium() => TrulicParser.Parse(_mixedMedium);

    [Benchmark]
    public object Parse_MixedLarge() => TrulicParser.Parse(_mixedLarge);

    [Benchmark]
    public object Parse_ManyTypeAliases() => TrulicParser.Parse(_manyTypeAliases);

    [Benchmark]
    public object Parse_ManyShapes() => TrulicParser.Parse(_manyShapes);

    // Lex-only vs full parse comparison
    [Benchmark]
    public object LexOnly_Shared() => Lexer.Tokenize(_sharedSource);

    [Benchmark]
    public object LexAndParse_Shared() => TrulicParser.Parse(_sharedSource);

    private static string GenerateMixedModule(string name, int types, int shapes, int unions, int functions)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"module {name}");
        sb.AppendLine();

        for (int i = 0; i < types; i++)
        {
            sb.AppendLine($"type Type{i}: String");
            sb.AppendLine($"  check value.length > 0 rejects InvalidType{i}(\"Cannot be empty\")");
            sb.AppendLine();
        }

        for (int i = 0; i < shapes; i++)
        {
            sb.AppendLine($"shape Shape{i} {{");
            sb.AppendLine("  Id: String");
            sb.AppendLine("  Name: String");
            sb.AppendLine("  Value: Integer");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        for (int i = 0; i < unions; i++)
        {
            sb.AppendLine($"union Status{i} {{");
            sb.AppendLine("  Active");
            sb.AppendLine("  Inactive");
            sb.AppendLine($"  Pending(Reason: String)");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        for (int i = 0; i < functions; i++)
        {
            sb.AppendLine($"pure Func{i}(a: Integer, b: Integer): Integer {{");
            sb.AppendLine("  let result = a + b");
            sb.AppendLine("  return result");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string GenerateTypeAliasModule(string name, int count)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"module {name}");
        sb.AppendLine();
        for (int i = 0; i < count; i++)
        {
            sb.AppendLine($"type Type{i}: String");
            sb.AppendLine($"  check value.length > 0 rejects InvalidType{i}(\"Cannot be empty\")");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string GenerateShapeModule(string name, int count)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"module {name}");
        sb.AppendLine();
        for (int i = 0; i < count; i++)
        {
            sb.AppendLine($"shape Shape{i} {{");
            sb.AppendLine("  Id: String");
            sb.AppendLine("  Name: String");
            sb.AppendLine($"  Code: Integer");
            sb.AppendLine("}");
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
