using BenchmarkDotNet.Attributes;
using Trulic.Runtime;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class ListDistinctBenchmarks
{
    private TrulicList<long> _values;

    [Params(8, 256, 4096)]
    public int Count { get; set; }

    [Params(0, 75, 100)]
    public int DuplicatePercent { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var distinctCount = Math.Max(1, Count * (100 - DuplicatePercent) / 100);
        var input = Enumerable.Range(0, Count).Select(index => (long)(index % distinctCount)).ToArray();
        _values = TrulicList.Of(input);
        var expected = Enumerable.Range(0, distinctCount).Select(value => (long)value).ToArray();
        if (!_values.Distinct().SequenceEqual(expected) || !_values.SequenceEqual(input))
            throw new InvalidOperationException("Distinct changes the first-occurrence population, order, or input.");
    }

    [Benchmark]
    public TrulicList<long> Distinct() => _values.Distinct();
}
