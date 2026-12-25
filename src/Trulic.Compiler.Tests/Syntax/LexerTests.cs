using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

public class LexerTests
{
    private static IReadOnlyList<Token> Lex(string source) => Lexer.Tokenize(source).Tokens;

    private static Token FirstNonNewline(string source) =>
        Lex(source).First(t => t.Kind != TokenKind.Newline);

    // -----------------------------------------------------------------------
    // Keywords
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("module", TokenKind.Module)]
    [InlineData("import", TokenKind.Import)]
    [InlineData("type", TokenKind.Type)]
    [InlineData("shape", TokenKind.Shape)]
    [InlineData("entity", TokenKind.Entity)]
    [InlineData("union", TokenKind.Union)]
    [InlineData("enum", TokenKind.Enum)]
    [InlineData("trait", TokenKind.Trait)]
    [InlineData("error", TokenKind.Error)]
    [InlineData("pure", TokenKind.Pure)]
    [InlineData("contextual", TokenKind.Contextual)]
    [InlineData("extern", TokenKind.Extern)]
    [InlineData("return", TokenKind.Return)]
    [InlineData("reject", TokenKind.Reject)]
    [InlineData("emit", TokenKind.Emit)]
    [InlineData("match", TokenKind.Match)]
    [InlineData("if", TokenKind.If)]
    [InlineData("else", TokenKind.Else)]
    [InlineData("let", TokenKind.Let)]
    [InlineData("table", TokenKind.Table)]
    [InlineData("true", TokenKind.True)]
    [InlineData("false", TokenKind.False)]
    [InlineData("private", TokenKind.Private)]
    [InlineData("public", TokenKind.Public)]
    public void Keyword_TokenizesCorrectly(string keyword, TokenKind expected)
    {
        var token = FirstNonNewline(keyword);
        Assert.Equal(expected, token.Kind);
        Assert.Equal(keyword, token.Value);
    }

    [Theory]
    [InlineData("as")]
    [InlineData("verify")]
    [InlineData("example")]
    [InlineData("tag")]
    [InlineData("projection")]
    [InlineData("transitions")]
    [InlineData("check")]
    [InlineData("rejects")]
    [InlineData("emits")]
    [InlineData("with")]
    [InlineData("using")]
    [InlineData("because")]
    [InlineData("rationale")]
    [InlineData("when")]
    [InlineData("init")]
    [InlineData("handles")]
    [InlineData("on")]
    [InlineData("propagates")]
    [InlineData("redacts")]
    [InlineData("blocks")]
    [InlineData("is")]
    [InlineData("not")]
    [InlineData("tagged")]
    [InlineData("fulfills")]
    [InlineData("rounded")]
    [InlineData("to")]
    [InlineData("by")]
    [InlineData("forall")]
    [InlineData("implement")]
    [InlineData("never")]
    [InlineData("where")]
    [InlineData("impl")]
    [InlineData("it")]
    public void ContextualLowercaseKeywords_TokenizeAsIdentifiers(string word)
    {
        var token = FirstNonNewline(word);
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal(word, token.Value);
    }

    [Theory]
    [InlineData("Ceiling")]
    [InlineData("Floor")]
    [InlineData("HalfUp")]
    [InlineData("HalfDown")]
    [InlineData("HalfEven")]
    [InlineData("Truncate")]
    [InlineData("Away")]
    public void ContextualRoundingModes_TokenizeAsTypeIdentifiers(string word)
    {
        var token = FirstNonNewline(word);
        Assert.Equal(TokenKind.TypeIdentifier, token.Kind);
        Assert.Equal(word, token.Value);
    }

    [Fact]
    public void QuestionMark_TokenizesAsQuestion()
    {
        var token = FirstNonNewline("?");
        Assert.Equal(TokenKind.Question, token.Kind);
        Assert.Equal("?", token.Value);
    }

    [Fact]
    public void Namespace_IsNoLongerAKeyword_LexesAsIdentifier()
    {
        // The `namespace` clause was removed from the language (ADR-0014); the
        // word is now an ordinary identifier, not a reserved keyword.
        var token = FirstNonNewline("namespace");
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal("namespace", token.Value);
    }

    [Fact]
    public void RetiredForbidden_IsNoLongerAKeyword_LexesAsIdentifier()
    {
        // #744: `never` replaced the retired keyword. The parser still reads the old
        // word at a transitions member position so `compile fix` can rewrite
        // it, but the language no longer reserves it.
        var token = FirstNonNewline(RetiredTransitionSpellings.Forbidden);
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal(RetiredTransitionSpellings.Forbidden, token.Value);
    }

    [Theory]
    [InlineData("foreach")]
    [InlineData("in")]
    [InlineData("and")]
    [InlineData("or")]
    [InlineData("exists")]
    public void ReleasedKeywords_AreNoLongerReserved_LexAsIdentifiers(string word)
    {
        // #917: words with no parser production are not reserved.
        var token = FirstNonNewline(word);
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal(word, token.Value);
    }

    // --- PascalCase keywords ---

    [Theory]
    [InlineData("Some", TokenKind.Some)]
    [InlineData("None", TokenKind.None)]
    [InlineData("Option", TokenKind.Option)]
    [InlineData("Result", TokenKind.Result)]
    [InlineData("List", TokenKind.List)]
    [InlineData("Map", TokenKind.Map)]
    public void PascalCaseKeyword_TokenizesCorrectly(string keyword, TokenKind expected)
    {
        var token = FirstNonNewline(keyword);
        Assert.Equal(expected, token.Kind);
    }

    // Keywords have exactly one canonical casing: type and value constructors are
    // PascalCase (`Some`, `Option`, ...), booleans are lowercase (`true`/`false`).
    // The off-casing is a plain identifier, not a reserved word — lexing to the
    // ordinary identifier kind for its casing (PascalCase → TypeIdentifier).
    [Theory]
    [InlineData("some", TokenKind.Identifier)]
    [InlineData("none", TokenKind.Identifier)]
    [InlineData("option", TokenKind.Identifier)]
    [InlineData("result", TokenKind.Identifier)]
    [InlineData("list", TokenKind.Identifier)]
    [InlineData("map", TokenKind.Identifier)]
    [InlineData("True", TokenKind.TypeIdentifier)]
    [InlineData("False", TokenKind.TypeIdentifier)]
    public void OffCasingKeyword_IsAnIdentifier(string word, TokenKind expected)
    {
        var token = FirstNonNewline(word);
        Assert.Equal(expected, token.Kind);
        Assert.Equal(word, token.Value);
    }

    // -----------------------------------------------------------------------
    // Identifiers
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("myVar")]
    [InlineData("order")]
    [InlineData("camelCase")]
    [InlineData("x")]
    public void LowercaseStart_IsIdentifier(string name)
    {
        var token = FirstNonNewline(name);
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal(name, token.Value);
    }

    [Theory]
    [InlineData("Order")]
    [InlineData("MyType")]
    [InlineData("PascalCase")]
    public void UppercaseStart_IsTypeIdentifier(string name)
    {
        var token = FirstNonNewline(name);
        Assert.Equal(TokenKind.TypeIdentifier, token.Kind);
        Assert.Equal(name, token.Value);
    }

    [Fact]
    public void IdentifierWithDigits_Works()
    {
        var token = FirstNonNewline("item2");
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal("item2", token.Value);
    }

    [Fact]
    public void IdentifierWithUnderscore_Works()
    {
        var token = FirstNonNewline("my_var");
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal("my_var", token.Value);
    }

    [Fact]
    public void SingleLeadingUnderscoreIdentifier_IsAllowedWithoutDiagnostic()
    {
        // Only a *double* leading underscore is reserved; `_foo` is a normal
        // identifier and must not be diagnosed (boundary for #483).
        var result = Lexer.Tokenize("_foo");
        Assert.Empty(result.Diagnostics);
        var token = result.Tokens.First(t => t.Kind != TokenKind.Newline);
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal("_foo", token.Value);
    }

    [Fact]
    public void DoubleUnderscoreIdentifier_LexesAsSingleReservedIdentifier()
    {
        // `__foo` must scan as ONE identifier token with a reserved-name
        // diagnostic — not split into a `_` wildcard plus `_foo` identifier,
        // which produced a baffling downstream error (#483).
        var result = Lexer.Tokenize("__foo");

        var content = result.Tokens
            .Where(t => t.Kind != TokenKind.Newline && t.Kind != TokenKind.Eof)
            .ToList();
        var token = Assert.Single(content);
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal("__foo", token.Value);
        Assert.Equal(1, token.Line);
        Assert.Equal(1, token.Column);
        Assert.Equal(6, token.EndColumn); // spans all five characters (`__foo`)

        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.DoubleUnderscoreIdentifier, diag.Code);
        Assert.Equal(
            "Identifier '__foo' may not start with a double underscore", diag.Message);
        Assert.Equal(1, diag.Location.Line);
        Assert.Equal(1, diag.Location.Column);
        Assert.Equal("double underscore is reserved", diag.Label);
        Assert.Equal(
            "use a single leading underscore (`_name`) or rename the binding", diag.Help);
    }

    [Fact]
    public void BareDoubleUnderscore_IsAReservedIdentifier_NotTwoWildcards()
    {
        // `__` alone is caught by the same rule (the `_`-followed-by-`_` branch),
        // so it never leaks two `Underscore` wildcard tokens.
        var result = Lexer.Tokenize("__");
        var token = Assert.Single(
            result.Tokens, t => t.Kind != TokenKind.Newline && t.Kind != TokenKind.Eof);
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal("__", token.Value);
        Assert.Equal(DiagnosticCodes.DoubleUnderscoreIdentifier, Assert.Single(result.Diagnostics).Code);
    }

    /// <summary>
    /// The row blank `___` (#1276 Q2) is the one `__` word the lexer takes as
    /// a name, so a suggested row parses and formats; analysis reports it
    /// (UndefinedReferenceAnalyzer). `____` is still reserved, and so are `nameof`, a call in the generated C#,
    /// and the endings `__Body` and `__Impl`, which name a function's own body there.
    /// </summary>
    [Theory]
    [InlineData("___", false)]
    [InlineData("____", true)]
    [InlineData("nameof", true)]
    [InlineData("nameOf", false)]
    [InlineData("fee__Body", true)]
    [InlineData("fee__Impl", true)]
    [InlineData("fee__c", false)]
    public void TheRowBlank_LexesAsAName_AndNoLongerWordIsReserved(string word, bool reserved)
    {
        var result = Lexer.Tokenize(word);

        var token = Assert.Single(
            result.Tokens, t => t.Kind != TokenKind.Newline && t.Kind != TokenKind.Eof);
        Assert.Equal((TokenKind.Identifier, word), (token.Kind, token.Value));
        Assert.Equal(
            reserved ? [DiagnosticCodes.DoubleUnderscoreIdentifier] : [],
            result.Diagnostics.Select(d => d.Code).ToArray());
    }

    // -----------------------------------------------------------------------
    // String literals
    // -----------------------------------------------------------------------

    [Fact]
    public void SimpleString_Tokenizes()
    {
        var token = FirstNonNewline("\"hello\"");
        Assert.Equal(TokenKind.StringLiteral, token.Kind);
        Assert.Equal("hello", token.Value);
    }

    [Fact]
    public void EmptyString_Tokenizes()
    {
        var token = FirstNonNewline("\"\"");
        Assert.Equal(TokenKind.StringLiteral, token.Kind);
        Assert.Equal("", token.Value);
    }

    [Fact]
    public void StringWithEscapes_NewlineAndTab()
    {
        var token = FirstNonNewline("\"a\\nb\\tc\"");
        Assert.Equal("a\nb\tc", token.Value);
    }

    [Fact]
    public void StringWithEscapedQuote()
    {
        var token = FirstNonNewline("\"say \\\"hi\\\"\"");
        Assert.Equal("say \"hi\"", token.Value);
    }

    [Fact]
    public void StringWithEscapedBackslash()
    {
        var token = FirstNonNewline("\"path\\\\file\"");
        Assert.Equal("path\\file", token.Value);
    }

    // -----------------------------------------------------------------------
    // Unterminated strings
    // -----------------------------------------------------------------------

    [Fact]
    public void UnterminatedString_ReportsDiagnostic()
    {
        var result = Lexer.Tokenize("\"hello");
        Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnterminatedString, result.Diagnostics[0].Code);
        Assert.Equal(DiagnosticSeverity.Error, result.Diagnostics[0].Severity);
        Assert.Equal(1, result.Diagnostics[0].Location.Line);
        Assert.Equal(1, result.Diagnostics[0].Location.Column);
    }

    [Fact]
    public void UnterminatedString_StillProducesToken()
    {
        var result = Lexer.Tokenize("\"hello");
        var strToken = result.Tokens.First(t => t.Kind == TokenKind.StringLiteral);
        Assert.Equal("hello", strToken.Value);
    }

    [Fact]
    public void UnterminatedString_WithEscapes_ReportsDiagnostic()
    {
        var result = Lexer.Tokenize("\"hello\\nworld");
        Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnterminatedString, result.Diagnostics[0].Code);
    }

    [Fact]
    public void UnterminatedString_Empty_ReportsDiagnostic()
    {
        var result = Lexer.Tokenize("\"");
        Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnterminatedString, result.Diagnostics[0].Code);
    }

    [Fact]
    public void UnterminatedString_AtNewline_ReportsDiagnostic()
    {
        var result = Lexer.Tokenize("\"hello\nworld");
        Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnterminatedString, result.Diagnostics[0].Code);
        // The partial token should only contain content before the newline
        var strToken = result.Tokens.First(t => t.Kind == TokenKind.StringLiteral);
        Assert.Equal("hello", strToken.Value);
    }

    [Fact]
    public void UnterminatedString_AtNewline_ContinuesLexing()
    {
        var result = Lexer.Tokenize("\"hello\n42");
        Assert.Single(result.Diagnostics);
        // Lexer should recover and tokenize the 42 after the newline
        Assert.Contains(result.Tokens, t => t.Kind == TokenKind.IntegerLiteral && t.Value == "42");
    }

    [Fact]
    public void TerminatedString_NoDiagnostics()
    {
        var result = Lexer.Tokenize("\"hello\"");
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void StringLiteral_NfdSource_IsNormalizedToNfc()
    {
        // #375: string literal VALUES are NFC-normalized at lex time, so
        // `check value == "caf\u00e9"` behaves identically whether the editor saved
        // the literal as NFC (é) or NFD (e + combining U+0301). Only the value
        // is normalized — the token span still covers the raw source characters.
        var token = FirstNonNewline("\"cafe\u0301\"");
        Assert.Equal(TokenKind.StringLiteral, token.Kind);
        Assert.Equal("caf\u00e9", token.Value);
        // The span reflects the raw NFD source (open quote at column 1, five
        // content chars, closing quote consumed at column 7), not the shorter
        // normalized value.
        Assert.Equal(1, token.Column);
        Assert.Equal(8, token.EndColumn);
    }

    [Fact]
    public void StringLiteral_NfdViaEscapes_IsNormalizedToNfc()
    {
        // A combining mark written as a `\uXXXX` escape composes the same way:
        // the pinned semantics is "string values are NFC", however produced.
        var token = FirstNonNewline("\"cafe\\u0301\"");
        Assert.Equal("caf\u00e9", token.Value);
    }

    [Fact]
    public void Identifier_NfdSource_IsNormalizedToNfc()
    {
        // #579: identifier token VALUES are NFC-normalized at lex time,
        // mirroring string literals (#375): a name declared in NFC and
        // referenced in NFD (editors differ) must be one symbol, not two
        // visually identical ones. Only the value is normalized — the token
        // span still covers the raw source characters.
        var result = Lexer.Tokenize("cafe\u0301");
        Assert.Empty(result.Diagnostics);
        var token = result.Tokens.First(t => t.Kind != TokenKind.Newline);
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal("caf\u00e9", token.Value);
        // Span reflects the raw NFD source: five chars, columns 1..6.
        Assert.Equal(1, token.Column);
        Assert.Equal(6, token.EndColumn);
    }

    [Fact]
    public void Identifier_NfcSource_IsUnchanged()
    {
        var result = Lexer.Tokenize("caf\u00e9");
        Assert.Empty(result.Diagnostics);
        var token = result.Tokens.First(t => t.Kind != TokenKind.Newline);
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal("caf\u00e9", token.Value);
        Assert.Equal(1, token.Column);
        Assert.Equal(5, token.EndColumn);
    }

    [Fact]
    public void TypeIdentifier_NfdSource_IsNormalizedToNfc()
    {
        // Classification (upper-case first char => TypeIdentifier) and the
        // stored value must both see the canonical form.
        var result = Lexer.Tokenize("Cafe\u0301");
        Assert.Empty(result.Diagnostics);
        var token = result.Tokens.First(t => t.Kind != TokenKind.Newline);
        Assert.Equal(TokenKind.TypeIdentifier, token.Kind);
        Assert.Equal("Caf\u00e9", token.Value);
    }

    [Fact]
    public void Identifier_CombiningMarkMidWord_ScansAsOneToken()
    {
        // A combining mark in continue position must not split the word:
        // NFD "cafe\u0301s" is one identifier whose value composes to NFC.
        var result = Lexer.Tokenize("cafe\u0301s");
        Assert.Empty(result.Diagnostics);
        var tokens = result.Tokens.Where(t => t.Kind != TokenKind.Newline && t.Kind != TokenKind.Eof).ToList();
        var token = Assert.Single(tokens);
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal("caf\u00e9s", token.Value);
    }

    [Fact]
    public void Identifier_MarkRetainedWhenItDoesNotCompose_ValueKeepsTheMark()
    {
        // Not every base+mark pair has a precomposed form: `q` + U+0301 has no
        // NFC singleton, so the mark SURVIVES in the canonical value. Widening
        // continue position therefore admits names whose value legitimately
        // contains a combining mark, which downstream (emitted C#, docs) must
        // carry verbatim.
        var result = Lexer.Tokenize("q\u0301x");
        Assert.Empty(result.Diagnostics);
        var token = result.Tokens.First(t => t.Kind != TokenKind.Newline);
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal("q\u0301x", token.Value);
        Assert.Equal(1, token.Column);
        Assert.Equal(4, token.EndColumn);
    }

    [Fact]
    public void CombiningMark_AtIdentifierStart_IsStillTRULIC1006()
    {
        // Marks are legal only in CONTINUE position (UAX #31): a leading mark
        // has no base to attach to and must not start a word.
        var result = Lexer.Tokenize("\u0301abc");
        var error = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.UnexpectedCharacter);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("U+0301", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, error.Location.Line);
        Assert.Equal(1, error.Location.Column);
        // The mark is skipped; `abc` still lexes as its own identifier.
        var token = result.Tokens.First(t => t.Kind != TokenKind.Newline);
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal("abc", token.Value);
    }

    /// <summary>An editor shows the text after such a character in another order, so a reviewer reads other code.</summary>
    [Theory]
    [InlineData("// a\r\n  // b \u202e c", 2, 8, "202E")]
    [InlineData("let a = \"x\u2066y\"", 1, 11, "2066")]
    [InlineData("a \u202a b", 1, 3, "202A")]
    [InlineData("/// doc \u2069", 1, 9, "2069")]
    public void ACharacterThatChangesTheDirectionOfText_IsRefusedEverywhere(string source, int line, int column, string code)
    {
        var error = Assert.Single(Lexer.Tokenize(source).Diagnostics);
        Assert.Equal(DiagnosticCodes.TextDirectionCharacter, error.Code);
        Assert.Equal((line, column), (error.Location.Line, error.Location.Column));
        Assert.Equal($"The character U+{code} makes an editor show this text in another order than Trulic reads it", error.Message);
        Assert.Equal($"remove it, or write `\\u{code}` in a string", error.Help);
    }

    [Theory]
    [InlineData("let a = \"caf\ufffd\"", 1, 13)]
    [InlineData("a\n// caf\ufffd\ufffd", 2, 7)]
    [InlineData("a \ufffd b", 1, 3)]
    public void TextThatIsNotUtf8_IsRefusedEverywhere(string source, int line, int column)
    {
        var error = Assert.Single(Lexer.Tokenize(source).Diagnostics);
        Assert.Equal((DiagnosticCodes.UnreadableText, line, column), (error.Code, error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void AnEscapeForTheReplacementCharacter_IsText() =>
        Assert.Empty(Lexer.Tokenize("let a = \"\\uFFFD\"").Diagnostics);

    [Fact]
    public void AControlCharacter_IsNamedByItsNumberOnly() =>
        Assert.Equal("Unexpected character (U+001B)", Assert.Single(Lexer.Tokenize("a \u001b").Diagnostics).Message);

    [Fact]
    public void EnclosingMark_IsRejected_NotAnIdentifierCharacter()
    {
        // The continue class is Mn/Mc only. U+20E3 COMBINING ENCLOSING KEYCAP
        // is Me and stays out, so it ends the word and is diagnosed \u2014 the
        // deliberate UAX #31 boundary, pinned so it can't drift silently.
        var result = Lexer.Tokenize("a\u20e3");
        var error = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.UnexpectedCharacter);
        Assert.Contains("U+20E3", error.Message, StringComparison.Ordinal);
        var token = result.Tokens.First(t => t.Kind != TokenKind.Newline);
        Assert.Equal(TokenKind.Identifier, token.Kind);
        Assert.Equal("a", token.Value);
        Assert.Equal(2, token.EndColumn);
    }

    [Theory]
    [InlineData("123\u0301", TokenKind.IntegerLiteral, "123")]
    [InlineData("0xFF\u0301", TokenKind.HexLiteral, "0xFF")]
    public void CombiningMark_AfterNumericLiteral_DoesNotJoinTheNumber(
        string source, TokenKind expectedKind, string expectedValue)
    {
        // The numeric scanner is untouched by the identifier widening: a mark
        // after a number is not part of the literal, so the literal ends and
        // the mark is diagnosed.
        var result = Lexer.Tokenize(source);
        Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.UnexpectedCharacter);
        var token = result.Tokens.First(t => t.Kind != TokenKind.Newline);
        Assert.Equal(expectedKind, token.Kind);
        Assert.Equal(expectedValue, token.Value);
    }

    [Fact]
    public void StringLiteral_LoneSurrogateEscape_PassesThroughUnchanged()
    {
        // Ill-formed UTF-16 (a lone surrogate via \uD800) cannot be normalized;
        // the lexer must not crash and keeps the raw value.
        var token = FirstNonNewline("\"\\ud800\"");
        Assert.Equal(TokenKind.StringLiteral, token.Kind);
        Assert.Equal("\ud800", token.Value);
    }

    [Fact]
    public void StringLiteral_AstralCharacters_RoundTrip()
    {
        // "\U0001F44D" (U+1F44D) is already NFC; normalization must not disturb
        // it. Written as an 8-digit \U escape: \u takes exactly four.
        var token = FirstNonNewline("\"\U0001F44D\"");
        Assert.Equal("\U0001F44D", token.Value);
    }

    [Fact]
    public void BackslashBeforeNewline_EndsStringAndKeepsLineNumbersInSync()
    {
        // A `\` immediately before a line terminator is NOT a continuation
        // escape: the newline ends the (unterminated) string and must still
        // increment `line`, so every later token keeps its true line number.
        // The bug consumed the newline as part of a `\<newline>` escape,
        // desyncing every subsequent span by one line (#483).
        var result = Lexer.Tokenize("\"ab\\\nx");

        Assert.Equal(DiagnosticCodes.UnterminatedString, Assert.Single(result.Diagnostics).Code);

        var str = result.Tokens.First(t => t.Kind == TokenKind.StringLiteral);
        Assert.Equal("ab\\", str.Value); // trailing backslash kept; newline not swallowed
        Assert.Equal(1, str.Line);

        // The identifier after the newline must report line 2, column 1 — with
        // the desync bug it landed on line 1 (or the whole line was swallowed).
        var ident = result.Tokens.First(t => t.Kind == TokenKind.Identifier);
        Assert.Equal("x", ident.Value);
        Assert.Equal(2, ident.Line);
        Assert.Equal(1, ident.Column);

        var eof = result.Tokens[^1];
        Assert.Equal(TokenKind.Eof, eof.Kind);
        Assert.Equal(2, eof.Line);
    }

    [Fact]
    public void BackslashBeforeNewline_DoesNotSwallowTheFollowingLine()
    {
        // The unterminated-variant regression: the content after the newline
        // must be tokenized as source, not absorbed into the string (#483).
        var result = Lexer.Tokenize("\"ab\\\n42\n");
        Assert.Equal(DiagnosticCodes.UnterminatedString, Assert.Single(result.Diagnostics).Code);
        var number = result.Tokens.First(t => t.Kind == TokenKind.IntegerLiteral);
        Assert.Equal("42", number.Value);
        Assert.Equal(2, number.Line);
    }

    // -----------------------------------------------------------------------
    // Numeric literals
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("0", "0")]
    [InlineData("1", "1")]
    [InlineData("42", "42")]
    [InlineData("999999", "999999")]
    public void IntegerLiteral_Tokenizes(string input, string expected)
    {
        var token = FirstNonNewline(input);
        Assert.Equal(TokenKind.IntegerLiteral, token.Kind);
        Assert.Equal(expected, token.Value);
    }

    [Theory]
    [InlineData("0.00", "0.00")]
    [InlineData("3.14", "3.14")]
    [InlineData("100.50", "100.50")]
    [InlineData("0.001", "0.001")]
    public void DecimalLiteral_Tokenizes(string input, string expected)
    {
        var token = FirstNonNewline(input);
        Assert.Equal(TokenKind.DecimalLiteral, token.Kind);
        Assert.Equal(expected, token.Value);
    }

    [Theory]
    [InlineData("0xDEADBEEF")]
    [InlineData("0xFF")]
    [InlineData("0x00")]
    [InlineData("0xAbCd")]
    public void HexLiteral_Tokenizes(string input)
    {
        var token = FirstNonNewline(input);
        Assert.Equal(TokenKind.HexLiteral, token.Kind);
        Assert.Equal(input, token.Value);
    }

    [Theory]
    [InlineData("0x")]
    [InlineData("0X")]
    [InlineData("0xZZ")]
    public void HexLiteral_WithNoDigits_ReportsDiagnostic(string input)
    {
        var result = Lexer.Tokenize(input);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.InvalidLiteral, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(1, diag.Location.Column);
    }

    [Theory]
    [InlineData("0x")]
    [InlineData("0X")]
    [InlineData("0xZZ")]
    public void HexLiteral_WithNoDigits_SuppressesToken(string input)
    {
        // A digit-less hex literal must not produce a HexLiteral token: a "0x"
        // value violates the token contract and fails downstream (codegen emits
        // the raw text). The diagnostic is the only signal.
        var result = Lexer.Tokenize(input);
        Assert.DoesNotContain(result.Tokens, t => t.Kind == TokenKind.HexLiteral);
    }

    [Fact]
    public void HexLiteral_WithDigits_ReportsNoDiagnostic()
    {
        var result = Lexer.Tokenize("0xFF");
        Assert.Empty(result.Diagnostics);
    }

    // -----------------------------------------------------------------------
    // Digit separators and leading-dot decimals (#422)
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("1_000", "1000")]
    [InlineData("1_000_000", "1000000")]
    [InlineData("10_00", "1000")]
    public void IntegerLiteral_WithSeparators_StripsUnderscores(string input, string expected)
    {
        var result = Lexer.Tokenize(input);
        Assert.Empty(result.Diagnostics);
        var token = result.Tokens.First(t => t.Kind == TokenKind.IntegerLiteral);
        Assert.Equal(expected, token.Value);
    }

    [Theory]
    [InlineData("3.141_592", "3.141592")]
    [InlineData("1_000.000_5", "1000.0005")]
    public void DecimalLiteral_WithSeparators_StripsUnderscores(string input, string expected)
    {
        var result = Lexer.Tokenize(input);
        Assert.Empty(result.Diagnostics);
        var token = result.Tokens.First(t => t.Kind == TokenKind.DecimalLiteral);
        Assert.Equal(expected, token.Value);
    }

    [Fact]
    public void HexLiteral_WithSeparators_StripsUnderscores()
    {
        var result = Lexer.Tokenize("0xDEAD_BEEF");
        Assert.Empty(result.Diagnostics);
        var token = result.Tokens.First(t => t.Kind == TokenKind.HexLiteral);
        Assert.Equal("0xDEADBEEF", token.Value);
    }

    [Theory]
    [InlineData(".5", "0.5")]
    [InlineData(".001", "0.001")]
    [InlineData(".1_5", "0.15")]
    public void LeadingDotDecimal_Tokenizes(string input, string expected)
    {
        var result = Lexer.Tokenize(input);
        Assert.Empty(result.Diagnostics);
        var token = result.Tokens.First(t => t.Kind == TokenKind.DecimalLiteral);
        Assert.Equal(expected, token.Value);
    }

    // The single message emitted by Lexer.SeparatorDiagnostic for every illegal
    // digit-separator placement. Pinned in full (not by substring) so a wording
    // mutation is caught.
    private const string SeparatorMessage =
        "Digit separator '_' may not lead, trail, double up, or sit next to the decimal point";

    [Theory]
    [InlineData("1_")]       // trailing separator
    [InlineData("1__0")]     // doubled separator
    [InlineData("1_.5")]     // separator before the decimal point
    [InlineData("3._5")]     // separator after the decimal point (fraction-leading, #512)
    [InlineData("3._000_5")] // separator leading the fraction group (#512)
    [InlineData("0x_FF")]    // leading separator in hex digits
    public void NumericLiteral_WithBadSeparator_ReportsDiagnostic(string input)
    {
        var result = Lexer.Tokenize(input);

        // Exactly one diagnostic: the whole set, not merely "contains one". Each
        // bare literal starts at column 1, so the caret pins to (1,1). This keeps
        // a later added input from masking a regressed or extra diagnostic.
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.InvalidLiteral, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(SeparatorMessage, diag.Message);
        Assert.Equal(1, diag.Location.Line);
        Assert.Equal(1, diag.Location.Column);
    }

    [Fact]
    public void FractionLeadingSeparator_ReportsDiagnostic_NotSilentMemberAccess()
    {
        // `3._5`: `_5` reads as a digit-separated fraction group, so it must enter
        // the decimal path and report the separator error at the literal's start —
        // not silently lex as member access `3 . _5` and slip through to codegen
        // as invalid C# (#512, docs/language-reference.md §3.1.1).
        var result = Lexer.Tokenize("return 3._5;");

        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.InvalidLiteral, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(SeparatorMessage, diag.Message);
        Assert.Equal(1, diag.Location.Line);
        Assert.Equal(8, diag.Location.Column); // the `3`, one-based, after `return `

        // The whole token stream: `return`, the recovered `3.5` decimal, `;`, EOF.
        // The `.` and `_5` never surface as a Dot + identifier member access.
        Assert.Equal(
            new[]
            {
                TokenKind.Return,
                TokenKind.DecimalLiteral,
                TokenKind.Semicolon,
                TokenKind.Eof,
            },
            result.Tokens.Select(t => t.Kind).ToArray());
        Assert.Equal("3.5", result.Tokens[1].Value);
    }

    [Fact]
    public void FractionLeadingUnderscore_WithNoDigit_StaysMemberAccess()
    {
        // `3._foo` has no digit after the underscore, so it is genuine member/path
        // access and must stay Integer Dot Identifier — the counterpart to the
        // fraction-leading case above (#512).
        var tokens = Lex("3._foo").Where(t => t.Kind != TokenKind.Eof).ToArray();
        Assert.Equal(TokenKind.IntegerLiteral, tokens[0].Kind);
        Assert.Equal("3", tokens[0].Value);
        Assert.Equal(TokenKind.Dot, tokens[1].Kind);
        Assert.Equal(TokenKind.Identifier, tokens[2].Kind);
        Assert.Equal("_foo", tokens[2].Value);
        Assert.Empty(Lexer.Tokenize("3._foo").Diagnostics);
    }

    [Fact]
    public void MemberAccess_NotConfusedWithLeadingDotDecimal()
    {
        // `x.field` must stay Identifier Dot Identifier — a `.` before a letter
        // is member access, not a decimal.
        var tokens = Lex("x.field");
        Assert.Equal(TokenKind.Identifier, tokens[0].Kind);
        Assert.Equal(TokenKind.Dot, tokens[1].Kind);
        Assert.Equal(TokenKind.Identifier, tokens[2].Kind);
    }

    // -----------------------------------------------------------------------
    // Unknown characters
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("\u00a7")]
    [InlineData("#")]
    [InlineData("\u200b")] // zero-width space
    public void UnknownCharacter_ReportsDiagnostic(string input)
    {
        var result = Lexer.Tokenize(input);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnexpectedCharacter, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    [Fact]
    public void UnknownCharacter_StillRecoversAndLexesRest()
    {
        var result = Lexer.Tokenize("\u00a7 42");
        Assert.Single(result.Diagnostics);
        var intToken = result.Tokens.First(t => t.Kind == TokenKind.IntegerLiteral);
        Assert.Equal("42", intToken.Value);
    }

    [Fact]
    public void UnknownCharacter_NonBmp_ReportsFullCodePoint()
    {
        // A non-BMP character (emoji) is a UTF-16 surrogate pair: it must report
        // one diagnostic with the real code point, not a split lone surrogate.
        var result = Lexer.Tokenize("\U0001F600");
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnexpectedCharacter, diag.Code);
        Assert.Contains("U+1F600", diag.Message);
    }

    [Fact]
    public void UnknownCharacters_ContiguousRun_CollapseToOneDiagnostic()
    {
        // A run of garbage reports once, not per character (cascade suppression).
        var result = Lexer.Tokenize("\u00a7\u00a7\u00a7");
        Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnexpectedCharacter, result.Diagnostics[0].Code);
    }

    [Fact]
    public void UnknownCharacters_SeparatedRuns_ReportPerRun()
    {
        // Two runs split by whitespace report once each.
        var result = Lexer.Tokenize("\u00a7\u00a7\u00a7 %%%");
        Assert.Equal(2, result.Diagnostics.Count);
    }

    // -----------------------------------------------------------------------
    // Operators
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("+", TokenKind.Plus)]
    [InlineData("-", TokenKind.Minus)]
    [InlineData("*", TokenKind.Star)]
    [InlineData("/", TokenKind.Slash)]
    [InlineData("!", TokenKind.Bang)]
    [InlineData("=", TokenKind.Equals)]
    [InlineData("<", TokenKind.LessThan)]
    [InlineData(">", TokenKind.GreaterThan)]
    public void SingleCharOperator_Tokenizes(string op, TokenKind expected)
    {
        var token = FirstNonNewline(op);
        Assert.Equal(expected, token.Kind);
    }

    [Theory]
    [InlineData("==", TokenKind.EqualEqual)]
    [InlineData("!=", TokenKind.NotEqual)]
    [InlineData("<=", TokenKind.LessEqual)]
    [InlineData(">=", TokenKind.GreaterEqual)]
    [InlineData("&&", TokenKind.AndAnd)]
    [InlineData("||", TokenKind.OrOr)]
    [InlineData("=>", TokenKind.Arrow)]
    public void TwoCharOperator_Tokenizes(string op, TokenKind expected)
    {
        var token = FirstNonNewline(op);
        Assert.Equal(expected, token.Kind);
        Assert.Equal(op, token.Value);
    }

    // -----------------------------------------------------------------------
    // Punctuation
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("{", TokenKind.LBrace)]
    [InlineData("}", TokenKind.RBrace)]
    [InlineData("(", TokenKind.LParen)]
    [InlineData(")", TokenKind.RParen)]
    [InlineData("[", TokenKind.LBracket)]
    [InlineData("]", TokenKind.RBracket)]
    [InlineData(",", TokenKind.Comma)]
    [InlineData(":", TokenKind.Colon)]
    [InlineData(".", TokenKind.Dot)]
    [InlineData("@", TokenKind.At)]
    [InlineData(";", TokenKind.Semicolon)]
    public void Punctuation_Tokenizes(string punct, TokenKind expected)
    {
        var token = FirstNonNewline(punct);
        Assert.Equal(expected, token.Kind);
    }

    [Fact]
    public void Underscore_Tokenizes()
    {
        var token = FirstNonNewline("_");
        Assert.Equal(TokenKind.Underscore, token.Kind);
    }

    // -----------------------------------------------------------------------
    // Comments
    // -----------------------------------------------------------------------

    [Fact]
    public void DocComment_PreservedWithText()
    {
        var tokens = Lex("/// This is a doc comment");
        var doc = tokens.First(t => t.Kind == TokenKind.DocComment);
        Assert.Equal("This is a doc comment", doc.Value);
    }

    [Fact]
    public void LineComment_Skipped()
    {
        var tokens = Lex("// this is a comment\n42");
        var nonTrivial = tokens.Where(t => t.Kind != TokenKind.Newline && t.Kind != TokenKind.Eof).ToList();
        Assert.Single(nonTrivial);
        Assert.Equal(TokenKind.IntegerLiteral, nonTrivial[0].Kind);
    }

    [Fact]
    public void BlockComment_Skipped()
    {
        var tokens = Lex("/* skip this */ 42");
        var nonTrivial = tokens.Where(t => t.Kind != TokenKind.Newline && t.Kind != TokenKind.Eof).ToList();
        Assert.Single(nonTrivial);
        Assert.Equal("42", nonTrivial[0].Value);
    }

    [Fact]
    public void MultilineBlockComment_Skipped()
    {
        var tokens = Lex("/* line1\nline2\nline3 */ 42");
        var nonTrivial = tokens.Where(t => t.Kind != TokenKind.Newline && t.Kind != TokenKind.Eof).ToList();
        Assert.Single(nonTrivial);
        Assert.Equal("42", nonTrivial[0].Value);
    }

    // -----------------------------------------------------------------------
    // Side-channel trivia (comments + blank lines)
    // -----------------------------------------------------------------------

    [Fact]
    public void LineComment_RecordedAsTrivia()
    {
        var trivia = Lexer.Tokenize("// a note\n42").Trivia;
        var entry = Assert.Single(trivia);
        Assert.Equal(TriviaKind.LineComment, entry.Kind);
        Assert.Equal(" a note", entry.Value);
        Assert.Equal(1, entry.Line);
        Assert.Equal(1, entry.Column);
    }

    [Fact]
    public void BlockComment_RecordedAsTrivia()
    {
        var trivia = Lexer.Tokenize("/* skip me */ 42").Trivia;
        var entry = Assert.Single(trivia);
        Assert.Equal(TriviaKind.BlockComment, entry.Kind);
        Assert.Equal(" skip me ", entry.Value);
        Assert.Equal(1, entry.Line);
        Assert.Equal(1, entry.Column);
    }

    [Fact]
    public void MultilineBlockComment_RecordsStartLineAndColumn()
    {
        var trivia = Lexer.Tokenize("entity\n  /* line1\nline2 */ 42").Trivia;
        var entry = Assert.Single(trivia);
        Assert.Equal(TriviaKind.BlockComment, entry.Kind);
        Assert.Equal(" line1\nline2 ", entry.Value);
        Assert.Equal(2, entry.Line);
        Assert.Equal(3, entry.Column);
    }

    [Fact]
    public void DocComment_IsNotTrivia()
    {
        var result = Lexer.Tokenize("/// doc comment\n42");
        Assert.Empty(result.Trivia);
        Assert.Contains(result.Tokens, t => t.Kind == TokenKind.DocComment);
    }

    [Fact]
    public void NoComments_TriviaIsEmpty() =>
        Assert.Empty(Lexer.Tokenize("entity Order { }").Trivia);

    [Fact]
    public void Trivia_IsRecordedInSourceOrder()
    {
        var trivia = Lexer.Tokenize("// first\n/* second */\n// third\n42").Trivia;
        Assert.Equal(
            new[] { "first", "second", "third" },
            trivia.Select(t => t.Value.Trim()).ToArray());
    }

    [Fact]
    public void LineComment_NextTokenIndexPointsAtFollowingToken()
    {
        var result = Lexer.Tokenize("// note\n42");
        var entry = Assert.Single(result.Trivia);
        // The comment precedes the collapsed Newline token.
        Assert.Equal(TokenKind.Newline, result.Tokens[entry.NextTokenIndex].Kind);
    }

    [Fact]
    public void TrailingComment_NextTokenIndexFollowsPrecedingToken()
    {
        var result = Lexer.Tokenize("42 // trailing");
        var entry = Assert.Single(result.Trivia);
        // The token before a trailing comment is the value it trails.
        Assert.Equal("42", result.Tokens[entry.NextTokenIndex - 1].Value);
    }

    [Fact]
    public void UnterminatedBlockComment_CapturedToEofWithoutLexingTail()
    {
        var result = Lexer.Tokenize("/* unterminated");
        var entry = Assert.Single(result.Trivia);
        Assert.Equal(TriviaKind.BlockComment, entry.Kind);
        Assert.Equal(" unterminated", entry.Value);
        // The trailing character must not leak back into the token stream.
        Assert.Equal(TokenKind.Eof, Assert.Single(result.Tokens).Kind);
    }

    [Fact]
    public void UnterminatedBlockComment_ReportsDiagnosticAtCommentStart()
    {
        // A `/*` with no closing `*/` must not silently swallow the rest of the
        // file — it reports an error anchored at the opener (#483).
        var result = Lexer.Tokenize("/* unterminated");
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnterminatedBlockComment, diag.Code);
        Assert.Equal("Unterminated block comment", diag.Message);
        Assert.Equal(1, diag.Location.Line);
        Assert.Equal(1, diag.Location.Column);
        Assert.Equal("block comment opened here is never closed", diag.Label);
        Assert.Equal("close the comment with `*/`", diag.Help);
    }

    [Fact]
    public void UnterminatedBlockComment_MultiLine_AnchorsAtOpenerNotEof()
    {
        // The comment opens partway through line 2; the diagnostic must point at
        // the `/*`, not wherever EOF lands after the swallowed tail (#483).
        var result = Lexer.Tokenize("entity\n  /* note\nmore text");
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnterminatedBlockComment, diag.Code);
        Assert.Equal(2, diag.Location.Line);
        Assert.Equal(3, diag.Location.Column);
    }

    [Fact]
    public void TerminatedBlockComment_NoDiagnostic()
    {
        Assert.Empty(Lexer.Tokenize("/* closed */").Diagnostics);
    }

    [Fact]
    public void LineCommentAtEof_LeavesColumnPastLastCharacter()
    {
        // `// abc` is 6 characters; the Eof token sits at column 7.
        var eof = Lexer.Tokenize("// abc").Tokens[^1];
        Assert.Equal(TokenKind.Eof, eof.Kind);
        Assert.Equal(7, eof.Column);
    }

    [Fact]
    public void BlankLine_RecordedForTwoNewlines()
    {
        var trivia = Lexer.Tokenize("a\n\nb").Trivia;
        var entry = Assert.Single(trivia);
        Assert.Equal(TriviaKind.BlankLine, entry.Kind);
        Assert.Equal("", entry.Value);
    }

    [Fact]
    public void BlankLine_NotRecordedForSingleNewline() =>
        Assert.Empty(Lexer.Tokenize("a\nb").Trivia);

    [Fact]
    public void BlankLine_ThreeNewlinesCollapseToSingleEntry()
    {
        var trivia = Lexer.Tokenize("// comment\n\n\nentity").Trivia;
        Assert.Equal(
            new[] { TriviaKind.LineComment, TriviaKind.BlankLine },
            trivia.Select(t => t.Kind).ToArray());
    }

    [Fact]
    public void SingleNewlineAfterComment_IsNotABlankLine()
    {
        // The newline ending a comment line must not be mistaken for a blank
        // line just because comments leave no token behind.
        var trivia = Lexer.Tokenize("// comment\nentity").Trivia;
        var entry = Assert.Single(trivia);
        Assert.Equal(TriviaKind.LineComment, entry.Kind);
    }

    [Fact]
    public void BlankLine_NextTokenIndexPointsAtFollowingToken()
    {
        var result = Lexer.Tokenize("a\n\nb");
        var entry = Assert.Single(result.Trivia);
        Assert.Equal("b", result.Tokens[entry.NextTokenIndex].Value);
    }

    // -----------------------------------------------------------------------
    // Newlines
    // -----------------------------------------------------------------------

    [Fact]
    public void Newline_IsSignificant()
    {
        var tokens = Lex("a\nb");
        Assert.Contains(tokens, t => t.Kind == TokenKind.Newline);
    }

    [Fact]
    public void ConsecutiveNewlines_Collapsed()
    {
        var tokens = Lex("a\n\n\nb");
        var newlines = tokens.Where(t => t.Kind == TokenKind.Newline).ToList();
        Assert.Single(newlines);
    }

    [Fact]
    public void CarriageReturnLineFeed_TreatedAsNewline()
    {
        var tokens = Lex("a\r\nb");
        Assert.Contains(tokens, t => t.Kind == TokenKind.Newline);
    }

    // -----------------------------------------------------------------------
    // Line and column tracking
    // -----------------------------------------------------------------------

    [Fact]
    public void FirstToken_Line1_Col1()
    {
        var token = FirstNonNewline("hello");
        Assert.Equal(1, token.Line);
        Assert.Equal(1, token.Column);
    }

    [Fact]
    public void SecondLine_TracksLineNumber()
    {
        var tokens = Lex("a\nb");
        var b = tokens.First(t => t.Value == "b");
        Assert.Equal(2, b.Line);
        Assert.Equal(1, b.Column);
    }

    [Fact]
    public void Column_TracksWithinLine()
    {
        var tokens = Lex("ab cd");
        var cd = tokens.First(t => t.Value == "cd");
        Assert.Equal(1, cd.Line);
        Assert.Equal(4, cd.Column);
    }

    // -----------------------------------------------------------------------
    // EOF
    // -----------------------------------------------------------------------

    [Fact]
    public void AlwaysEndsWithEof()
    {
        var tokens = Lex("");
        Assert.Equal(TokenKind.Eof, tokens[^1].Kind);
    }

    [Fact]
    public void EmptyInput_OnlyEof()
    {
        var tokens = Lex("");
        Assert.Single(tokens);
        Assert.Equal(TokenKind.Eof, tokens[0].Kind);
    }

    // -----------------------------------------------------------------------
    // Mixed / real-world
    // -----------------------------------------------------------------------

    [Fact]
    public void TypeAlias_Tokenizes()
    {
        var tokens = Lex("type Money: Decimal").Where(t => t.Kind != TokenKind.Eof).ToList();
        Assert.Equal(TokenKind.Type, tokens[0].Kind);
        Assert.Equal(TokenKind.TypeIdentifier, tokens[1].Kind);
        Assert.Equal("Money", tokens[1].Value);
        Assert.Equal(TokenKind.Colon, tokens[2].Kind);
        Assert.Equal(TokenKind.TypeIdentifier, tokens[3].Kind);
        Assert.Equal("Decimal", tokens[3].Value);
    }

    [Fact]
    public void ShapeDeclaration_Tokenizes()
    {
        var tokens = Lex("shape Order : Billable {")
            .Where(t => t.Kind != TokenKind.Eof && t.Kind != TokenKind.Newline).ToList();
        Assert.Equal(TokenKind.Shape, tokens[0].Kind);
        Assert.Equal(TokenKind.TypeIdentifier, tokens[1].Kind);
        Assert.Equal("Order", tokens[1].Value);
        Assert.Equal(TokenKind.Colon, tokens[2].Kind);
        Assert.Equal(TokenKind.TypeIdentifier, tokens[3].Kind);
        Assert.Equal("Billable", tokens[3].Value);
        Assert.Equal(TokenKind.LBrace, tokens[4].Kind);
    }

    [Fact]
    public void FunctionSignature_Tokenizes()
    {
        var tokens = Lex("pure AddItem(order: Order, item: LineItem): Order")
            .Where(t => t.Kind != TokenKind.Eof && t.Kind != TokenKind.Newline).ToList();
        Assert.Equal(TokenKind.Pure, tokens[0].Kind);
        Assert.Equal(TokenKind.TypeIdentifier, tokens[1].Kind);
        Assert.Equal("AddItem", tokens[1].Value);
        Assert.Equal(TokenKind.LParen, tokens[2].Kind);
        Assert.Equal(TokenKind.Identifier, tokens[3].Kind);
        Assert.Equal("order", tokens[3].Value);
    }

    [Fact]
    public void ArrowInTransition_Tokenizes()
    {
        var tokens = Lex("Draft => Confirmed")
            .Where(t => t.Kind != TokenKind.Eof && t.Kind != TokenKind.Newline).ToList();
        Assert.Equal(TokenKind.TypeIdentifier, tokens[0].Kind);
        Assert.Equal("Draft", tokens[0].Value);
        Assert.Equal(TokenKind.Arrow, tokens[1].Kind);
        Assert.Equal(TokenKind.TypeIdentifier, tokens[2].Kind);
        Assert.Equal("Confirmed", tokens[2].Value);
    }

    [Fact]
    public void TagAnnotation_Tokenizes()
    {
        var tokens = Lex("@PII Email: Email")
            .Where(t => t.Kind != TokenKind.Eof && t.Kind != TokenKind.Newline).ToList();
        Assert.Equal(TokenKind.At, tokens[0].Kind);
        Assert.Equal(TokenKind.TypeIdentifier, tokens[1].Kind);
        Assert.Equal("PII", tokens[1].Value);
        Assert.Equal(TokenKind.TypeIdentifier, tokens[2].Kind);
        Assert.Equal("Email", tokens[2].Value);
    }

    [Fact]
    public void DecisionTableRow_Tokenizes()
    {
        var tokens = Lex("(\"90210\", _) => 15.00")
            .Where(t => t.Kind != TokenKind.Eof && t.Kind != TokenKind.Newline).ToList();
        Assert.Equal(TokenKind.LParen, tokens[0].Kind);
        Assert.Equal(TokenKind.StringLiteral, tokens[1].Kind);
        Assert.Equal("90210", tokens[1].Value);
        Assert.Equal(TokenKind.Comma, tokens[2].Kind);
        Assert.Equal(TokenKind.Underscore, tokens[3].Kind);
        Assert.Equal(TokenKind.RParen, tokens[4].Kind);
        Assert.Equal(TokenKind.Arrow, tokens[5].Kind);
        Assert.Equal(TokenKind.DecimalLiteral, tokens[6].Kind);
        Assert.Equal("15.00", tokens[6].Value);
    }

    [Fact]
    public void WhitespaceOnly_JustEof()
    {
        var tokens = Lex("   \t  ");
        Assert.Single(tokens);
        Assert.Equal(TokenKind.Eof, tokens[0].Kind);
    }

    [Fact]
    public void CommentsOnly_JustEof()
    {
        var tokens = Lex("// comment\n// another");
        var nonNewline = tokens.Where(t => t.Kind != TokenKind.Newline && t.Kind != TokenKind.Eof).ToList();
        Assert.Empty(nonNewline);
    }

    // -----------------------------------------------------------------------
    // Example file tokenization (smoke tests)
    // -----------------------------------------------------------------------

    [Fact]
    public void SharedTrulic_TokenizesWithoutError()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "examples", "Shared.trulic"));
        var tokens = Lex(source);
        Assert.True(tokens.Count > 10);
        Assert.Equal(TokenKind.Eof, tokens[^1].Kind);
    }

    [Fact]
    public void CoreTrulic_TokenizesWithoutError()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "examples", "Core.trulic"));
        var tokens = Lex(source);
        Assert.True(tokens.Count > 100);
        Assert.Equal(TokenKind.Eof, tokens[^1].Kind);
    }

    [Fact]
    public void GovernanceTrulic_TokenizesWithoutError()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "examples", "Governance.trulic"));
        var tokens = Lex(source);
        Assert.True(tokens.Count > 10);
        Assert.Equal(TokenKind.Eof, tokens[^1].Kind);
    }

    private static string FindRepoRoot()
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null && !Directory.Exists(Path.Combine(dir, "examples")))
            dir = Directory.GetParent(dir)?.FullName;
        return dir ?? throw new InvalidOperationException("Cannot find repo root");
    }

    // -----------------------------------------------------------------------
    // String escape edge cases
    // -----------------------------------------------------------------------

    [Fact]
    public void StringWithCarriageReturnEscape_Decodes()
    {
        var token = FirstNonNewline("\"a\\rb\"");
        Assert.Equal("a\rb", token.Value);
    }

    [Fact]
    public void StringWithNullEscape_Decodes()
    {
        var token = FirstNonNewline("\"a\\0b\"");
        Assert.Equal("a\0b", token.Value);
    }

    [Fact]
    public void StringWithHexEscape_TwoDigits_Decodes()
    {
        var token = FirstNonNewline("\"\\x41\\x42\"");
        Assert.Equal("AB", token.Value);
    }

    [Fact]
    public void StringWithUnicodeEscape_FourDigits_Decodes()
    {
        var token = FirstNonNewline("\"\\u0041\\u00e9\"");
        Assert.Equal("A\u00e9", token.Value);
    }

    [Fact]
    public void StringWithUnknownEscape_ReportsDiagnostic()
    {
        var result = Lexer.Tokenize("\"a\\qb\"");
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.InvalidStringEscape, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        // The diagnostic points at the backslash, not the string start.
        Assert.Equal(3, diag.Location.Column);
    }

    [Fact]
    public void StringWithUnknownEscape_RecoversAndStillProducesToken()
    {
        var result = Lexer.Tokenize("\"a\\qb\"");
        var token = result.Tokens.First(t => t.Kind == TokenKind.StringLiteral);
        Assert.Equal("aqb", token.Value);
    }

    [Theory]
    [InlineData("\"\\x4\"")]   // only one hex digit
    [InlineData("\"\\u12\"")]  // only two hex digits
    [InlineData("\"\\xZZ\"")]  // non-hex digits
    public void StringWithMalformedNumericEscape_ReportsDiagnostic(string input)
    {
        var result = Lexer.Tokenize(input);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.InvalidStringEscape);
    }

    // -----------------------------------------------------------------------
    // Carriage-return line endings
    // -----------------------------------------------------------------------

    [Fact]
    public void LoneCarriageReturn_TreatedAsNewline()
    {
        var tokens = Lex("module\rshape");
        Assert.Equal(TokenKind.Module, tokens[0].Kind);
        Assert.Equal(TokenKind.Newline, tokens[1].Kind);
        Assert.Equal(TokenKind.Shape, tokens[2].Kind);
        Assert.Equal(2, tokens[2].Line);
    }

    [Fact]
    public void BlockComment_WithCrlfAndLoneCr_TracksLines()
    {
        var trivia = Lexer.Tokenize("/* a\r\nb\rc */ module").Trivia;
        var comment = Assert.Single(trivia);
        Assert.Equal(TriviaKind.BlockComment, comment.Kind);

        var tokens = Lex("/* a\r\nb\rc */ module");
        Assert.Equal(TokenKind.Module, tokens[0].Kind);
        Assert.Equal(3, tokens[0].Line);
    }

    // -----------------------------------------------------------------------
    // Rationale body pre-scan edge cases (#172)
    // -----------------------------------------------------------------------

    [Fact]
    public void Rationale_LineCommentBeforeBrace_StillCapturesBody()
    {
        var tokens = Lex("rationale // note\n{ body text }");
        Assert.Equal(TokenKind.Rationale, tokens[0].Kind);
        var text = tokens.Single(t => t.Kind == TokenKind.RationaleText);
        Assert.Contains("body text", text.Value);
    }

    [Fact]
    public void Rationale_BlockCommentBeforeBrace_StillCapturesBody()
    {
        var tokens = Lex("rationale /* note */ { body text }");
        var text = tokens.Single(t => t.Kind == TokenKind.RationaleText);
        Assert.Contains("body text", text.Value);
    }

    [Fact]
    public void Rationale_MultiLineBlockCommentBeforeBrace_StillCapturesBody()
    {
        var tokens = Lex("rationale /* line1\r\nline2\rline3 */ { body }");
        var text = tokens.Single(t => t.Kind == TokenKind.RationaleText);
        Assert.Contains("body", text.Value);
    }

    [Fact]
    public void Rationale_UnterminatedBlockCommentBeforeBrace_FallsBackToNormalLexing()
    {
        // The pre-scan bails out; the body is lexed as ordinary tokens and no
        // RationaleText token is produced.
        var tokens = Lex("rationale /* never closed { body }");
        Assert.Equal(TokenKind.Identifier, tokens[0].Kind);
        Assert.DoesNotContain(tokens, t => t.Kind == TokenKind.RationaleText);
    }

    [Fact]
    public void Rationale_WithoutBrace_FallsBackToNormalLexing()
    {
        var tokens = Lex("rationale shape");
        Assert.Equal(TokenKind.Identifier, tokens[0].Kind);
        Assert.Equal(TokenKind.Shape, tokens[1].Kind);
        Assert.DoesNotContain(tokens, t => t.Kind == TokenKind.RationaleText);
    }

    [Fact]
    public void Rationale_UnbalancedBraces_FallsBackToNormalLexing()
    {
        var tokens = Lex("rationale { never closed");
        Assert.Equal(TokenKind.Identifier, tokens[0].Kind);
        Assert.DoesNotContain(tokens, t => t.Kind == TokenKind.RationaleText);
    }

    [Fact]
    public void Rationale_AfterDeclarationInWhereClause_DoesNotCaptureProse()
    {
        var tokens = Lex("module M\npure F(rationale: Boolean): Boolean\n{\n  return rationale\n\n  verify \"v\" forall (rationale) where rationale { (rationale) == true }\n}");
        Assert.DoesNotContain(tokens, t => t.Kind == TokenKind.RationaleText);
        Assert.DoesNotContain(tokens, t => t.Kind == TokenKind.Rationale);
    }

    [Fact]
    public void Rationale_NestedBraces_CapturedVerbatim()
    {
        var tokens = Lex("rationale { outer { inner } tail }");
        var text = tokens.Single(t => t.Kind == TokenKind.RationaleText);
        Assert.Equal(" outer { inner } tail ", text.Value);
    }

    [Fact]
    public void Rationale_QuotedBraceInBody_StaysBalanced()
    {
        // A `{` or `}` inside a quoted string is prose, not structure, so brace
        // counting must skip it — otherwise the body looks unbalanced, the
        // pre-scan bails, and the parser later reports an internal token name
        // where the real cause is the quoted brace (#512).
        var tokens = Lex("rationale { note about \"{\" characters }");
        var text = tokens.Single(t => t.Kind == TokenKind.RationaleText);
        Assert.Equal(" note about \"{\" characters ", text.Value);
    }

    [Fact]
    public void Rationale_QuotedClosingBraceInBody_StaysBalanced()
    {
        // The closing-brace variant: a lone `}` inside quotes must not close the
        // block early (#512).
        var tokens = Lex("rationale { note about \"}\" characters }");
        var text = tokens.Single(t => t.Kind == TokenKind.RationaleText);
        Assert.Equal(" note about \"}\" characters ", text.Value);
    }

    [Fact]
    public void Rationale_EscapedQuoteInBody_DoesNotEndStringEarly()
    {
        // An escaped quote stays inside the string, so a following `}` in prose
        // remains quoted text and the block still closes on the final `}` (#512).
        var tokens = Lex("rationale { says \"a \\\" and a }\" here }");
        var text = tokens.Single(t => t.Kind == TokenKind.RationaleText);
        Assert.Equal(" says \"a \\\" and a }\" here ", text.Value);
    }

    /// <summary>
    /// The language has no <c>%</c>. <c>CommonEmitter.MapOperator</c> carries a
    /// row for one, and that row is not evidence the language does.
    /// <para>
    /// <c>TemporalArithmeticAnalyzer</c> keeps <c>%</c> in its operator set on
    /// purpose, for the day the lexer gains the token. This test is what says
    /// that day has not come, so the claim is re-measured rather than restated.
    /// </para>
    /// </summary>
    [Fact]
    public void PercentSign_DoesNotLex()
    {
        var result = Lexer.Tokenize("a % b");

        Assert.NotEmpty(result.Diagnostics);
        Assert.Contains("Unexpected character", result.Diagnostics[0].Message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Tokens, t => t.Value == "%");
    }

    [Fact]
    public void Rationale_BodyWithCrlfAndLoneCr_TracksLines()
    {
        var tokens = Lex("rationale {\r\nline one\rline two\r\n}\nmodule");
        var text = tokens.Single(t => t.Kind == TokenKind.RationaleText);
        Assert.Contains("line one", text.Value);
        Assert.Contains("line two", text.Value);
        // The module keyword after the rationale lands on the correct line.
        var moduleToken = tokens.Single(t => t.Kind == TokenKind.Module);
        Assert.Equal(5, moduleToken.Line);
    }
}
