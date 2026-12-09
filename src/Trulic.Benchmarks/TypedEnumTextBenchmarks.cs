using BenchmarkDotNet.Attributes;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class TypedEnumTextBenchmarks
{
    private WireValue _value = WireValue.First;
    private Enum _boxed = WireValue.First;

    [GlobalSetup]
    public void Setup()
    {
        if (BoxedLookup() != "wire" || ObjectProjection() != "wire" || TypedProjection() != "wire")
            throw new InvalidOperationException("Enum caller projections disagree with the declared alias.");
    }

    [Benchmark]
    public string BoxedLookup() => TrulicEnumAliasAttribute.TextOf(_boxed);

    [Benchmark]
    public string ObjectProjection() => TrulicText.Of(_value);

    [Benchmark]
    public string TypedProjection() => TrulicText.OfEnum(_value);

    private enum WireValue
    {
        [TrulicEnumAlias("wire")] First
    }
}
