using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.Diagnostics;

/// <summary>
/// Tests for the rustc-style diagnostic renderer: header, source snippet with
/// caret, optional label and help lines, color, tab expansion, and long-line
/// windowing (#263).
/// </summary>
public class DiagnosticRendererTests
{
    private const string Source = """
        module Test.Pay

        pure Add(a: Integer, b: Integer): Integer
        {
          return a + b
        }
        """;

    // -----------------------------------------------------------------------
    // Header and location
    // -----------------------------------------------------------------------

    [Fact]
    public void Render_Error_HeaderNamesSeverityCodeAndMessage()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken,
            "expected `;` after return statement",
            DiagnosticSeverity.Error,
            new SourceLocation(5, 15));

        var output = DiagnosticRenderer.Render(diag, Source);

        Assert.StartsWith("error[TRULIC1001]: expected `;` after return statement", output);
    }

    [Fact]
    public void Render_Warning_HeaderSaysWarning()
    {
        var diag = new Diagnostic(
            "TRULIC2011", "Transition not exhaustive",
            DiagnosticSeverity.Warning, new SourceLocation(1, 1));

        var output = DiagnosticRenderer.Render(diag, Source);

        Assert.StartsWith("warning[TRULIC2011]: Transition not exhaustive", output);
    }

    [Fact]
    public void Render_Info_HeaderSaysNote()
    {
        var diag = new Diagnostic(
            "TRULIC3001", "informational",
            DiagnosticSeverity.Info, new SourceLocation(1, 1));

        var output = DiagnosticRenderer.Render(diag, Source);

        Assert.StartsWith("note[TRULIC3001]: informational", output);
    }

    [Fact]
    public void Render_WithFilePath_LocationLineIncludesFile()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(5, 15));

        var output = DiagnosticRenderer.Render(diag, Source, "Pay.trulic");

        Assert.Contains("--> Pay.trulic:5:15", output);
    }

    [Fact]
    public void Render_WithoutFilePath_LocationLineHasLineAndColumn()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(5, 15));

        var output = DiagnosticRenderer.Render(diag, Source);

        Assert.Contains("--> 5:15", output);
    }

    // -----------------------------------------------------------------------
    // Snippet and caret
    // -----------------------------------------------------------------------

    [Fact]
    public void Render_Snippet_ShowsOffendingLineWithGutter()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(5, 15));

        var output = DiagnosticRenderer.Render(diag, Source);

        Assert.Contains("5 |   return a + b", output);
    }

    [Fact]
    public void Render_Caret_PointsAtColumn()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(5, 15));

        var output = DiagnosticRenderer.Render(diag, Source);
        var lines = output.Replace("\r\n", "\n").Split('\n');

        // Find the snippet line, the caret is on the following gutter line.
        var snippetIndex = Array.FindIndex(lines, l => l.EndsWith("return a + b", StringComparison.Ordinal));
        Assert.True(snippetIndex >= 0, $"snippet line not found in:\n{output}");
        var caretLine = lines[snippetIndex + 1];

        // Column 15 in "  return a + b" is one past 'b' (the missing `;` position).
        // The caret must sit under that column, offset by the gutter prefix.
        var snippetLine = lines[snippetIndex];
        var gutterWidth = snippetLine.IndexOf('|') + 2; // "N | " prefix
        Assert.Equal('^', caretLine[gutterWidth + 15 - 1]);
    }

    [Fact]
    public void Render_CaretWidth_MatchesLength()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(5, 10))
        {
            Length = 5,
        };

        var output = DiagnosticRenderer.Render(diag, Source);

        Assert.Contains("^^^^^", output);
        Assert.DoesNotContain("^^^^^^", output);
    }

    [Fact]
    public void Render_Label_AppearsAfterCaret()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(5, 15))
        {
            Label = "expected `;` here",
        };

        var output = DiagnosticRenderer.Render(diag, Source);

        Assert.Contains("^ expected `;` here", output);
    }

    [Fact]
    public void Render_Help_AppearsAsTrailingLine()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(5, 15))
        {
            Help = "add a semicolon after the expression",
        };

        var output = DiagnosticRenderer.Render(diag, Source);

        Assert.Contains("help: add a semicolon after the expression", output);
    }

    [Fact]
    public void Render_NoHelp_NoHelpLine()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(5, 15));

        var output = DiagnosticRenderer.Render(diag, Source);

        Assert.DoesNotContain("help:", output);
    }

    // -----------------------------------------------------------------------
    // Gutter alignment
    // -----------------------------------------------------------------------

    [Fact]
    public void Render_MultiDigitLineNumber_GutterStaysAligned()
    {
        var sourceLines = string.Join("\n", Enumerable.Range(1, 120).Select(i => $"line{i}"));
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(105, 1));

        var output = DiagnosticRenderer.Render(diag, sourceLines);
        var lines = output.Replace("\r\n", "\n").Split('\n');

        var snippetLine = lines.Single(l => l.Contains("line105", StringComparison.Ordinal));
        var caretLine = lines[Array.IndexOf(lines, snippetLine) + 1];

        // The '|' of the snippet line and the caret line must be in the same column.
        Assert.Equal(snippetLine.IndexOf('|'), caretLine.IndexOf('|'));
        Assert.StartsWith("105 |", snippetLine);
    }

    // -----------------------------------------------------------------------
    // Tab handling: tabs render as 4 spaces and the caret stays aligned
    // -----------------------------------------------------------------------

    [Fact]
    public void Render_TabsInSource_ExpandedAndCaretAligned()
    {
        var source = "module Test.M\n\treturn x\n";
        // Column 9 = the 'x' (tab counts as 1 column in lexer coordinates).
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(2, 9));

        var output = DiagnosticRenderer.Render(diag, source);
        var lines = output.Replace("\r\n", "\n").Split('\n');

        var snippetIndex = Array.FindIndex(lines, l => l.Contains("return x", StringComparison.Ordinal));
        var snippetLine = lines[snippetIndex];
        var caretLine = lines[snippetIndex + 1];

        // Tab expanded to 4 spaces in the rendered snippet.
        Assert.DoesNotContain("\t", snippetLine);
        // Caret position: gutter + 4 (expanded tab) + "return x".IndexOf('x')
        var xColumn = snippetLine.IndexOf('x');
        Assert.Equal('^', caretLine[xColumn]);
    }

    // -----------------------------------------------------------------------
    // Long lines: window around the caret, pinned to 80 visible columns
    // -----------------------------------------------------------------------

    [Fact]
    public void Render_LongLine_WindowedAroundCaret()
    {
        var longLine = new string('a', 200) + " offending " + new string('b', 200);
        var source = "module Test.M\n" + longLine + "\n";
        var caretCol = 202; // points at 'o' of "offending"
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(2, caretCol));

        var output = DiagnosticRenderer.Render(diag, source);
        var lines = output.Replace("\r\n", "\n").Split('\n');

        var snippetIndex = Array.FindIndex(lines, l => l.Contains("offending", StringComparison.Ordinal));
        Assert.True(snippetIndex >= 0, $"windowed snippet not found in:\n{output}");
        var snippetLine = lines[snippetIndex];
        var caretLine = lines[snippetIndex + 1];

        // The rendered snippet is windowed: at most ~80 columns of source plus markers.
        Assert.True(snippetLine.Length <= 100, $"line too long ({snippetLine.Length}): {snippetLine}");
        Assert.Contains("...", snippetLine);

        // Caret still points at the 'o' of "offending".
        var oColumn = snippetLine.IndexOf("offending", StringComparison.Ordinal);
        Assert.Equal('^', caretLine[oColumn]);
    }

    // -----------------------------------------------------------------------
    // Defensive: out-of-range locations
    // -----------------------------------------------------------------------

    [Fact]
    public void Render_ZeroLocation_RendersHeaderOnly()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "something failed",
            DiagnosticSeverity.Error, new SourceLocation(0, 0));

        var output = DiagnosticRenderer.Render(diag, Source);

        Assert.Contains("error[TRULIC1001]: something failed", output);
        Assert.DoesNotContain("|", output);
    }

    [Fact]
    public void Render_LineBeyondSource_RendersHeaderAndLocationWithoutSnippet()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "unexpected end of file",
            DiagnosticSeverity.Error, new SourceLocation(999, 1));

        var output = DiagnosticRenderer.Render(diag, Source);

        Assert.Contains("error[TRULIC1001]: unexpected end of file", output);
        Assert.Contains("--> 999:1", output);
    }

    [Fact]
    public void Render_ColumnPastEndOfLine_CaretClampsToLineEnd()
    {
        // EOF-style errors point one past the last character.
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(5, 200));

        var output = DiagnosticRenderer.Render(diag, Source);

        // Must not throw and must still show the snippet with a caret.
        Assert.Contains("return a + b", output);
        Assert.Contains("^", output);
    }

    [Fact]
    public void Render_EmptySource_RendersHeaderOnly()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "empty input",
            DiagnosticSeverity.Error, new SourceLocation(1, 1));

        var output = DiagnosticRenderer.Render(diag, "");

        Assert.Contains("error[TRULIC1001]: empty input", output);
    }

    // -----------------------------------------------------------------------
    // Color
    // -----------------------------------------------------------------------

    [Fact]
    public void Render_WithColor_EmitsAnsiEscapes()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(5, 15));

        var output = DiagnosticRenderer.Render(diag, Source, filePath: null, color: true);

        Assert.Contains("\u001b[", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_WithoutColor_NoAnsiEscapes()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(5, 15))
        {
            Label = "here",
            Help = "do something",
        };

        var output = DiagnosticRenderer.Render(diag, Source);

        Assert.DoesNotContain("\u001b[", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_WithColorAndHelp_HelpLineIsColored()
    {
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(5, 15))
        {
            Label = "here",
            Help = "do the fix",
        };

        var output = DiagnosticRenderer.Render(diag, Source, filePath: null, color: true);

        Assert.Contains("help", output, StringComparison.Ordinal);
        Assert.Contains("\u001b[36m", output, StringComparison.Ordinal); // cyan help
        Assert.Contains("\u001b[31m", output, StringComparison.Ordinal); // red caret/header
    }

    [Fact]
    public void Render_LongLine_CaretAtLineStart_WindowAnchoredLeft()
    {
        var longLine = "offending " + new string('b', 300);
        var source = "module Test.M\n" + longLine + "\n";
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(2, 1));

        var output = DiagnosticRenderer.Render(diag, source);
        var lines = output.Replace("\r\n", "\n").Split('\n');

        var snippetIndex = Array.FindIndex(lines, l => l.Contains("offending", StringComparison.Ordinal));
        Assert.True(snippetIndex >= 0);
        var caretLine = lines[snippetIndex + 1];
        var snippetLine = lines[snippetIndex];

        // Caret points at the first character of "offending".
        Assert.Equal('^', caretLine[snippetLine.IndexOf("offending", StringComparison.Ordinal)]);
    }

    [Fact]
    public void Render_LongLine_CaretAtLineEnd_WindowAnchoredRight()
    {
        var longLine = new string('b', 300) + " offending";
        var source = "module Test.M\n" + longLine + "\n";
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(2, longLine.Length + 1));

        var output = DiagnosticRenderer.Render(diag, source);

        // The window reaches the end of the line and renders without throwing.
        Assert.Contains("offending", output, StringComparison.Ordinal);
        Assert.Contains("^", output, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // CRLF sources
    // -----------------------------------------------------------------------

    [Fact]
    public void Render_CrlfSource_SnippetHasNoCarriageReturn()
    {
        var source = "module Test.M\r\n  return a + b\r\n";
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(2, 15));

        var output = DiagnosticRenderer.Render(diag, source);

        Assert.Contains("return a + b", output);
        Assert.DoesNotContain("\r |", output);
    }

    [Fact]
    public void Render_LoneCrSource_SnippetShowsCorrectLine()
    {
        // The lexer treats a lone \r as a newline; line numbers in diagnostics
        // must map to the same lines here.
        var source = "module Test.M\r  return a + b\r";
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(2, 15));

        var output = DiagnosticRenderer.Render(diag, source);

        Assert.Contains("2 |   return a + b", output, StringComparison.Ordinal);
        Assert.DoesNotContain("module Test.M  return", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_LoneCrSource_LastLineWithoutTerminator()
    {
        var source = "module Test.M\r  return a + b";
        var diag = new Diagnostic(
            DiagnosticCodes.UnexpectedToken, "msg",
            DiagnosticSeverity.Error, new SourceLocation(2, 3));

        var output = DiagnosticRenderer.Render(diag, source);

        Assert.Contains("2 |   return a + b", output, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // RenderAll
    // -----------------------------------------------------------------------

    [Fact]
    public void RenderAll_MultipleDiagnostics_AllRendered()
    {
        var diags = new[]
        {
            new Diagnostic(DiagnosticCodes.UnexpectedToken, "first error",
                DiagnosticSeverity.Error, new SourceLocation(3, 1)),
            new Diagnostic(DiagnosticCodes.UnexpectedToken, "second error",
                DiagnosticSeverity.Error, new SourceLocation(5, 3)),
        };

        var output = DiagnosticRenderer.RenderAll(diags, Source);

        Assert.Contains("first error", output);
        Assert.Contains("second error", output);
        // Separated by a blank line.
        Assert.Contains("\n\n", output.Replace("\r\n", "\n"));
    }

    [Fact]
    public void RenderAll_EmptyList_ReturnsEmptyString()
    {
        var output = DiagnosticRenderer.RenderAll(
            Array.Empty<Diagnostic>(), Source);

        Assert.Equal(string.Empty, output);
    }

    // -----------------------------------------------------------------------
    // Diagnostic enrichment fields: defaults keep the old contract
    // -----------------------------------------------------------------------

    [Fact]
    public void Diagnostic_DefaultEnrichmentFields_AreEmpty()
    {
        var diag = new Diagnostic(
            "TRULIC1001", "msg", DiagnosticSeverity.Error, new SourceLocation(1, 1));

        Assert.Equal(1, diag.Length);
        Assert.Null(diag.Label);
        Assert.Null(diag.Help);
        Assert.Empty(diag.Expected);
        Assert.Null(diag.Found);
    }

    [Fact]
    public void Diagnostic_ToString_UnchangedByEnrichment()
    {
        var diag = new Diagnostic(
            "TRULIC1001", "msg", DiagnosticSeverity.Error, new SourceLocation(2, 3))
        {
            Help = "help text",
            Label = "label",
        };

        Assert.Equal("Error TRULIC1001 (2,3): msg", diag.ToString());
    }

    [Fact]
    public void Diagnostic_EnrichedEquality_ComparesEnrichmentFields()
    {
        var loc = new SourceLocation(1, 1);
        var plain = new Diagnostic("TRULIC1001", "m", DiagnosticSeverity.Error, loc);
        var helped = new Diagnostic("TRULIC1001", "m", DiagnosticSeverity.Error, loc)
        {
            Help = "fix it",
        };

        Assert.NotEqual(plain, helped);
    }
}
