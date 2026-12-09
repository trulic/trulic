using BenchmarkDotNet.Attributes;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Benchmarks;

/// <summary>
/// The two surrogate paths of the code-point order (#896, ADR-0032), which
/// <see cref="TextOrderingBenchmarks"/>' pairs never reach because they carry
/// no surrogate at all.
///
/// <para><c>AstralAgainstTheBmpTail</c> is U+1F600 against U+FFFF, the pair the
/// two units answer differently. It exercises the DECODE: the strings differ at
/// unit 0, so the scan reads a code point from each and stops.</para>
///
/// <para><c>SharedLeadAgainstALoneLead</c> is U+1F600 against a lone
/// <c>D83D</c> followed by U+FFFF. The two share their lead unit and differ at
/// the trail, which is the shape that reaches the BACK-UP — the step that walks
/// the index back to the start of the code point the difference falls inside. A
/// pair differing at unit 0 cannot reach it, so the decode row above does not
/// price this branch and this row exists to.</para>
///
/// <para>Neither pair is a baseline. The decode pair is two units against one
/// and differs at unit 0; the back-up pair is two against two and differs at
/// unit 1. So <c>string.CompareOrdinal</c> reads at most two units either way
/// and answers at or near the measurement floor — a floor is not a
/// measurement, and a ratio against one is noise. What this class reports is
/// the ABSOLUTE cost of each path; the price of the unit change against the
/// host is <see cref="TextOrderingBenchmarks"/>, where both sides do real
/// work.</para>
///
/// <para>The inputs are FIELDS assigned in <c>[GlobalSetup]</c>, not constants:
/// two <c>const string</c> operands let the JIT fold the comparison away
/// entirely.</para>
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class AstralTextOrderingBenchmarks
{
    private string _astral = null!;
    private string _bmpTail = null!;
    private string _loneLeadThenBmpTail = null!;

    [GlobalSetup]
    public void Setup()
    {
        _astral = char.ConvertFromUtf32(0x1F600);
        _bmpTail = "\uFFFF";
        _loneLeadThenBmpTail = "\uD83D\uFFFF";
    }

    [Benchmark]
    public int CompareOrdinal_AstralAgainstTheBmpTail() =>
        string.CompareOrdinal(_astral, _bmpTail);

    [Benchmark]
    public int CodePointOrder_AstralAgainstTheBmpTail() =>
        TrulicOrdering.Compare(_astral, _bmpTail);

    [Benchmark]
    public int CompareOrdinal_SharedLeadAgainstALoneLead() =>
        string.CompareOrdinal(_astral, _loneLeadThenBmpTail);

    [Benchmark]
    public int CodePointOrder_SharedLeadAgainstALoneLead() =>
        TrulicOrdering.Compare(_astral, _loneLeadThenBmpTail);
}
