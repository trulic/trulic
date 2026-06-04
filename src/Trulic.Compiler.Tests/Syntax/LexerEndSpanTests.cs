using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// End-position accuracy for the lexer (#335). Every token carries a 1-based,
/// end-exclusive end position — one column past its last character — which the
/// parser threads into AST end-spans. These tests pin the end down for each
/// token shape, including the multi-line rationale body.
/// </summary>
public class LexerEndSpanTests
{
    private static IReadOnlyList<Token> Lex(string source) => Lexer.Tokenize(source).Tokens;

    private static Token First(string source, TokenKind kind) =>
        Lex(source).First(t => t.Kind == kind);

    [Theory]
    [InlineData("module", TokenKind.Module, 7)]   // 6 chars, start col 1 -> end col 7
    [InlineData("Order", TokenKind.TypeIdentifier, 6)]
    [InlineData("total", TokenKind.Identifier, 6)]
    [InlineData("42", TokenKind.IntegerLiteral, 3)]
    [InlineData("3.14", TokenKind.DecimalLiteral, 5)]
    [InlineData("0xFF", TokenKind.HexLiteral, 5)]
    public void SingleLineToken_EndIsOnePastLastChar(string source, TokenKind kind, int expectedEndCol)
    {
        var token = First(source, kind);
        Assert.Equal(1, token.Line);
        Assert.Equal(1, token.Column);
        Assert.Equal(1, token.EndLine);
        Assert.Equal(expectedEndCol, token.EndColumn);
    }

    [Fact]
    public void StringLiteral_EndSpansQuotes_NotUnescapedValue()
    {
        // Escapes shrink Value (\n -> one char) but the end must reflect the
        // source span, including both quotes: "a\nb" is 6 source columns.
        var token = First("\"a\\nb\"", TokenKind.StringLiteral);
        Assert.Equal(1, token.Column);
        Assert.Equal(7, token.EndColumn); // start 1, six source chars -> end 7
    }

    [Theory]
    [InlineData("==", TokenKind.EqualEqual, 3)]
    [InlineData("=>", TokenKind.Arrow, 3)]
    [InlineData(">=", TokenKind.GreaterEqual, 3)]
    public void TwoCharOperator_EndIsTwoPastStart(string source, TokenKind kind, int expectedEndCol)
    {
        var token = First(source, kind);
        Assert.Equal(1, token.Column);
        Assert.Equal(expectedEndCol, token.EndColumn);
    }

    [Theory]
    [InlineData("+", TokenKind.Plus)]
    [InlineData("(", TokenKind.LParen)]
    [InlineData(":", TokenKind.Colon)]
    public void SingleCharToken_EndIsOnePastStart(string source, TokenKind kind)
    {
        var token = First(source, kind);
        Assert.Equal(1, token.Column);
        Assert.Equal(2, token.EndColumn);
    }

    [Fact]
    public void DocComment_EndCoversText()
    {
        // "/// hi" — after the `/// ` prefix the text "hi" starts at column 5 and
        // the comment ends one past the last char (column 7).
        var token = First("/// hi", TokenKind.DocComment);
        Assert.Equal("hi", token.Value);
        Assert.Equal(1, token.EndLine);
        Assert.Equal(7, token.EndColumn);
    }

    [Fact]
    public void Identifier_OnLaterLine_EndStaysOnThatLine()
    {
        var token = First("module M\nfoo", TokenKind.Identifier);
        Assert.Equal(2, token.Line);
        Assert.Equal(1, token.Column);
        Assert.Equal(2, token.EndLine);
        Assert.Equal(4, token.EndColumn); // "foo" -> end col 4
    }

    [Fact]
    public void RationaleBody_SpansMultipleLines()
    {
        // The rationale body is the one token that may end on a later line than
        // it starts: capture the raw multi-line text verbatim.
        var source = "rationale {\nline one\nline two\n}";
        var body = First(source, TokenKind.RationaleText);
        Assert.Equal(1, body.Line);          // body starts right after `{`
        Assert.Equal(12, body.Column);
        Assert.Equal(4, body.EndLine);       // ends at the closing `}` on line 4
        Assert.Equal(1, body.EndColumn);
        Assert.True(body.EndLine > body.Line, "rationale body should span lines");
    }

    [Fact]
    public void Eof_IsZeroWidth()
    {
        var eof = First("module M", TokenKind.Eof);
        Assert.Equal(eof.Line, eof.EndLine);
        Assert.Equal(eof.Column, eof.EndColumn);
    }
}
