using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

/// <summary>
/// Benchmarks for Lexer.Tokenize across different file sizes and comment densities.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class LexerBenchmarks
{
    private string _sharedSource = null!;
    private string _coreSource = null!;
    private string _eventsSource = null!;
    private string _advancedSource = null!;
    private string _governanceSource = null!;
    private string _securitySource = null!;
    private string _encodingSource = null!;

    private string _smallInput = null!;
    private string _mediumInput = null!;
    private string _largeInput = null!;
    private string _heavyComments = null!;
    private string _noComments = null!;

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

        _smallInput = "module Test.Small\ntype Age: Integer\n";

        _mediumInput = GenerateSyntheticModule("Test.Medium", 20);
        _largeInput = GenerateSyntheticModule("Test.Large", 100);

        _heavyComments = GenerateModuleWithComments("Test.HeavyComments", 30, commentEveryNLines: 1);
        _noComments = GenerateModuleWithComments("Test.NoComments", 30, commentEveryNLines: 0);
    }

    [Benchmark]
    public object Tokenize_Shared() => Lexer.Tokenize(_sharedSource);

    [Benchmark]
    public object Tokenize_Core() => Lexer.Tokenize(_coreSource);

    [Benchmark]
    public object Tokenize_EventsAndProjections() => Lexer.Tokenize(_eventsSource);

    [Benchmark]
    public object Tokenize_AdvancedPatterns() => Lexer.Tokenize(_advancedSource);

    [Benchmark]
    public object Tokenize_Governance() => Lexer.Tokenize(_governanceSource);

    [Benchmark]
    public object Tokenize_Security() => Lexer.Tokenize(_securitySource);

    [Benchmark]
    public object Tokenize_Encoding() => Lexer.Tokenize(_encodingSource);

    [Benchmark]
    public object Tokenize_Small() => Lexer.Tokenize(_smallInput);

    [Benchmark]
    public object Tokenize_Medium() => Lexer.Tokenize(_mediumInput);

    [Benchmark]
    public object Tokenize_Large() => Lexer.Tokenize(_largeInput);

    [Benchmark]
    public object Tokenize_HeavyComments() => Lexer.Tokenize(_heavyComments);

    [Benchmark]
    public object Tokenize_NoComments() => Lexer.Tokenize(_noComments);

    private static string GenerateSyntheticModule(string name, int typeCount)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"module {name}");
        sb.AppendLine();
        for (int i = 0; i < typeCount; i++)
        {
            sb.AppendLine($"type Type{i}: String");
            sb.AppendLine($"  check value.length > 0 rejects Invalid{i}(\"Cannot be empty\")");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string GenerateModuleWithComments(string name, int typeCount, int commentEveryNLines)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"module {name}");
        sb.AppendLine();
        for (int i = 0; i < typeCount; i++)
        {
            if (commentEveryNLines > 0)
            {
                sb.AppendLine($"/// Documentation for Type{i}");
                sb.AppendLine($"// Implementation comment for Type{i}");
            }
            sb.AppendLine($"type Type{i}: String");
            sb.AppendLine($"  check value.length > 0 rejects Invalid{i}(\"Cannot be empty\")");
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
