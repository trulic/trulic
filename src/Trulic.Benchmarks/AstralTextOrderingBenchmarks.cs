using BenchmarkDotNet.Attributes;
using Trulic.Runtime;

namespace Trulic.Benchmarks;

/// <summary>
/// The surrogate path of the code-point order (#896, ADR-0032): U+1F600
/// against U+FFFF, the pair the two units answer differently and the only
/// shape that reaches the back-up-and-decode branch.
///
/// <para>Separate from <see cref="TextOrderingBenchmarks"/> because the pair
/// has one length, so a <c>Length</c> parameter would report the same
/// measurement three times.</para>
///
/// <para>The inputs are FIELDS assigned in <c>[GlobalSetup]</c>, not
/// constants. Two <c>const string</c> operands let the JIT fold the comparison
/// away, which reports as a time near zero rather than as the cost of the
/// call.</para>
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class AstralTextOrderingBenchmarks
{
    private string _astralLeft = null!;
    private string _bmpTailRight = null!;

    [GlobalSetup]
    public void Setup()
    {
        _astralLeft = char.ConvertFromUtf32(0x1F600);
        _bmpTailRight = "￿";
    }

    [Benchmark(Baseline = true)]
    public int CompareOrdinal_AstralAgainstTheBmpTail() =>
        string.CompareOrdinal(_astralLeft, _bmpTailRight);

    [Benchmark]
    public int CodePointOrder_AstralAgainstTheBmpTail() =>
        TrulicOrdering.Compare(_astralLeft, _bmpTailRight);
}
