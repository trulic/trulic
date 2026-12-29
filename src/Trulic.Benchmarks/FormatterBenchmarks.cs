using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Benchmarks;

/// <summary>
/// Benchmarks for <see cref="Formatter.Format(SyntaxTree, FormattingOptions?)"/>, which runs
/// on every source file during <c>trulic compile</c> (including ADR-0059 roundtrip verification)
/// and on Format Document requests in the editor.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class FormatterBenchmarks
{
    private SyntaxTree _sharedTree = null!;
    private SyntaxTree _ordersTree = null!;
    private SyntaxTree[] _exampleTrees = null!;

    [GlobalSetup]
    public void Setup()
    {
        var examplesDir = Path.Combine(AppContext.BaseDirectory, "examples");
        _sharedTree = TrulicParser.Parse(File.ReadAllText(Path.Combine(examplesDir, "Shared.trulic"))).SyntaxTree;
        _ordersTree = TrulicParser.Parse(File.ReadAllText(Path.Combine(examplesDir, "Orders.trulic"))).SyntaxTree;
        _exampleTrees = Directory.GetFiles(examplesDir, "*.trulic", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => TrulicParser.Parse(File.ReadAllText(f)).SyntaxTree)
            .ToArray();

        if (Format_Shared().Output is null || Format_Orders().Output is null)
            throw new InvalidOperationException("Formatter benchmark setup failed on examples.");
    }

    [Benchmark(Baseline = true, Description = "Format: Shared.trulic")]
    public FormatResult Format_Shared() => Formatter.Format(_sharedTree);

    [Benchmark(Description = "Format: Orders.trulic (transitions + entities)")]
    public FormatResult Format_Orders() => Formatter.Format(_ordersTree);

    [Benchmark(Description = "Format: examples/ corpus (20 files)")]
    public int Format_ExamplesCorpus()
    {
        var total = 0;
        foreach (var tree in _exampleTrees)
            total += Formatter.Format(tree).Output?.Length ?? 0;
        return total;
    }
}
