using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Parsing;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Locks the parser's token-description vocabulary — the human-readable strings
/// <see cref="Parser.Describe"/> and <see cref="Parser.DescribeActual"/> produce
/// for "expected X, found Y" diagnostics. These feed user-facing parse errors, so
/// the mapping is asserted in full (every explicit arm, the fallback, and that no
/// <see cref="TokenKind"/> yields an empty description) rather than only the arms
/// that happen to be hit by current error-path tests.
/// </summary>
public class ParserTokenDescriptionTests
{
    [Theory]
    [InlineData(TokenKind.Semicolon, "`;`")]
    [InlineData(TokenKind.Colon, "`:`")]
    [InlineData(TokenKind.Comma, "`,`")]
    [InlineData(TokenKind.Dot, "`.`")]
    [InlineData(TokenKind.LBrace, "`{`")]
    [InlineData(TokenKind.RBrace, "`}`")]
    [InlineData(TokenKind.LParen, "`(`")]
    [InlineData(TokenKind.RParen, "`)`")]
    [InlineData(TokenKind.LBracket, "`[`")]
    [InlineData(TokenKind.RBracket, "`]`")]
    [InlineData(TokenKind.Arrow, "`=>`")]
    [InlineData(TokenKind.Equals, "`=`")]
    [InlineData(TokenKind.EqualEqual, "`==`")]
    [InlineData(TokenKind.LessThan, "`<`")]
    [InlineData(TokenKind.GreaterThan, "`>`")]
    [InlineData(TokenKind.At, "`@`")]
    [InlineData(TokenKind.Identifier, "an identifier")]
    [InlineData(TokenKind.TypeIdentifier, "a name")]
    [InlineData(TokenKind.StringLiteral, "a string")]
    [InlineData(TokenKind.IntegerLiteral, "an integer")]
    [InlineData(TokenKind.DecimalLiteral, "a decimal number")]
    [InlineData(TokenKind.Newline, "a line break")]
    [InlineData(TokenKind.Eof, "end of file")]
    [InlineData(TokenKind.DocComment, "a doc comment")]
    [InlineData(TokenKind.ImplKeyword, "`impl`")]
    public void Describe_ExplicitArms_MapToTheirVocabulary(TokenKind kind, string expected)
        => Assert.Equal(expected, Parser.Describe(kind));

    [Theory]
    [InlineData(TokenKind.Module, "`module`")]
    [InlineData(TokenKind.Transitions, "`transitions`")]
    [InlineData(TokenKind.Plus, "`plus`")]
    [InlineData(TokenKind.Underscore, "`underscore`")]
    [InlineData(TokenKind.HalfEven, "`halfeven`")]
    public void Describe_UnlistedKinds_FallBackToLowercasedName(TokenKind kind, string expected)
        => Assert.Equal(expected, Parser.Describe(kind));

    [Fact]
    public void Describe_EveryTokenKind_HasNonEmptyDescription()
    {
        foreach (TokenKind kind in Enum.GetValues<TokenKind>())
        {
            Assert.False(string.IsNullOrWhiteSpace(Parser.Describe(kind)), $"empty description for {kind}");
        }
    }

    [Theory]
    [InlineData(TokenKind.Eof, "", "end of file")]
    [InlineData(TokenKind.Newline, "", "end of line")]
    [InlineData(TokenKind.DocComment, "", "a doc comment")]
    [InlineData(TokenKind.StringLiteral, "hi", "string \"hi\"")]
    [InlineData(TokenKind.Identifier, "total", "`total`")]
    [InlineData(TokenKind.IntegerLiteral, "42", "`42`")]
    public void DescribeActual_RendersTheOffendingToken(TokenKind kind, string value, string expected)
    {
        var token = new Token(kind, value, 1, 1, 1, 1 + value.Length);
        Assert.Equal(expected, Parser.DescribeActual(token));
    }

    [Fact]
    public void DescribeActual_EveryTokenKind_HasNonEmptyDescription()
    {
        foreach (TokenKind kind in Enum.GetValues<TokenKind>())
        {
            var token = new Token(kind, kind.ToString(), 1, 1, 1, 1);
            Assert.False(string.IsNullOrWhiteSpace(Parser.DescribeActual(token)), $"empty actual-description for {kind}");
        }
    }
}
