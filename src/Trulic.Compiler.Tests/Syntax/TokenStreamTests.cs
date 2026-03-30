using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Parsers;

namespace Trulic.Compiler.Tests.Syntax;

public class TokenStreamTests
{
    [Fact]
    public void Parse_ValidTokens_ReturnsResult()
    {
        var source = "module Test.M";
        var tokens = Lexer.Tokenize(source);
        var module = TrulicParser.Parse(source);

        Assert.Equal("Test.M", module.Name);
    }

    [Fact]
    public void Parse_EmptySource_ThrowsParseException()
    {
        Assert.Throws<ParseException>(() => TrulicParser.Parse(""));
    }

    [Fact]
    public void TryParse_ValidSource_ReturnsSuccess()
    {
        var (module, errors) = TrulicParser.TryParse("module Test.M");

        Assert.NotNull(module);
        Assert.Empty(errors);
    }

    [Fact]
    public void TryParse_InvalidSource_ReturnsErrors()
    {
        var (module, errors) = TrulicParser.TryParse("invalid garbage !@#");

        Assert.Null(module);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void ParseException_StoresLineAndColumn()
    {
        var ex = new ParseException("test error", line: 5, column: 10);

        Assert.Equal(5, ex.Line);
        Assert.Equal(10, ex.Column);
        Assert.Equal("test error", ex.Message);
    }

    [Fact]
    public void ParseException_DefaultLineColumn()
    {
        var ex = new ParseException("test error");

        Assert.Equal(0, ex.Line);
        Assert.Equal(0, ex.Column);
    }

    [Fact]
    public void TryParse_LexSuccessParseFailure_ReturnsDiagnostic()
    {
        // "module" alone lexes fine but fails to parse (missing module name)
        var (module, diagnostics) = TrulicParser.TryParse("module");

        Assert.Null(module);
        Assert.NotEmpty(diagnostics);
        Assert.Contains(diagnostics, d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.UnexpectedToken);
    }
}
