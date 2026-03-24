using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

/// <summary>
/// Benchmarks for TrulicParser.Parse and lex-vs-parse overhead comparison.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class ParserBenchmarks
{
    private string _sharedSource = null!;
    private string _coreSource = null!;
    private string _eventsSource = null!;
    private string _advancedSource = null!;
    private string _governanceSource = null!;
    private string _securitySource = null!;
    private string _encodingSource = null!;

    private string _typeAliasOnly = null!;
    private string _shapeOnly = null!;
    private string _unionOnly = null!;
    private string _functionOnly = null!;

    [GlobalSetup]
    public void Setup()
    {
        _sharedSource = File.ReadAllText(Path.Combine("examples", "Shared.trulic"));
        _coreSource = File.ReadAllText(Path.Combine("examples", "Core.trulic"));
        _eventsSource = File.ReadAllText(Path.Combine("examples", "EventsAndProjections.trulic"));
        _advancedSource = File.ReadAllText(Path.Combine("examples", "AdvancedPatterns.trulic"));
        _governanceSource = File.ReadAllText(Path.Combine("examples", "Governance.trulic"));
        _securitySource = File.ReadAllText(Path.Combine("stdlib", "Security.trulic"));
        _encodingSource = File.ReadAllText(Path.Combine("stdlib", "Encoding.trulic"));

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
    }

    // Per-file parse benchmarks
    [Benchmark]
    public object Parse_Shared() => TrulicParser.Parse(_sharedSource);

    [Benchmark]
    public object Parse_Core() => TrulicParser.Parse(_coreSource);

    [Benchmark]
    public object Parse_EventsAndProjections() => TrulicParser.Parse(_eventsSource);

    [Benchmark]
    public object Parse_AdvancedPatterns() => TrulicParser.Parse(_advancedSource);

    [Benchmark]
    public object Parse_Governance() => TrulicParser.Parse(_governanceSource);

    [Benchmark]
    public object Parse_Security() => TrulicParser.Parse(_securitySource);

    [Benchmark]
    public object Parse_Encoding() => TrulicParser.Parse(_encodingSource);

    // Individual construct benchmarks
    [Benchmark]
    public object Parse_TypeAliasOnly() => TrulicParser.Parse(_typeAliasOnly);

    [Benchmark]
    public object Parse_ShapeOnly() => TrulicParser.Parse(_shapeOnly);

    [Benchmark]
    public object Parse_UnionOnly() => TrulicParser.Parse(_unionOnly);

    [Benchmark]
    public object Parse_FunctionOnly() => TrulicParser.Parse(_functionOnly);

    // Lex-only vs full pipeline comparison
    [Benchmark]
    public object LexOnly_Core() => Lexer.Tokenize(_coreSource);

    [Benchmark]
    public object FullPipeline_LexAndParse_Core() => TrulicParser.Parse(_coreSource);
}
