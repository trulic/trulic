using System.Globalization;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// Pins the canonical string semantics helper (#375): code-point length for
/// strings, element count for collection overloads, and NFC normalization
/// (lenient <c>Nfc</c> vs strict <c>TryNfc</c>) at the ingest boundary.
/// </summary>
public class TrulicStringTests
{
    private const string ThumbsUp = "\U0001F44D"; // one code point, two UTF-16 units
    private const string CafeNfd = "cafe\u0301";  // five code points (combining acute)
    private const string CafeNfc = "caf\u00e9";   // four code points (precomposed é)

    // ------------------------------------------------------------------
    // Length(string): Unicode code points
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("", 0)]
    [InlineData("abc", 3)]
    [InlineData(ThumbsUp, 1)]
    [InlineData(ThumbsUp + ThumbsUp + "a", 3)]
    [InlineData(CafeNfd, 5)]  // combining mark is its own code point
    [InlineData(CafeNfc, 4)]
    public void Length_String_CountsCodePoints(string value, int expected) =>
        Assert.Equal(expected, TrulicString.Length(value));

    [Fact]
    public void Length_String_LoneSurrogates_CountOneEach_AndNeverThrow()
    {
        // Ill-formed UTF-16 stays total: each unpaired surrogate counts as one
        // code point. Built at runtime — InlineData serialization replaces
        // ill-formed attribute strings with U+FFFD.
        Assert.Equal(1, TrulicString.Length("\ud800"));
        Assert.Equal(1, TrulicString.Length("\udc00"));
        Assert.Equal(3, TrulicString.Length("a\ud800b"));
        // A low surrogate before a high one does not pair.
        Assert.Equal(2, TrulicString.Length("\udc00\ud800"));
    }

    [Fact]
    public void Length_String_Null_Throws() =>
        Assert.Throws<ArgumentNullException>(() => TrulicString.Length((string)null!));

    [Fact]
    public void StartsWithAndEndsWith_AreOrdinalAcrossCultureAndSurrogates()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Assert.True(TrulicString.StartsWith("Istanbul", "I"));
            Assert.False(TrulicString.StartsWith("Istanbul", "ı"));
            Assert.True(TrulicString.EndsWith("a\ud800", "\ud800"));
            Assert.False(TrulicString.EndsWith("a\ud800", "\udc00"));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void IndexOf_SkipsMatchesInsideASurrogatePair()
    {
        Assert.Equal(Option.None<long>(), TrulicString.IndexOf(ThumbsUp, "\ud83d"));
        Assert.Equal(Option.None<long>(), TrulicString.IndexOf(ThumbsUp, "\udc4d"));
        Assert.Equal(Option.Some(2L), TrulicString.IndexOf(ThumbsUp + "x\udc4d", "\udc4d"));
    }

    [Fact]
    public void StartsWithAndEndsWith_DoNotSplitASurrogatePair()
    {
        Assert.False(TrulicString.StartsWith(ThumbsUp, "\ud83d"));
        Assert.False(TrulicString.EndsWith(ThumbsUp, "\udc4d"));
        Assert.True(TrulicString.StartsWith(ThumbsUp, ThumbsUp));
        Assert.True(TrulicString.EndsWith(ThumbsUp, ThumbsUp));
    }

    [Fact]
    public void StartsWithAndEndsWith_TotalBoundaryCases()
    {
        Assert.True(TrulicString.StartsWith("abc", ""));
        Assert.True(TrulicString.EndsWith("abc", ""));
        Assert.False(TrulicString.StartsWith("a", "ab"));
        Assert.False(TrulicString.EndsWith("a", "ba"));
    }

    [Fact]
    public void Slice_UsesCodePointsAndKeepsLoneSurrogates()
    {
        Assert.Equal(ThumbsUp, TrulicString.Slice("a" + ThumbsUp + "b", 1, 1));
        Assert.Equal("a" + ThumbsUp + "b", TrulicString.Slice("a" + ThumbsUp + "b", 0, 3));
        Assert.Equal("\ud800", TrulicString.Slice("a\ud800b", 1, 1));
        Assert.Equal("", TrulicString.Slice("abc", 9, 2));
        Assert.Equal("ab", TrulicString.Slice("abc", -9, 2));
        Assert.Equal("", TrulicString.Slice("abc", 1, 0));
    }

    // ------------------------------------------------------------------
    // Collection overloads: element count, so one emitted call form
    // dispatches by receiver type without changing list semantics
    // ------------------------------------------------------------------

    [Fact]
    public void Length_TrulicList_CountsElements()
    {
        Assert.Equal(0, TrulicString.Length(TrulicList.Of<int>()));
        Assert.Equal(3, TrulicString.Length(TrulicList.Of(1, 2, 3)));
        // Astral strings as elements: still element count, not code points.
        Assert.Equal(2, TrulicString.Length(TrulicList.Of(ThumbsUp, ThumbsUp)));
    }

    [Fact]
    public void Length_TrulicMap_CountsEntries()
    {
        var map = TrulicMap.Empty<string, int>().Set("a", 1).Set("b", 2);
        Assert.Equal(2, TrulicString.Length(map));
        Assert.Equal(0, TrulicString.Length(TrulicMap.Empty<string, int>()));
    }

    [Fact]
    public void Length_Array_CountsElements()
    {
        Assert.Equal(0, TrulicString.Length(Array.Empty<string>()));
        Assert.Equal(2, TrulicString.Length(new[] { "a", "b" }));
        Assert.Equal(3, TrulicString.Length(new byte[] { 1, 2, 3 }));
        Assert.Throws<ArgumentNullException>(() => TrulicString.Length((string[])null!));
    }

    // ------------------------------------------------------------------
    // Nfc / TryNfc
    // ------------------------------------------------------------------

    [Fact]
    public void Nfc_NormalizesNfdToNfc()
    {
        Assert.Equal(CafeNfc, TrulicString.Nfc(CafeNfd));
        Assert.Equal(CafeNfc, TrulicString.Nfc(CafeNfc));
        Assert.Equal("", TrulicString.Nfc(""));
        Assert.Equal(ThumbsUp, TrulicString.Nfc(ThumbsUp));
    }

    [Fact]
    public void Nfc_IllFormedUtf16_ReturnsInputUnchanged()
    {
        // Lenient seam (source literals): a lone surrogate cannot be
        // normalized; the value passes through rather than throwing.
        Assert.Equal("\ud800", TrulicString.Nfc("\ud800"));
    }

    [Fact]
    public void TryNfc_WellFormed_ReturnsTrueAndNormalizes()
    {
        Assert.True(TrulicString.TryNfc(CafeNfd, out var normalized));
        Assert.Equal(CafeNfc, normalized);
    }

    [Fact]
    public void TryNfc_IllFormedUtf16_ReturnsFalseWithOriginal()
    {
        // Strict seam (boundary parsers): ill-formed UTF-16 must be rejectable
        // as InvalidFormat, never admitted unnormalized.
        Assert.False(TrulicString.TryNfc("\ud800", out var value));
        Assert.Equal("\ud800", value);
    }

    [Fact]
    public void NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => TrulicString.Nfc(null!));
        Assert.Throws<ArgumentNullException>(() => TrulicString.TryNfc(null!, out _));
    }
}
