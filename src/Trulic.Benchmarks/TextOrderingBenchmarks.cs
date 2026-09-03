using BenchmarkDotNet.Attributes;
using Trulic.Runtime;

namespace Trulic.Benchmarks;

/// <summary>
/// The cost of ordering text by code point (#896, ADR-0032) against the host
/// comparison it replaced.
///
/// <para><c>TrulicOrdering.Compare</c> walks the two strings and decodes a
/// code point per step, because netstandard2.0 carries no <c>Rune</c> and no
/// <c>CommonPrefixLength</c>. <c>string.CompareOrdinal</c> is the vectorized
/// host scan over UTF-16 code units, and it is the baseline here: it answers
/// the same for every pair without a surrogate, so the ratio is the price of
/// the unit change on the text an adopter actually holds.</para>
///
/// <para>Two shapes per length, because they cost differently. A pair that
/// differs at the FIRST character stops immediately. A pair that shares its
/// whole body and differs at the LAST character walks the length, which is the
/// case the loop is slowest on. One astral pair measures the surrogate path.
/// </para>
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class TextOrderingBenchmarks
{
    /// <summary>Code points per string. Domain text is short; the longest
    /// value stands for a description or a key an adopter sorts on.</summary>
    [Params(8, 64, 512)]
    public int Length { get; set; }

    private string _sharedPrefixLeft = null!;
    private string _sharedPrefixRight = null!;
    private string _earlyDifferenceLeft = null!;
    private string _earlyDifferenceRight = null!;

    /// <summary>U+1F600 against U+FFFF: the pair the two units order
    /// differently, and the only one that reaches the surrogate branch.
    /// </summary>
    private const string AstralLeft = "😀";
    private const string AstralRight = "￿";

    [GlobalSetup]
    public void Setup()
    {
        var body = new string('a', Length - 1);
        _sharedPrefixLeft = body + "a";
        _sharedPrefixRight = body + "b";
        _earlyDifferenceLeft = "a" + body;
        _earlyDifferenceRight = "b" + body;
    }

    [Benchmark(Baseline = true)]
    public int CompareOrdinal_SharedPrefix() =>
        string.CompareOrdinal(_sharedPrefixLeft, _sharedPrefixRight);

    [Benchmark]
    public int CodePointOrder_SharedPrefix() =>
        TrulicOrdering.Compare(_sharedPrefixLeft, _sharedPrefixRight);

    [Benchmark]
    public int CompareOrdinal_EarlyDifference() =>
        string.CompareOrdinal(_earlyDifferenceLeft, _earlyDifferenceRight);

    [Benchmark]
    public int CodePointOrder_EarlyDifference() =>
        TrulicOrdering.Compare(_earlyDifferenceLeft, _earlyDifferenceRight);

    [Benchmark]
    public int CompareOrdinal_AstralAgainstTheBmpTail() =>
        string.CompareOrdinal(AstralLeft, AstralRight);

    [Benchmark]
    public int CodePointOrder_AstralAgainstTheBmpTail() =>
        TrulicOrdering.Compare(AstralLeft, AstralRight);
}
