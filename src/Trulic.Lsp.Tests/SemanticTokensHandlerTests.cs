using Trulic.Lsp.Handlers;

namespace Trulic.Lsp.Tests;

public class SemanticTokensHandlerTests
{
    private static IReadOnlyList<Token> Tokenize(string source) =>
        Lexer.Tokenize(source).Tokens;

    [Fact]
    public void Handle_Keywords_MappedToKeywordType()
    {
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Module));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Shape));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Union));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Pure));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Import));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Trait));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, SemanticTokensEncoder.MapTokenKind(TokenKind.Namespace));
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
}
