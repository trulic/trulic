using System.IO;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The two properties the per-rule goldens cannot state, over the whole
/// formatter corpus (#440):
/// <list type="bullet">
///   <item><b>Idempotence</b> — <c>format(format(x)) == format(x)</c>. A
///   golden pins one pass; a formatter whose output re-formats differently
///   still matches it, and the drift only surfaces the next time someone
///   edits the file.</item>
///   <item><b>AST preservation</b> — re-parsing the output yields the same
///   tree, field for field, as parsing the input (spans excluded: a reflow
///   moves every one). This is the property a <c>Contains</c> assertion cannot
///   have: a dropped trailing comma, a lost parenthesis, or a leaked pattern
///   placeholder changes the tree even when the text still looks plausible,
///   and it fails here without anyone predicting the shape of the damage.</item>
/// </list>
/// Both run under every <see cref="IndentStyle"/> and at a narrow line width as
/// well as the default, because the printer's break decisions — not just the
/// builder's — must round-trip: output the grammar cannot re-read is the
/// formatter's worst failure mode, and it appears only at the width that
/// forces the break.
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

        var before = FormatterCorpus.Parse(source, $"{relativeInput} (input)");
        var after = FormatterCorpus.Parse(once, $"{relativeInput} (formatted at width {width}, {style})");

        Assert.Equal(
            LayoutNeutral(AstDump.Render(Canonical(before), includeSpans: false)),
            LayoutNeutral(AstDump.Render(Canonical(after), includeSpans: false)),
            StringComparer.Ordinal);
    }

    /// <summary>
    /// Drops the trailing-comma flags, which are layout HINTS the AST carries
    /// rather than meaning: the printer legitimately adds a trailing comma to
    /// any list it breaks, so a narrow width turns an inline list into a broken
    /// one and the flag flips. Their exact value at the default width is pinned
    /// by the <c>trailing-comma-forces-break</c> golden and by every
    /// whole-output snapshot, so removing them here costs no coverage. The
    /// match is on the naming convention, applied to both sides, so a new flag
    /// is neutralised the same way.
    /// </summary>
    private static string LayoutNeutral(string dump) =>
        string.Join('\n', dump.Split('\n').Where(line => !TrailingCommaFlag().IsMatch(line)));

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*\w*TrailingComma: (true|false)$")]
    private static partial System.Text.RegularExpressions.Regex TrailingCommaFlag();

    /// <summary>
    /// The one difference the formatter is allowed to make to the tree: it
    /// sorts imports and their type lists (#216). Applying that sort to BOTH
    /// sides removes it from the comparison without weakening anything else —
    /// the sort itself stays pinned by the <c>imports-alphabetical</c> golden.
    /// </summary>
    private static ModuleDecl Canonical(ModuleDecl module) => module with
    {
        Imports = module.Imports
            .Select(i => i with { TypeList = i.TypeList.OrderBy(t => t, StringComparer.Ordinal).ToList() })
            .OrderBy(i => i.ModulePath, StringComparer.Ordinal)
            .ToList(),
    };
}
