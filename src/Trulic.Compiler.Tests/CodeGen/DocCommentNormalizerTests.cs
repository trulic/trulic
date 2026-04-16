using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.CodeGen;

public class DocCommentNormalizerTests
{
    [Fact]
    public void Normalize_SingleLine_StripsTrailingWhitespace()
    {
        var input = "A simple doc.   \t";
        Assert.Equal("A simple doc.", DocCommentNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_FlatMultiLine_NoIndentation()
    {
        // All lines share zero indentation — result is unchanged (modulo trim).
        var input = "First line.\nSecond line.\nThird line.";
        var expected = "First line.\nSecond line.\nThird line.";
        Assert.Equal(expected, DocCommentNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_CodeBlock_PreservesRelativeIndentation()
    {
        // Simulates lexer output for:
        //   /// Computes the fee.
        //   ///
        //   ///     Example:
        //   ///         fee = base + (items * 2.50)
        //   ///
        //   /// Note: see ShippingFeeBatch.
        var input = "Computes the fee.\n\n    Example:\n        fee = base + (items * 2.50)\n\nNote: see ShippingFeeBatch.";
        var result = DocCommentNormalizer.Normalize(input);

        // Common prefix is "" (min indent is 0), so nothing is stripped.
        // Relative indentation of the code block must be preserved.
        Assert.Contains("    Example:", result);
        Assert.Contains("        fee = base + (items * 2.50)", result);
        Assert.StartsWith("Computes the fee.", result);
        Assert.EndsWith("Note: see ShippingFeeBatch.", result);
    }

    [Fact]
    public void Normalize_NestedList_PreservesIndent()
    {
        // Simulates lexer output where all lines start at column 0 but
        // nested items carry extra spaces.
        var input = "Items:\n  - Alpha\n    - Sub-alpha\n  - Beta";
        var result = DocCommentNormalizer.Normalize(input);

        Assert.Equal("Items:\n  - Alpha\n    - Sub-alpha\n  - Beta", result);
    }

    [Fact]
    public void Normalize_UniformIndent_StripsCommonPrefixOnly()
    {
        // Every non-empty line has at least two leading spaces.
        // The common prefix (two spaces) is stripped; extra indentation stays.
        var input = "  First.\n  Second.\n    Indented.";
        var result = DocCommentNormalizer.Normalize(input);

        Assert.Equal("First.\nSecond.\n  Indented.", result);
    }

    [Fact]
    public void Normalize_EmptyLinesIgnoredForPrefix()
    {
        // Blank lines are skipped when computing the common prefix.
        var input = "  Header.\n\n    Body.";
        var result = DocCommentNormalizer.Normalize(input);

        Assert.Equal("Header.\n\n  Body.", result);
    }

    [Fact]
    public void Normalize_CrlfConvertedToLf()
    {
        var input = "Line one.\r\nLine two.";
        var result = DocCommentNormalizer.Normalize(input);

        Assert.DoesNotContain("\r", result);
        Assert.Equal("Line one.\nLine two.", result);
    }

    [Fact]
    public void Normalize_LeadingAndTrailingBlankLines_Trimmed()
    {
        var input = "\n\nBody.\n\n";
        Assert.Equal("Body.", DocCommentNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_EmptyString_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, DocCommentNormalizer.Normalize(string.Empty));
    }

    [Fact]
    public void Normalize_WhitespaceOnlyInput_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, DocCommentNormalizer.Normalize("   "));
        Assert.Equal(string.Empty, DocCommentNormalizer.Normalize("\t\t"));
    }

    [Fact]
    public void Normalize_IndentedFirstLine_PreservesRelativeIndent()
    {
        // If the first non-blank content line has MORE indentation than the common
        // prefix, it must not be further stripped by a trailing Trim() on the result.
        var input = "\n    IndentedFirst.\n  LessIndented.";
        var result = DocCommentNormalizer.Normalize(input);

        // Common prefix is "  " (2 spaces); relative indentation of first line must survive.
        Assert.Equal("  IndentedFirst.\nLessIndented.", result);
    }

    [Fact]
    public void Normalize_ShortWhitespaceLine_BecomesEmpty()
    {
        // Middle line is " " (1 space), common prefix is "  " (2 spaces).
        // The short whitespace line should be cleared, not left as " ".
        var input = "  Line 1.\n \n  Line 2.";
        var result = DocCommentNormalizer.Normalize(input);

        Assert.Equal("Line 1.\n\nLine 2.", result);
    }
}
