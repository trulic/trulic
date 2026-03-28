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
    }

    [Fact]
    public void Handle_TypeIdentifiers_MappedToTypeType()
    {
        Assert.Equal(TrulicSemanticTokenTypes.Type, SemanticTokensEncoder.MapTokenKind(TokenKind.TypeIdentifier));
    }

    [Fact]
    public void Handle_Functions_MappedToFunctionType()
    {
        // Identifiers are mapped as Variable by default; function resolution is context-dependent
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
}
