using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

public class TokenTests
{
    [Fact]
    public void Token_RecordEquality()
    {
        var a = new Token(TokenKind.Module, "module", 1, 1, 1, 7);
        var b = new Token(TokenKind.Module, "module", 1, 1, 1, 7);
        Assert.Equal(a, b);
    }

    [Fact]
    public void Token_DifferentKind_NotEqual()
    {
        var a = new Token(TokenKind.Module, "module", 1, 1, 1, 7);
        var b = new Token(TokenKind.Import, "import", 1, 1, 1, 7);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Token_DifferentLocation_NotEqual()
    {
        var a = new Token(TokenKind.Module, "module", 1, 1, 1, 7);
        var b = new Token(TokenKind.Module, "module", 2, 5, 2, 11);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Token_DifferentEnd_NotEqual()
    {
        var a = new Token(TokenKind.Module, "module", 1, 1, 1, 7);
        var b = new Token(TokenKind.Module, "module", 1, 1, 1, 8);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Keywords_ContainsAllLowercaseKeywords()
    {
        var lowercaseKeywords = new[]
        {
            "module", "import", "as", "type", "shape", "entity", "union", "trait", "error",
            "pure", "contextual", "verify", "example", "tag", "projection",
            "transitions", "check", "rejects", "return", "reject", "emit", "emits",
            "match", "if", "else", "let", "table", "with", "using", "because",
            "rationale", "foreach", "in", "when", "init", "private",
            "handles", "on", "propagates", "blocks", "is", "not", "tagged",
            "fulfills", "rounded", "to", "by", "and", "or", "forall", "exists",
            "forbidden"
        };

        foreach (var kw in lowercaseKeywords)
        {
            Assert.True(Token.Keywords.ContainsKey(kw), $"Missing keyword: {kw}");
        }
    }

    [Fact]
    public void Keywords_ContainsPascalCaseKeywords()
    {
        // Type and value constructors are PascalCase only.
        var pascalKeywords = new[] { "Some", "None", "Option", "Result", "List", "Map" };
        foreach (var kw in pascalKeywords)
        {
            Assert.True(Token.Keywords.ContainsKey(kw), $"Missing PascalCase keyword: {kw}");
        }
    }

    [Fact]
    public void Keywords_HaveOneCanonicalCasing()
    {
        // Each keyword has exactly one spelling: the off-casing of a PascalCase
        // constructor (or of a lowercase boolean) is an ordinary identifier, not
        // a reserved word.
        var offCasings = new[] { "some", "none", "option", "result", "list", "map", "True", "False" };
        foreach (var kw in offCasings)
        {
            Assert.False(Token.Keywords.ContainsKey(kw), $"Off-casing must not be a keyword: {kw}");
        }
    }

    [Fact]
    public void Keywords_ContainsRoundingModes()
    {
        var modes = new[] { "Ceiling", "Floor", "HalfUp", "HalfDown", "HalfEven", "Truncate", "Away" };
        foreach (var mode in modes)
        {
            Assert.True(Token.Keywords.ContainsKey(mode), $"Missing rounding mode: {mode}");
        }
    }

    [Fact]
    public void Keywords_NonKeyword_NotFound() =>
        Assert.False(Token.Keywords.ContainsKey("myVariable"));

    [Theory]
    [InlineData("true", TokenKind.True)]
    [InlineData("false", TokenKind.False)]
    public void Keywords_BooleansAreLowercase(string kw, TokenKind expected) =>
        Assert.Equal(expected, Token.Keywords[kw]);
}
