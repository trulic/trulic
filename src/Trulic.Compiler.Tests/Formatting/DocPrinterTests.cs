using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// Unit tests for the Prettier-style Doc IR and printer (#215). Each test
/// hand-builds a <see cref="Doc"/> tree and asserts the printed string at a
/// chosen line width. The printer is syntax-agnostic — no AST involved here.
/// </summary>
public class DocPrinterTests
{
    private static string Print(Doc doc, int width = 80, IndentStyle style = IndentStyle.Spaces2) =>
        DocPrinter.Print(doc, new FormattingOptions(width, style));

    [Fact]
    public void Text_IsEmittedVerbatim()
    {
        Assert.Equal("hello", Print(Doc.Text("hello")));
    }

    [Fact]
    public void Nil_EmitsNothing()
    {
        Assert.Equal("", Print(Doc.Nil));
    }

    [Fact]
    public void Concat_SequencesParts()
    {
        Assert.Equal("ab", Print(Doc.Concat(Doc.Text("a"), Doc.Text("b"))));
    }

    [Fact]
    public void Line_IsSpaceWhenGroupFits()
    {
        var doc = Doc.Group(Doc.Concat(Doc.Text("a"), Doc.Line, Doc.Text("b")));
        Assert.Equal("a b", Print(doc, width: 80));
    }

    [Fact]
    public void Line_IsNewlineWhenGroupBreaks()
    {
        var doc = Doc.Group(Doc.Concat(Doc.Text("aaa"), Doc.Line, Doc.Text("bbb")));
        Assert.Equal("aaa\nbbb", Print(doc, width: 4));
    }

    [Fact]
    public void Softline_IsNothingWhenGroupFits()
    {
        var doc = Doc.Group(Doc.Concat(Doc.Text("a"), Doc.Softline, Doc.Text("b")));
        Assert.Equal("ab", Print(doc, width: 80));
    }

    [Fact]
    public void Softline_IsNewlineWhenGroupBreaks()
    {
        var doc = Doc.Group(Doc.Concat(Doc.Text("aaa"), Doc.Softline, Doc.Text("bbb")));
        Assert.Equal("aaa\nbbb", Print(doc, width: 4));
    }

    [Fact]
    public void Hardline_AlwaysBreaks_EvenWhenItWouldFit()
    {
        var doc = Doc.Group(Doc.Concat(Doc.Text("a"), Doc.Hardline, Doc.Text("b")));
        Assert.Equal("a\nb", Print(doc, width: 80));
    }

    [Fact]
    public void Hardline_ForcesEnclosingGroupLinesToBreak()
    {
        // The hardline forces the group to break, so the sibling Line also breaks.
        var doc = Doc.Group(Doc.Concat(
            Doc.Text("a"), Doc.Line, Doc.Text("b"), Doc.Hardline, Doc.Text("c")));
        Assert.Equal("a\nb\nc", Print(doc, width: 80));
    }

    [Fact]
    public void Indent_AddsOneLevelAfterBreak()
    {
        var doc = Doc.Group(Doc.Concat(
            Doc.Text("{"),
            Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Text("body"))),
            Doc.Hardline,
            Doc.Text("}")));
        Assert.Equal("{\n  body\n}", Print(doc, style: IndentStyle.Spaces2));
    }

    [Fact]
    public void Indent_RespectsIndentStyle()
    {
        var doc = Doc.Concat(Doc.Text("{"), Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Text("x"))));
        Assert.Equal("{\n    x", Print(doc, style: IndentStyle.Spaces4));
        Assert.Equal("{\n\tx", Print(doc, style: IndentStyle.Tab));
    }

    [Fact]
    public void IfBreak_EmitsFlatBranchWhenGroupFits()
    {
        var doc = Doc.Group(Doc.Concat(Doc.Text("a"), Doc.IfBreak(Doc.Text(","), Doc.Nil)));
        Assert.Equal("a", Print(doc, width: 80));
    }

    [Fact]
    public void IfBreak_EmitsBrokenBranchWhenGroupBreaks()
    {
        var doc = Doc.Group(Doc.Concat(
            Doc.Text("aaaa"), Doc.Line, Doc.Text("bbbb"),
            Doc.IfBreak(Doc.Text("!"), Doc.Nil)));
        Assert.Equal("aaaa\nbbbb!", Print(doc, width: 4));
    }

    [Fact]
    public void NestedGroups_InnerFitsWhileOuterBreaks()
    {
        // Outer cannot fit in 8 cols, so its Line breaks; the inner group on
        // its own fits and stays flat.
        var inner = Doc.Group(Doc.Concat(Doc.Text("x"), Doc.Line, Doc.Text("y")));
        var outer = Doc.Group(Doc.Concat(Doc.Text("start"), Doc.Line, inner, Doc.Line, Doc.Text("end")));
        Assert.Equal("start\nx y\nend", Print(outer, width: 8));
    }

    [Fact]
    public void EmptyGroup_EmitsNothing()
    {
        Assert.Equal("", Print(Doc.Group(Doc.Nil)));
    }

    [Fact]
    public void Fill_ZeroParts_EmitsNothing()
    {
        Assert.Equal("", Print(Doc.Fill(System.Array.Empty<Doc>())));
    }

    [Fact]
    public void Fill_OnePart_EmitsThatPart()
    {
        Assert.Equal("only", Print(Doc.Fill(new[] { Doc.Text("only") })));
    }

    [Fact]
    public void Fill_ManyParts_PacksUntilWidthThenBreaks()
    {
        // content / separator / content / separator … packing at width 5.
        var parts = new[]
        {
            Doc.Text("aa"), Doc.Line,
            Doc.Text("bb"), Doc.Line,
            Doc.Text("cc"),
        };
        // "aa bb" is 5 cols and fits; adding " cc" would overflow, so break.
        Assert.Equal("aa bb\ncc", Print(Doc.Fill(parts), width: 5));
    }

    [Fact]
    public void Fill_ManyParts_AllOnOneLineWhenWide()
    {
        var parts = new[]
        {
            Doc.Text("aa"), Doc.Line,
            Doc.Text("bb"), Doc.Line,
            Doc.Text("cc"),
        };
        Assert.Equal("aa bb cc", Print(Doc.Fill(parts), width: 80));
    }

    [Fact]
    public void Fill_TwoParts_KeepsTheSeparatorFlatWhenTheContentFits()
    {
        var parts = new[] { Doc.Text("aa"), Doc.Line };
        Assert.Equal("aa ", Print(Doc.Fill(parts), width: 80));
    }

    [Fact]
    public void Fill_TwoParts_BreaksTheSeparatorWhenTheContentDoesNot()
    {
        var parts = new[] { Doc.Text("aaaa"), Doc.Line };
        Assert.Equal("aaaa\n", Print(Doc.Fill(parts), width: 3));
    }

    /// <summary>
    /// A fill nested in a group: the group asks whether the whole fill fits on
    /// one line, so the width measurement — not just the printing — walks the
    /// fill's parts.
    /// </summary>
    [Fact]
    public void Fill_InsideAGroup_IsMeasuredByTheGroupsFitCheck()
    {
        var fill = Doc.Fill(new[] { Doc.Text("aa"), Doc.Line, Doc.Text("bb") });
        var doc = Doc.Group(Doc.Concat(Doc.Text("["), fill, Doc.Line, Doc.Text("]")));

        Assert.Equal("[aa bb ]", Print(doc, width: 80));
        Assert.Equal("[aa\nbb\n]", Print(doc, width: 4));
    }

    [Fact]
    public void Printer_IsDeterministic_SameInputSameOutput()
    {
        var doc = Doc.Group(Doc.Concat(
            Doc.Text("f("),
            Doc.Indent(Doc.Concat(Doc.Softline, Doc.Text("a"), Doc.Text(","), Doc.Line, Doc.Text("b"))),
            Doc.Softline,
            Doc.Text(")")));
        var options = new FormattingOptions(6, IndentStyle.Spaces4);
        var first = DocPrinter.Print(doc, options);
        var second = DocPrinter.Print(doc, options);
        Assert.Equal(first, second);
        Assert.Equal("f(\n    a,\n    b\n)", first);
    }

    [Fact]
    public void TrailingSpaces_AreTrimmedBeforeNewline()
    {
        // A normal Line in break mode must not leave a trailing space behind.
        var doc = Doc.Group(Doc.Concat(Doc.Text("aaaa"), Doc.Text(" "), Doc.Line, Doc.Text("bbbb")));
        var result = Print(doc, width: 3);
        Assert.DoesNotContain(" \n", result);
        Assert.Equal("aaaa\nbbbb", result);
    }
}
