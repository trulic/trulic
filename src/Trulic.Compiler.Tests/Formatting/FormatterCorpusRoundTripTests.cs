using System.IO;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The two properties the per-rule goldens cannot state, over the whole
/// formatter corpus:
/// <list type="bullet">
///   <item><b>Idempotence</b> — <c>format(format(x)) == format(x)</c>. A golden
///   pins one pass only. A formatter whose output re-formats differently still
///   matches that golden, and the drift surfaces at the next edit.</item>
///   <item><b>AST preservation</b> — the output re-parses to the same tree,
///   field for field, as the input. Spans are excluded, because a reflow moves
///   every one. A <c>Contains</c> assertion cannot have this property: a
///   dropped trailing comma, a lost parenthesis or a leaked pattern
///   placeholder changes the tree while the text still looks correct.</item>
/// </list>
/// Both properties run under every <see cref="IndentStyle"/>, at a narrow line
/// width as well as the default. The printer's break decisions must round-trip
/// too, not only the builder's. Output the grammar cannot re-read is the
/// formatter's worst failure, and it appears only at the width that forces the
/// break.
/// </summary>
public partial class FormatterCorpusRoundTripTests
{
    public static IEnumerable<object[]> Cases() =>
        from relative in FormatterCorpus.RelativeInputs()
        from options in Layouts()
        select new object[] { relative, options.Width, options.Style };

    // The full layout axis: every indent style the formatter offers, crossed
    // with a wide and a narrow line width. `IndentStyle` is enumerated rather
    // than listed, so a new style is crossed with every fixture on arrival.
    private static IEnumerable<(int Width, IndentStyle Style)> Layouts()
    {
        foreach (var style in Enum.GetValues<IndentStyle>())
        {
            yield return (100, style);
            yield return (40, style);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Format_IsIdempotent_AndPreservesTheAst(string relativeInput, int width, IndentStyle style)
    {
        var options = new FormattingOptions(width, style);
        var source = File.ReadAllText(FormatterCorpus.InputPath(relativeInput));

        var once = Formatter.FormatOrThrow(source, options);
        var twice = Formatter.FormatOrThrow(once, options);
        Assert.Equal(once, twice, StringComparer.Ordinal);

        Assert.Equal(
            Meaning(source, $"{relativeInput} (input)"),
            Meaning(once, $"{relativeInput} (formatted at width {width}, {style})"),
            StringComparer.Ordinal);
    }

    /// <summary>The tree of <paramref name="source"/> as text, without spans, import order and layout hints.</summary>
    internal static string Meaning(string source, string what = "a module") =>
        LayoutNeutral(AstDump.Render(FormatterCorpus.Parse(source, what), includeSpans: false, canonicalizeImports: true));

    /// <summary>
    /// Drops the trailing-comma flags, which are layout HINTS the tree carries
    /// rather than meaning: the printer legitimately adds a trailing comma to
    /// any list it breaks, so a narrow width turns an inline list into a broken
    /// one and the flag flips. Their exact value at the default width is pinned
    /// by the <c>trailing-comma-forces-break</c> golden and by every
    /// whole-output snapshot, so removing them here costs no coverage. The
    /// match is on the naming convention, applied to both sides, so a new flag
    /// is neutralised the same way. <c>EmptyParens</c> and <c>EmptyWith</c> mark a
    /// retired transition spelling, which the formatter leaves out.
    /// </summary>
    private static string LayoutNeutral(string dump) =>
        string.Join('\n', dump.Split('\n').Where(line => !LayoutFlag().IsMatch(line)));

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*(\w*TrailingComma|EmptyParens|EmptyWith): (true|false)$")]
    private static partial System.Text.RegularExpressions.Regex LayoutFlag();
}
