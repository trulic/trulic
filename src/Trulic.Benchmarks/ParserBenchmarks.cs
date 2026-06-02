using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class ParserBenchmarks
{
    private string _sharedSource = null!;
    private string _shapeOnly = null!;
    private string _unionOnly = null!;
    private string _functionOnly = null!;
    private string _mixedSmall = null!;
    private string _mixedMedium = null!;
    private string _mixedLarge = null!;
    private string _manyShapes = null!;
    private string _invalidSource = null!;
    private string _multiErrorSource = null!;
    private string _v03Features = null!;

    [GlobalSetup]
    public void Setup()
    {
        _v03Features = BenchmarkHelpers.GenerateModuleWithV03Features("Bench.V03");

        _sharedSource = File.ReadAllText(Path.Combine("examples", "Shared.trulic"));

        _shapeOnly = """
            module Bench.Shape
            shape Product {
              Id: Uuid
              Name: String
              Price: Decimal
              Quantity: Integer
              Active: Boolean
              Label: String
            }
            """;

        _unionOnly = """
            module Bench.Union
            union OrderStatus {
              Draft
              Confirmed
              Paid
              Shipped
              Cancelled
            }
            """;

        _functionOnly = """
            module Bench.Function
            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            pure Max(a: Integer, b: Integer): Integer {
              if (a > b) {
                return a;
              } else {
                return b;
              }
            }
            """;

        _mixedSmall = BenchmarkHelpers.GenerateModule("Bench.Small",
            types: 3, shapes: 2, unions: 1, functions: 2, traits: 1, tags: 1);
        _mixedMedium = BenchmarkHelpers.GenerateModule("Bench.Medium",
            types: 10, shapes: 5, unions: 3, functions: 5, traits: 2, tags: 2, errors: 1);
        _mixedLarge = BenchmarkHelpers.GenerateModule("Bench.Large",
            types: 30, shapes: 15, unions: 10, functions: 15, traits: 3, tags: 3, errors: 3);
        _manyShapes = BenchmarkHelpers.GenerateModule("Bench.ManyShapes",
            shapes: 30);
        _invalidSource = "module Bench.Bad\nshape { missing name }";

        _multiErrorSource = """
            module Bench.MultiError

            shape Order {
              Id String
              Total Decimal
            }

            pure Add(a: Integer, b: Integer): Integer
            {
              let x = a + 1
              return x + b
            }

            union Status {
            }
            """;
    }

    [Benchmark(Baseline = true)]
    public object Parse_Shared() => TrulicParser.Parse(_sharedSource);

    [Benchmark]
    public object Parse_ShapeOnly() => TrulicParser.Parse(_shapeOnly);

    [Benchmark]
    public object Parse_UnionOnly() => TrulicParser.Parse(_unionOnly);

    [Benchmark]
    public object Parse_FunctionOnly() => TrulicParser.Parse(_functionOnly);

    [Benchmark]
    public object Parse_MixedSmall() => TrulicParser.Parse(_mixedSmall);

    [Benchmark]
    public object Parse_MixedMedium() => TrulicParser.Parse(_mixedMedium);

    [Benchmark]
    public object Parse_MixedLarge() => TrulicParser.Parse(_mixedLarge);

    [Benchmark]
    public object Parse_ManyShapes() => TrulicParser.Parse(_manyShapes);

    // Error path benchmark
    [Benchmark]
    public object TryParse_InvalidInput()
    {
        var (module, diagnostics) = TrulicParser.TryParse(_invalidSource);
        return (module, diagnostics);
    }

    // Error recovery path (#263): a file with several independent errors —
    // exercises declaration/member/statement-level synchronization and
    // multi-error reporting.
    [Benchmark]
    public object TryParse_MultipleErrors()
    {
        var (module, diagnostics) = TrulicParser.TryParse(_multiErrorSource);
        return (module, diagnostics);
    }

    // v0.3 features: generics, implement blocks, indexed paths, table intervals, emits
    [Benchmark]
    public object Parse_V03Features() => TrulicParser.Parse(_v03Features);

    // Lex vs parse comparison
    [Benchmark]
    public object LexOnly_Shared() => Lexer.Tokenize(_sharedSource);
}
