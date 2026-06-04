using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests;

/// <summary>
/// Tests <see cref="TrulicRefactorCommandHandler.WholeDocumentRange"/> — the range a
/// whole-document edit (e.g. the "Convert to precondition check" apply path)
/// spans. The end Position must land on the real last character regardless of
/// line endings; a stray '\r' would push it out of bounds and fail the edit.
/// </summary>
public class WholeDocumentRangeTests
{
    [Fact]
    public void Lf_EndsAtLastLineLength()
    {
        var range = TrulicRefactorCommandHandler.WholeDocumentRange("alpha\nbeta\ngamma");
        AssertRange(range, endLine: 2, endChar: 5); // "gamma"
    }

    [Fact]
    public void Crlf_DoesNotCountTrailingCarriageReturn()
    {
        // Splitting on '\n' alone would leave "beta\r" with length 5, not 4.
        var range = TrulicRefactorCommandHandler.WholeDocumentRange("alpha\r\nbeta");
        AssertRange(range, endLine: 1, endChar: 4); // "beta"
    }

    [Fact]
    public void Crlf_WithTrailingNewline_EndsOnEmptyLine()
    {
        var range = TrulicRefactorCommandHandler.WholeDocumentRange("alpha\r\nbeta\r\n");
        AssertRange(range, endLine: 2, endChar: 0);
    }

    [Fact]
    public void LoneCr_IsTreatedAsLineBreak()
    {
        var range = TrulicRefactorCommandHandler.WholeDocumentRange("alpha\rbeta");
        AssertRange(range, endLine: 1, endChar: 4); // "beta"
    }

    private static void AssertRange(LspRange range, int endLine, int endChar)
    {
        Assert.Equal(0, range.Start.Line);
        Assert.Equal(0, range.Start.Character);
        Assert.Equal(endLine, range.End.Line);
        Assert.Equal(endChar, range.End.Character);
    }
}
