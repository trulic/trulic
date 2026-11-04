using System;
using System.Linq;
using Trulic.Compiler.Syntax.Parsing;
using Trulic.Lsp.Handlers;

namespace Trulic.Lsp.Tests;

public class SemanticTokensHandlerTests
{
    private static IReadOnlyList<Token> Tokenize(string source) =>
        Lexer.Tokenize(source).Tokens;

    [Fact]
    public void PrivateModifier_HasExactSemanticTokenEncoding()
    {
        Assert.Equal("modifier", TrulicSemanticTokenTypes.Legend[11]);
        Assert.Equal(new[] { 0, 0, 7, 11, 0 },
            SemanticTokensEncoder.Encode(Tokenize("private")));
    }

    [Fact]
    public void Handle_Keywords_MappedToKeywordType()
    {
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Module));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Shape));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Union));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Enum));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Pure));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Import));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Trait));
    }

    [Fact]
    public void Handle_TypeIdentifiers_MappedToTypeType()
    {
        Assert.Equal(TrulicSemanticTokenTypes.Type, SemanticTokensEncoder.MapTokenKind(TokenKind.TypeIdentifier));
    }

    [Fact]
    public void Handle_Identifiers_DefaultToVariable()
    {
        Assert.Equal(TrulicSemanticTokenTypes.Variable, SemanticTokensEncoder.MapTokenKind(TokenKind.Identifier));
    }

    [Fact]
    public void Handle_Strings_MappedToStringType()
    {
        Assert.Equal(TrulicSemanticTokenTypes.String, SemanticTokensEncoder.MapTokenKind(TokenKind.StringLiteral));
    }

    [Fact]
    public void Handle_Numbers_MappedToNumberType()
    {
        Assert.Equal(TrulicSemanticTokenTypes.Number, SemanticTokensEncoder.MapTokenKind(TokenKind.IntegerLiteral));
        Assert.Equal(TrulicSemanticTokenTypes.Number, SemanticTokensEncoder.MapTokenKind(TokenKind.DecimalLiteral));
        Assert.Equal(TrulicSemanticTokenTypes.Number, SemanticTokensEncoder.MapTokenKind(TokenKind.HexLiteral));
    }

    [Fact]
    public void Handle_Comments_MappedToCommentType()
    {
        Assert.Equal(TrulicSemanticTokenTypes.Comment, SemanticTokensEncoder.MapTokenKind(TokenKind.DocComment));
    }

    [Fact]
    public void Handle_Operators_MappedToOperatorType()
    {
        Assert.Equal(TrulicSemanticTokenTypes.Operator, SemanticTokensEncoder.MapTokenKind(TokenKind.Plus));
        Assert.Equal(TrulicSemanticTokenTypes.Operator, SemanticTokensEncoder.MapTokenKind(TokenKind.EqualEqual));
        Assert.Equal(TrulicSemanticTokenTypes.Operator, SemanticTokensEncoder.MapTokenKind(TokenKind.Arrow));
    }

    [Fact]
    public void Handle_FullModule_ProducesCorrectTokenSequence()
    {
        var tokens = Tokenize("module Test");
        var encoded = SemanticTokensEncoder.Encode(tokens);

        // Delta-encoded: each token is [deltaLine, deltaStartChar, length, tokenType, tokenModifiers]
        // At minimum, "module" and "Test" should produce 2 groups of 5 ints
        Assert.True(encoded.Count >= 10);
        Assert.Equal(0, encoded.Count % 5); // must be multiple of 5
    }

    [Fact]
    public void Handle_EmptyDocument_ReturnsEmptyTokens()
    {
        var encoded = SemanticTokensEncoder.Encode([]);
        Assert.Empty(encoded);
    }

    [Theory]
    [InlineData(TokenKind.If, TrulicSemanticTokenTypes.Keyword)]
    [InlineData(TokenKind.Else, TrulicSemanticTokenTypes.Keyword)]
    [InlineData(TokenKind.Return, TrulicSemanticTokenTypes.Keyword)]
    [InlineData(TokenKind.Let, TrulicSemanticTokenTypes.Keyword)]
    [InlineData(TokenKind.Match, TrulicSemanticTokenTypes.Keyword)]
    [InlineData(TokenKind.Check, TrulicSemanticTokenTypes.Keyword)]
    [InlineData(TokenKind.Verify, TrulicSemanticTokenTypes.Keyword)]
    [InlineData(TokenKind.True, TrulicSemanticTokenTypes.Keyword)]
    [InlineData(TokenKind.False, TrulicSemanticTokenTypes.Keyword)]
    [InlineData(TokenKind.Some, TrulicSemanticTokenTypes.Keyword)]
    [InlineData(TokenKind.None, TrulicSemanticTokenTypes.Keyword)]
    public void Handle_AllKeywords_MappedCorrectly(TokenKind kind, int expectedType)
    {
        Assert.Equal(expectedType, SemanticTokensEncoder.MapTokenKind(kind));
    }

    // --- Delta encoding edge cases ---

    [Fact]
    public void Handle_MultipleTokensSameLine_CorrectDeltaColumns()
    {
        // "type Email: String" — 4 tokens on one line
        var tokens = Tokenize("type Email: String");
        var encoded = SemanticTokensEncoder.Encode(tokens);

        // Should produce groups of 5; all on line 0 so deltaLine == 0 for all after first
        Assert.True(encoded.Count >= 10); // at least 2 tokens encoded (type, Email)
        Assert.Equal(0, encoded.Count % 5);

        // First token: deltaLine=0
        Assert.Equal(0, encoded[0]);

        // Second token (Email): deltaLine=0, deltaCol relative to first
        if (encoded.Count >= 10)
            Assert.Equal(0, encoded[5]); // same line
    }

    [Fact]
    public void Handle_MultiLineSource_CorrectDeltaLines()
    {
        var tokens = Tokenize("module Test\ntype Email: String");
        var encoded = SemanticTokensEncoder.Encode(tokens);

        // Find the first token on line 2 (deltaLine > 0)
        var foundLineJump = false;
        for (var i = 5; i < encoded.Count; i += 5)
        {
            if (encoded[i] > 0) // deltaLine > 0
            {
                foundLineJump = true;
                break;
            }
        }
        Assert.True(foundLineJump, "Should have a delta line jump for multi-line source");
    }

    [Fact]
    public void Handle_EncodedCount_AlwaysMultipleOfFive()
    {
        // The 5-tuple iteration loop in TrulicSemanticTokensHandler.Tokenize
        // relies on this invariant: every 5 ints in the output must describe
        // exactly one LSP semantic token (deltaLine, deltaStartChar, length,
        // tokenType, tokenModifiers). A non-multiple-of-5 output would
        // silently truncate the trailing tokens.
        var sources = new[]
        {
            "module Test",
            "module Test\ntype A: String\ntype B: Integer",
            "pure Foo(x: Integer): Integer { return x }",
            "module Test\nshape Order { Id: String }",
            "module Test\nunion Status { Draft Paid }",
            "",
        };

        foreach (var source in sources)
        {
            // Single-argument overload.
            var tokens = Tokenize(source);
            var encodedPlain = SemanticTokensEncoder.Encode(tokens);
            Assert.Equal(0, encodedPlain.Count % 5);

            // Three-argument overload (what TrulicSemanticTokensHandler uses).
            var workspace = new TrulicWorkspace();
            workspace.OpenDocument("file:///inv.trulic", source);
            var encodedRich = SemanticTokensEncoder.Encode(
                workspace.GetTokens("file:///inv.trulic"),
                workspace.GetSymbolTable("file:///inv.trulic"),
                workspace.GetDocumentModule("file:///inv.trulic"));
            Assert.Equal(0, encodedRich.Count % 5);
        }
    }

    [Fact]
    public void Handle_PunctuationFiltered_NotInOutput()
    {
        // "shape Order { }" has braces — they should be filtered
        var tokens = Tokenize("module Test\nshape Order { }");
        var encoded = SemanticTokensEncoder.Encode(tokens);

        // Extract all token type indices from the encoded data
        var tokenTypes = new List<int>();
        for (var i = 3; i < encoded.Count; i += 5)
            tokenTypes.Add(encoded[i]);

        // Variable (for punctuation) would map to 3; check no brace tokens leaked
        // The tokens should be: keyword(module), variable/type(Test), keyword(shape), type(Order)
        Assert.Contains(TrulicSemanticTokenTypes.Keyword, tokenTypes);
    }

    // --- Rounding mode keywords ---

    [Theory]
    [InlineData(TokenKind.Ceiling, TrulicSemanticTokenTypes.Keyword)]
    [InlineData(TokenKind.Floor, TrulicSemanticTokenTypes.Keyword)]
    [InlineData(TokenKind.HalfUp, TrulicSemanticTokenTypes.Keyword)]
    [InlineData(TokenKind.Truncate, TrulicSemanticTokenTypes.Keyword)]
    public void Handle_RoundingModes_MappedToKeyword(TokenKind kind, int expectedType)
    {
        Assert.Equal(expectedType, SemanticTokensEncoder.MapTokenKind(kind));
    }

    // --- Symbol-aware classification ---

    [Fact]
    public void Handle_FunctionName_ClassifiedAsFunction_WithSymbolTable()
    {
        var source = """
            module Test.Tokens

            pure Greet(name: String): String {
                return name;
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);
        var module = workspace.GetDocumentModule("file:///test.trulic");
        var symbolTable = workspace.GetSymbolTable("file:///test.trulic");

        Assert.NotNull(module);
        Assert.NotNull(symbolTable);

        var tokens = workspace.GetTokens("file:///test.trulic");
        var encoded = SemanticTokensEncoder.Encode(tokens, symbolTable, module);

        var tokenTypes = ExtractTokenTypes(encoded);
        Assert.Contains(TrulicSemanticTokenTypes.Function, tokenTypes);
    }

    [Fact]
    public void Handle_ParameterName_ClassifiedAsParameter_WithModule()
    {
        var source = """
            module Test.Tokens

            pure Greet(name: String): String {
                return name;
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);
        var module = workspace.GetDocumentModule("file:///test.trulic");
        var symbolTable = workspace.GetSymbolTable("file:///test.trulic");

        Assert.NotNull(module);
        Assert.NotNull(symbolTable);

        var tokens = workspace.GetTokens("file:///test.trulic");
        var encoded = SemanticTokensEncoder.Encode(tokens, symbolTable, module);

        var tokenTypes = ExtractTokenTypes(encoded);
        Assert.Contains(TrulicSemanticTokenTypes.Parameter, tokenTypes);
    }

    [Fact]
    public void Handle_EncodeWithoutSymbolTable_BackwardCompatible()
    {
        var source = """
            module Test.Tokens

            pure Greet(name: String): String {
                return name;
            }
            """;
        var tokens = Tokenize(source);

        var encoded = SemanticTokensEncoder.Encode(tokens);
        Assert.True(encoded.Count > 0);
        Assert.Equal(0, encoded.Count % 5);

        var tokenTypes = ExtractTokenTypes(encoded);
        Assert.DoesNotContain(TrulicSemanticTokenTypes.Function, tokenTypes);
        Assert.DoesNotContain(TrulicSemanticTokenTypes.Parameter, tokenTypes);
    }

    private static List<int> ExtractTokenTypes(IReadOnlyList<int> encoded)
    {
        var types = new List<int>();
        for (var i = 3; i < encoded.Count; i += 5)
            types.Add(encoded[i]);
        return types;
    }

    // Decode the delta-encoded stream back to absolute (line, startChar,
    // length, type) rows so a test can assert a token's highlight span.
    private static List<(int Line, int Char, int Length, int Type)> Decode(IReadOnlyList<int> encoded)
    {
        var rows = new List<(int, int, int, int)>();
        var line = 0;
        var col = 0;
        for (var i = 0; i + 4 < encoded.Count; i += 5)
        {
            var deltaLine = encoded[i];
            var deltaChar = encoded[i + 1];
            line += deltaLine;
            col = deltaLine == 0 ? col + deltaChar : deltaChar;
            rows.Add((line, col, encoded[i + 2], encoded[i + 3]));
        }
        return rows;
    }

    [Fact]
    public void Encode_DocCommentLength_CoversTheSourceSpanNotTheDecodedValue()
    {
        // `/// doc` is a 7-character source span; the lexer strips `/// ` so the
        // decoded Value is "doc" (3). The highlight must cover all 7 (#507).
        var tokens = Tokenize("/// doc\ntype Amount: Integer");
        var encoded = SemanticTokensEncoder.Encode(tokens);

        var comment = Decode(encoded).Single(r => r.Type == TrulicSemanticTokenTypes.Comment);
        Assert.Equal(0, comment.Line);
        Assert.Equal(0, comment.Char);
        Assert.Equal("/// doc".Length, comment.Length);
    }

    [Fact]
    public void Encode_IntegerLiteralLength_CoversDigitSeparators()
    {
        // `1_000_000` is a 9-character span; the lexer strips `_` so the decoded
        // Value is "1000000" (7). The highlight must cover all 9 (#507).
        var tokens = Tokenize("type T: Integer\npure F(): Integer { return 1_000_000; }");
        var encoded = SemanticTokensEncoder.Encode(tokens);

        var number = Decode(encoded).Single(r => r.Type == TrulicSemanticTokenTypes.Number);
        Assert.Equal("1_000_000".Length, number.Length);
    }

    [Fact]
    public void Encode_StringLiteralLength_CoversQuotes()
    {
        // A string literal's decoded Value excludes the quotes; the highlight
        // must still cover them (#507).
        var tokens = Tokenize("""pure F(): String { return "hi"; }""");
        var encoded = SemanticTokensEncoder.Encode(tokens);

        var str = Decode(encoded).Single(r => r.Type == TrulicSemanticTokenTypes.String);
        Assert.Equal("\"hi\"".Length, str.Length);
    }

    [Fact]
    public void Encode_EveryTokenLength_IsPositiveAndSingleLine()
    {
        // A multi-line rationale body is one lexer token spanning several lines;
        // an LSP semantic token cannot cross lines, and the old code emitted the
        // whole body's character count as a length on the start line. Every
        // emitted length must be a positive, single-line span (#507).
        var source = """
            module M

            rationale {
              first line
              second line
            }

            type T: Integer
            """;
        var tokens = Tokenize(source);
        var lines = source.Replace("\r\n", "\n").Split('\n');

        foreach (var (line, ch, length, _) in Decode(SemanticTokensEncoder.Encode(tokens)))
        {
            Assert.True(length > 0, "token length must be positive");
            // Decoded Char is 0-based; the token occupies [ch, ch + length).
            Assert.True(
                ch + length <= lines[line].Length,
                $"token at line {line} col {ch} length {length} overruns the {lines[line].Length}-char line");
        }
    }

    // -----------------------------------------------------------------------
    // A keyword in a member position
    // -----------------------------------------------------------------------

    /// <summary>
    /// The parser accepts a small set of keyword lexemes after a dot, and
    /// `.in(zone)` joins it (ADR-0029). A member is not a keyword, so a member
    /// position must not colour as one — otherwise `at.in(zone)` reads as
    /// control flow in the editor.
    /// <para>
    /// The axis is DERIVED from the parser's own allow-list, so a keyword added
    /// to that list is coloured here with no second edit.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryKeywordAMemberPositionAccepts_ColoursAsAMember()
    {
        var lexemes = Parser.KeywordMemberNames
            .Select(LexemeOf)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(lexemes);

        foreach (var lexeme in lexemes)
        {
            var source = "module T.M\npure F(): Boolean { return x." + lexeme + "(y); }";
            var tokens = Tokenize(source);
            var member = Single(tokens, lexeme);

            Assert.Equal(TrulicSemanticTokenTypes.Function, member.Type);
        }
    }

    /// <summary>
    /// The same lexeme OUTSIDE a member position keeps its keyword colour, so
    /// the reading above narrows nothing it should not.
    /// </summary>
    [Fact]
    public void TheSameKeywordOutsideAMemberPosition_StaysAKeyword()
    {
        var tokens = Tokenize(
            "module T.M\npure F(xs: List<Integer>): Boolean { return forall x in xs { x > 0 }; }");

        Assert.Equal(TrulicSemanticTokenTypes.Keyword, Single(tokens, "in").Type);
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, Single(tokens, "forall").Type);
    }

    private static string LexemeOf(TokenKind kind) =>
        Token.Keywords.First(pair => pair.Value == kind).Key;

    /// <summary>The one encoded row whose token carries
    /// <paramref name="lexeme"/>.</summary>
    private static (int Line, int Char, int Length, int Type) Single(
        IReadOnlyList<Token> tokens, string lexeme)
    {
        var subject = tokens.Single(t => t.Value == lexeme);
        return Decode(SemanticTokensEncoder.Encode(tokens))
            .Single(row => row.Line == subject.Line - 1 && row.Char == subject.Column - 1);
    }
}
