using System.Globalization;
using System.Text;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The unit two <c>String</c> values order in (#896). §3.1.2 of
/// <c>docs/language-reference.md</c> states the Unicode scalar value — the
/// code point — and this is where that claim can go red.
///
/// <para>The properties below are the contract, not the loop. Each one is
/// stated over a corpus built from the axes that separate the two candidate
/// units: text inside the Basic Multilingual Plane, text above it, the BMP
/// tail <c>U+E000</c>–<c>U+FFFF</c> that a surrogate sorts under by code unit,
/// and ill-formed UTF-16, which has no code point of its own.</para>
///
/// <para>The reference side of every comparison is decoded independently of
/// the runtime's loop, and
/// <see cref="TheReferenceDecoder_ReadsWhatTheHostsOwnDecoderReads"/> holds it
/// against <c>Rune</c> over the well-formed part of the corpus, so a wrong
/// reference cannot certify a wrong implementation.</para>
/// </summary>
public class TextCodePointOrderTests
{
    /// <summary>
    /// U+1F600 GRINNING FACE, stored as the surrogate pair <c>D83D DE00</c>.
    /// Its lead unit is below <see cref="BmpTail"/>, so this pair is where the
    /// two units answer differently.
    /// </summary>
    private const string Astral = "😀";

    /// <summary>U+FFFF, the top of the Basic Multilingual Plane.</summary>
    private const string BmpTail = "\uFFFF";

    /// <summary>
    /// The strings every property below is stated over, one group per axis. A
    /// new axis value crosses every other one by being added here.
    /// </summary>
    public static readonly string[] Corpus =
    [
        // Empty and ASCII, including a prefix pair and the case pair that
        // separates an ordinal order from every linguistic one.
        "", "A", "B", "M", "a", "ab", "abc", "b",
        // Inside the BMP: below the surrogate block, and the tail above it.
        "퟿", "\uE000", "�", BmpTail, "café",
        // Above the BMP: the first supplementary character, an emoji, the
        // emoji one code point above it — which SHARES its lead unit, so only
        // the trail separates the two — an emoji with a higher lead unit, and
        // the last code point Unicode defines.
        "𐀀", Astral, "😁", "🤀", "\U0010FFFF",
        // Ill-formed UTF-16: a lead with no trail, a trail with no lead, and
        // the ends of both surrogate blocks.
        "\uD83D", "\uDE00", "\uD800", "\uDFFF",
        // A lone lead followed by more text, which is the case a scan that
        // decodes from the point of divergence rather than from the start of
        // the string gets wrong.
        "\uD83DA", "\uD83D\uFFFF", "\uD83D" + Astral,
        // Mixtures, so a difference can fall after a shared prefix — including
        // one that falls on the trail unit of a pair the prefix opened.
        "a" + Astral, "a" + BmpTail, Astral + "b", BmpTail + "b", Astral + "\uD83D",
        "a😁", "a\uD83DA",
    ];

    [Fact]
    public void Order_IsTheLexicographicOrderOfTheCodePointSequences()
    {
        var wrong = new List<string>();
        foreach (var left in Corpus)
        {
            foreach (var right in Corpus)
            {
                var expected = LexicographicByCodePoint(left, right);
                var actual = Math.Sign(TrulicOrdering.Compare(left, right));
                if (actual != expected)
                    wrong.Add($"{Show(left)} vs {Show(right)}: expected {expected}, got {actual}");
            }
        }

        Assert.True(wrong.Count == 0,
            "The order is not the lexicographic order of the code-point sequences:\n"
            + string.Join("\n", wrong));
    }

    [Fact]
    public void Order_IsTheLexicographicOrderOfTheCodePointSequences_OverEveryShortUnitSequence()
    {
        // The corpus above is hand-listed, so it can only hold the cases
        // someone thought of. This one is DERIVED: every string of at most
        // three UTF-16 units over the alphabet that decides the question — a
        // plain character, two lead surrogates, a trail surrogate, and the BMP
        // tail a surrogate sorts under by code unit. Two DIFFERENT leads,
        // because with one lead no pair could ever differ in its lead unit.
        //
        // Within three units this is exhaustive: every way a pair can open,
        // close or abandon a surrogate pair, and every way a difference can
        // fall on a lead or on a trail. Past three units it is not, and the
        // limits are worth naming rather than claiming away — a difference
        // falling after a shared surrogate PAIR plus a following pair is
        // outside the cross, as is any combining sequence (NFC is a boundary
        // concern, not this function's). Those cases run the shared-prefix
        // scan and reach the same decode, and the review of #948 crossed
        // 21.9M pairs of length <= 4 over an eight-unit alphabet — adding
        // DBFF and DFFF, the two surrogate-block ends — with no mismatch. So
        // three units is where the population stops paying for itself, not
        // where the argument stops.
        var sequences = UnitSequences(maxLength: 3);
        var wrong = new List<string>();
        foreach (var left in sequences)
        {
            foreach (var right in sequences)
            {
                var expected = LexicographicByCodePoint(left, right);
                var actual = Math.Sign(TrulicOrdering.Compare(left, right));
                if (actual != expected)
                    wrong.Add($"{Show(left)} vs {Show(right)}: expected {expected}, got {actual}");
            }
        }

        Assert.True(wrong.Count == 0,
            $"{wrong.Count} of {sequences.Count * sequences.Count} pairs are not in "
            + "code-point order:\n" + string.Join("\n", wrong.Take(20)));
        // 1 + 5 + 25 + 125. A shrunk alphabet or a dropped length would leave
        // the sweep above passing over a smaller population.
        Assert.Equal(156, sequences.Count);
    }

    [Fact]
    public void Order_IsZero_ExactlyWhenTheStringsAreOrdinallyEqual()
    {
        // A map's key identity rides on this. TrulicMap stores an
        // ImmutableSortedDictionary keyed by this order, so a pair the order
        // calls equal is one key, and a pair it separates is two. Code-point
        // equality and code-unit equality must therefore be one answer.
        var wrong = new List<string>();
        foreach (var left in Corpus)
        {
            foreach (var right in Corpus)
            {
                var same = string.Equals(left, right, StringComparison.Ordinal);
                var zero = TrulicOrdering.Compare(left, right) == 0;
                if (same != zero)
                    wrong.Add($"{Show(left)} vs {Show(right)}: equal={same}, order-zero={zero}");
            }
        }

        Assert.True(wrong.Count == 0,
            "The order calls a pair equal that is not ordinally equal, or the reverse:\n"
            + string.Join("\n", wrong));
    }

    [Fact]
    public void Order_IsAntisymmetric()
    {
        var wrong = new List<string>();
        foreach (var left in Corpus)
        {
            foreach (var right in Corpus)
            {
                var forward = Math.Sign(TrulicOrdering.Compare(left, right));
                var back = Math.Sign(TrulicOrdering.Compare(right, left));
                if (forward != -back)
                    wrong.Add($"{Show(left)} vs {Show(right)}: {forward} and {back}");
            }
        }

        Assert.True(wrong.Count == 0,
            "The order is not antisymmetric:\n" + string.Join("\n", wrong));
    }

    [Fact]
    public void Order_IsTransitive()
    {
        var wrong = new List<string>();
        foreach (var first in Corpus)
        {
            foreach (var second in Corpus)
            {
                if (TrulicOrdering.Compare(first, second) > 0) continue;
                foreach (var third in Corpus)
                {
                    if (TrulicOrdering.Compare(second, third) > 0) continue;
                    if (TrulicOrdering.Compare(first, third) > 0)
                    {
                        wrong.Add(
                            $"{Show(first)} <= {Show(second)} <= {Show(third)}, "
                            + $"but {Show(first)} > {Show(third)}");
                    }
                }
            }
        }

        Assert.True(wrong.Count == 0,
            "The order is not transitive:\n" + string.Join("\n", wrong));
    }

    [Fact]
    public void Order_AgreesWithCompareOrdinal_OnEveryPairThatCarriesNoSurrogate()
    {
        // The two units answer the same for all text inside the Basic
        // Multilingual Plane, which is why nothing in this repository's corpus
        // moves. Only a surrogate can separate them.
        var pairs = 0;
        var wrong = new List<string>();
        var bmp = Corpus.Where(NoSurrogate).ToList();
        foreach (var left in bmp)
        {
            foreach (var right in bmp)
            {
                pairs++;
                var ordinal = Math.Sign(string.CompareOrdinal(left, right));
                var actual = Math.Sign(TrulicOrdering.Compare(left, right));
                if (actual != ordinal)
                    wrong.Add($"{Show(left)} vs {Show(right)}: ordinal {ordinal}, got {actual}");
            }
        }

        Assert.True(wrong.Count == 0,
            "The order left CompareOrdinal on text that carries no surrogate:\n"
            + string.Join("\n", wrong));
        // Two guards, because one is not enough. The SHAPE catches a loop
        // that skipped part of the population, and survives a new corpus
        // entry. The FLOOR catches the predicate itself going wrong, which
        // the shape cannot: if NoSurrogate returned false for everything,
        // both sides would read zero and agree.
        var noSurrogate = Corpus.Count(NoSurrogate);
        Assert.Equal(noSurrogate * noSurrogate, pairs);
        Assert.True(noSurrogate >= 15, $"only {noSurrogate} surrogate-free entries");
    }

    [Fact]
    public void AnAstralCharacter_IsAboveEveryCharacterInTheBmp()
    {
        // The claim #896 turns on, and the one CompareOrdinal answers the
        // other way: U+1F600 is 128,512 and U+FFFF is 65,535, while the lead
        // surrogate D83D is 55,357.
        Assert.True(TrulicOrdering.Compare(Astral, BmpTail) > 0);
        Assert.True(TrulicOrdering.Compare(BmpTail, Astral) < 0);
        Assert.True(string.CompareOrdinal(Astral, BmpTail) < 0);

        var checkedPairs = 0;
        var wrong = new List<string>();
        var bmp = Corpus.Where(text => text.Length > 0 && NoSurrogate(text)).ToList();
        foreach (var astral in Corpus.Where(IsOneAstralCharacter))
        {
            foreach (var text in bmp)
            {
                checkedPairs++;
                if (TrulicOrdering.Compare(astral, text) <= 0)
                    wrong.Add($"{Show(astral)} is not above {Show(text)}");
            }
        }

        Assert.True(wrong.Count == 0,
            "A supplementary character did not sort above BMP text:\n"
            + string.Join("\n", wrong));
        var astralCount = Corpus.Count(IsOneAstralCharacter);
        Assert.Equal(astralCount * bmp.Count, checkedPairs);
        Assert.True(astralCount >= 5, $"only {astralCount} astral entries");
        Assert.True(bmp.Count >= 14, $"only {bmp.Count} non-empty BMP entries");
    }

    [Fact]
    public void ALoneSurrogate_OrdersByItsOwnCodeUnit()
    {
        // Ill-formed UTF-16 has no code point, so the order gives it the value
        // of the unit itself. That puts every lone surrogate inside
        // D800-DFFF: below the BMP tail, and below every supplementary
        // character. TrulicOrdering.CompareText states that choice.
        Assert.True(TrulicOrdering.Compare("\uD83D", BmpTail) < 0);
        Assert.True(TrulicOrdering.Compare("\uDE00", BmpTail) < 0);
        Assert.True(TrulicOrdering.Compare("\uD83D", Astral) < 0);
        Assert.True(TrulicOrdering.Compare("퟿", "\uD800") < 0);
        Assert.True(TrulicOrdering.Compare("\uDFFF", "\uE000") < 0);
        Assert.True(TrulicOrdering.Compare("\uD800", "\uDFFF") < 0);

        // A lone lead and a well-formed pair that share that lead unit. The
        // pair is one code point above U+FFFF and the lone lead is one below
        // it, so the answer cannot come from the units at the point of
        // divergence: there the trail DE00 stands against FFFF, which says the
        // opposite.
        Assert.True(TrulicOrdering.Compare("\uD83D\uFFFF", Astral) < 0);
        Assert.True(TrulicOrdering.Compare("\uD83DA", Astral) < 0);
    }

    [Fact]
    public void Order_PutsAPrefixBelowTheStringThatExtendsIt()
    {
        Assert.True(TrulicOrdering.Compare("", "a") < 0);
        Assert.Equal(0, TrulicOrdering.Compare("", ""));
        Assert.True(TrulicOrdering.Compare("ab", "abc") < 0);
        Assert.True(TrulicOrdering.Compare(Astral, Astral + "b") < 0);
        Assert.True(TrulicOrdering.Compare("\uD83D", Astral) < 0);
    }

    [Fact]
    public void TheReferenceDecoder_ReadsWhatTheHostsOwnDecoderReads()
    {
        // The reference the properties above compare against is decoded by
        // hand, because Rune replaces a lone surrogate with U+FFFD and the
        // order must not. Over the well-formed part of the corpus the host's
        // own decoder answers, and the two must agree.
        var wellFormed = 0;
        foreach (var text in Corpus.Where(IsWellFormed))
        {
            wellFormed++;
            Assert.Equal(
                text.EnumerateRunes().Select(rune => rune.Value).ToArray(),
                CodePoints(text));
        }

        Assert.Equal(Corpus.Count(IsWellFormed), wellFormed);
        Assert.True(wellFormed >= 23, $"only {wellFormed} well-formed entries");
    }

    // -----------------------------------------------------------------------

    /// <summary>
    /// Every string of at most <paramref name="maxLength"/> UTF-16 units over
    /// the alphabet that separates the two candidate orders: a plain
    /// character, two lead surrogates, a trail surrogate, and the top of the
    /// BMP.
    /// </summary>
    private static List<string> UnitSequences(int maxLength)
    {
        char[] alphabet = ['A', '\uD83D', '\uD83E', '\uDE00', '\uFFFF'];
        var sequences = new List<string> { "" };
        var frontier = new List<string> { "" };
        for (var length = 1; length <= maxLength; length++)
        {
            var next = new List<string>();
            foreach (var prefix in frontier)
            {
                foreach (var unit in alphabet) next.Add(prefix + unit);
            }
            sequences.AddRange(next);
            frontier = next;
        }
        return sequences;
    }

    private static int LexicographicByCodePoint(string left, string right)
    {
        var leftPoints = CodePoints(left);
        var rightPoints = CodePoints(right);
        for (var i = 0; i < leftPoints.Count && i < rightPoints.Count; i++)
        {
            if (leftPoints[i] != rightPoints[i])
                return leftPoints[i] < rightPoints[i] ? -1 : 1;
        }
        return leftPoints.Count.CompareTo(rightPoints.Count);
    }

    /// <summary>
    /// The code points of <paramref name="text"/>, with a lone surrogate
    /// standing for itself.
    /// </summary>
    private static List<int> CodePoints(string text)
    {
        var points = new List<int>();
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i])
                && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                points.Add(char.ConvertToUtf32(text[i], text[i + 1]));
                i++;
            }
            else
            {
                points.Add(text[i]);
            }
        }
        return points;
    }

    private static bool NoSurrogate(string text) => !text.Any(char.IsSurrogate);

    private static bool IsWellFormed(string text) =>
        CodePoints(text).TrueForAll(point => point is < 0xD800 or > 0xDFFF);

    private static bool IsOneAstralCharacter(string text) =>
        text.Length == 2 && char.IsHighSurrogate(text[0]) && char.IsLowSurrogate(text[1]);

    private static string Show(string text) =>
        text.Length == 0
            ? "\"\""
            : "\"" + string.Concat(text.Select(c => c is >= ' ' and < '\u007F'
                ? c.ToString()
                : "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture)))
                + "\"";
}
