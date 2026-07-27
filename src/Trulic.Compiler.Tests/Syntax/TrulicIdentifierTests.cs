using System.Globalization;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Tests for <see cref="TrulicIdentifier"/>, the single owner of the identifier
/// character rule and of canonical (NFC) name spelling (#579). The lexer, LSP
/// rename validation, and whole-word replacement all route through this type;
/// if they re-derived the rule they would drift and start refusing (or
/// mis-splitting) legal source.
/// </summary>
public class TrulicIdentifierTests
{
    // -----------------------------------------------------------------------
    // The Mn/Mc continue class (UAX #31)
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData('\u0301')] // COMBINING ACUTE ACCENT (Mn)
    [InlineData('\u0300')] // COMBINING GRAVE ACCENT (Mn) — the fast-path boundary
    [InlineData('\u093e')] // DEVANAGARI VOWEL SIGN AA (Mc)
    [InlineData('\u0655')] // ARABIC HAMZA BELOW (Mn)
    public void IsCombiningMark_AcceptsNonSpacingAndSpacingMarks(char c)
    {
        Assert.True(TrulicIdentifier.IsCombiningMark(c));
        Assert.True(TrulicIdentifier.IsContinue(c));
        // A mark never STARTS an identifier.
        Assert.False(TrulicIdentifier.IsStart(c));
    }

    [Theory]
    [InlineData('\u20e3')] // COMBINING ENCLOSING KEYCAP (Me)
    [InlineData('\u20dd')] // COMBINING ENCLOSING CIRCLE (Me)
    [InlineData('a')]
    [InlineData('_')]
    [InlineData('9')]
    [InlineData(' ')]
    public void IsCombiningMark_RejectsEnclosingMarksAndOrdinaryCharacters(char c) =>
        Assert.False(TrulicIdentifier.IsCombiningMark(c));

    [Fact]
    public void IsCombiningMark_AsciiFastPath_AgreesWithUnicodeCategoriesEverywhere()
    {
        // The `c >= '\u0300'` guard keeps the category lookup off the lexer's
        // hot loop. It is only correct because no Mn/Mc code point exists below
        // U+0300 — sweep the whole BMP and assert the fast path never disagrees
        // with the category, so a future Unicode table change cannot silently
        // make the optimization wrong.
        for (var c = 0; c <= 0xFFFF; c++)
        {
            var ch = (char)c;
            var byCategory = CharUnicodeInfo.GetUnicodeCategory(ch)
                is UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark;
            Assert.Equal(byCategory, TrulicIdentifier.IsCombiningMark(ch));
        }
    }

    // -----------------------------------------------------------------------
    // Start / continue / validity
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("a")]
    [InlineData("_foo")]
    [InlineData("item2")]
    [InlineData("caf\u00e9")]      // NFC
    [InlineData("cafe\u0301")]     // NFD — a mark continues the word
    [InlineData("q\u0301x")]       // mark mid-word, no precomposed form
    [InlineData("\ud55c")]         // Hangul (Lo)
    public void IsValid_AcceptsLegalNames(string name) =>
        Assert.True(TrulicIdentifier.IsValid(name));

    [Theory]
    [InlineData("")]
    [InlineData("9lives")]
    [InlineData("\u0301abc")]      // leading mark: no base to attach to
    [InlineData("a\u20e3")]        // enclosing mark is not a continue character
    [InlineData("has space")]
    [InlineData("has-hyphen")]
    public void IsValid_RejectsIllegalNames(string name) =>
        Assert.False(TrulicIdentifier.IsValid(name));

    // -----------------------------------------------------------------------
    // Canonicalization
    // -----------------------------------------------------------------------

    [Fact]
    public void Canonicalize_ComposesDecomposedNames()
    {
        Assert.Equal("caf\u00e9", TrulicIdentifier.Canonicalize("cafe\u0301"), StringComparer.Ordinal);
        // Already canonical: unchanged.
        Assert.Equal("caf\u00e9", TrulicIdentifier.Canonicalize("caf\u00e9"), StringComparer.Ordinal);
        // Hangul jamo compose with no combining mark involved.
        Assert.Equal("\ud55c", TrulicIdentifier.Canonicalize("\u1112\u1161\u11ab"), StringComparer.Ordinal);
    }

    [Fact]
    public void Canonicalize_KeepsMarksThatDoNotCompose()
    {
        // `q` + U+0301 has no precomposed form, so the canonical value still
        // contains the mark — and is therefore LONGER than a composed name of
        // the same visual width.
        Assert.Equal("q\u0301x", TrulicIdentifier.Canonicalize("q\u0301x"), StringComparer.Ordinal);
    }

    [Fact]
    public void Canonicalize_IsLenientOnIllFormedUtf16()
    {
        // A lone surrogate cannot be normalized; canonicalization returns it
        // unchanged rather than throwing, matching string-literal ingest.
        Assert.Equal("\ud800", TrulicIdentifier.Canonicalize("\ud800"), StringComparer.Ordinal);
    }
}
