using BenchmarkDotNet.Attributes;
using Trulic.Runtime;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class ListFlattenBenchmarks
{
    private TrulicList<TrulicList<long>> _batches;

    [Params(1, 16, 256)]
    public int BatchCount { get; set; }

    [Params(8, 0, 64)]
    public int BatchSize { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _batches = TrulicList.From(Enumerable.Range(0, BatchCount)
            .Select(batch => TrulicList.From(Enumerable.Range(batch * BatchSize, BatchSize)
                .Select(value => (long)value))));
        var expected = Enumerable.Range(0, BatchCount * BatchSize).Select(value => (long)value).ToArray();
        if (!TrulicList.Flatten(_batches).SequenceEqual(expected) ||
            !_batches.SelectMany(batch => batch).SequenceEqual(expected) ||
            _batches.Length != BatchCount || _batches.Any(batch => batch.Length != BatchSize))
            throw new InvalidOperationException("Flatten changes the complete population, order, or inputs.");
    }

    [Benchmark]
    public TrulicList<long> Flatten() => TrulicList.Flatten(_batches);
}
