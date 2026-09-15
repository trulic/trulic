using System.IO;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// Each layout rule, shown to bite. The comparison-inverse grid asserts these
/// rules over 10,722 generated cells, and a rule that cannot fail would pass
/// every one of them and pin nothing.
/// <para>
/// Each case doctors ONE thing in a real render, so the rule under test is the
/// only one that can answer.
/// </para>
/// </summary>
public class FormatterLayoutInvariantsTests
{
    private static readonly FormattingOptions Options = new(100, IndentStyle.Spaces2);

    private const string Source = "module M\n\ntrait A {\n  X: Integer\n}\n";

    private static List<string> Faults(string rendered, FormattingOptions? options = null) =>
        FormatterLayoutInvariants.Faults(rendered, options ?? Options);

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void LayoutRules_ReadLineContent_IndependentlyOfLineEndings(string newline)
    {
        var rendered = Formatter.FormatOrThrow(Source.ReplaceLineEndings(newline), Options);
        Assert.Equal(Source.ReplaceLineEndings(newline), rendered);
        Assert.Empty(Faults(rendered));
        Assert.Contains("the output does not end in exactly one newline", Faults(rendered + newline));
        Assert.Contains(Faults(rendered.Replace("X: Integer", "X: Integer ", StringComparison.Ordinal)),
            fault => fault.Contains("ends in whitespace", StringComparison.Ordinal));
    }

    [Fact]
    public void ARealRender_BreaksNoRule()
    {
        Assert.Equal(Source, Formatter.FormatOrThrow(Source, Options), StringComparer.Ordinal);
        Assert.Empty(Faults(Source));
    }

    [Theory]
    [InlineData("module M\n\ntrait A {  \n  X: Integer\n}\n", "ends in whitespace")]
    [InlineData("module M\n\ntrait A {\n  X: Integer\n}\n\n", "exactly one newline")]
    [InlineData("module M\n\n\ntrait A {\n  X: Integer\n}\n", "second blank line in a row")]
    [InlineData("\nmodule M\n\ntrait A {\n  X: Integer\n}\n", "opens with a blank line")]
    [InlineData("module M\n\ntrait A {\n   X: Integer\n}\n", "whole `Spaces2` units")]
    [InlineData("module M\n\ntrait A {\n  X: Integer\n  }\n", "not at depth 0")]
    [InlineData("module M\n\ntrait A {\nX: Integer\n}\n", "not at depth 1")]
    [InlineData("module M\n\ntrait A {\n    X: Integer\n}\n", "not at depth 1")]
    [InlineData("module M\n\ntrait A { X: Integer }\n", "not idempotent")]
    public void ADoctoredRender_NamesTheRuleItBreaks(string rendered, string fault)
    {
        Assert.Contains(Faults(rendered), f => f.Contains(fault, StringComparison.Ordinal));
    }

    /// <summary>
    /// The indent rule is an EQUALITY. A stable move from one indent unit to
    /// two keeps every line deeper than its opener, keeps every indent a whole
    /// number of units, and keeps the format idempotent. Only the equality sees
    /// it.
    /// </summary>
    [Fact]
    public void AnInnerLineTwoLevelsUnderItsOpener_IsAFault()
    {
        Assert.Contains(
            Faults("module M\n\ntrait A {\n    X: Integer\n}\n"),
            f => f.Contains("at depth 2, not at depth 1", StringComparison.Ordinal));
    }

    /// <summary>
    /// The width rule, both ways. A line the TEXT shows a break in is a fault
    /// past the width; a line with no break in it is not.
    /// </summary>
    [Fact]
    public void ALinePastTheWidth_IsAFault_OnlyWhenTheTextShowsABreak()
    {
        const string breakable = "module M\n\npure F(): Integer\n  verify \"v\" {\n"
            + "    (1) is { Alpha: 1, Beta: 2, Gamma: 3 }\n  }\n{ return 1; }\n";
        const string atomic = "module M\n\ntrait Aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa {\n  X: Integer\n}\n";
        var narrow = new FormattingOptions(20, IndentStyle.Spaces2);

        Assert.Contains(
            FormatterLayoutInvariants.Faults(Formatter.FormatOrThrow(breakable, Options), narrow),
            f => f.Contains("and the width is 20", StringComparison.Ordinal));

        Assert.DoesNotContain(
            FormatterLayoutInvariants.Faults(Formatter.FormatOrThrow(atomic, Options), narrow),
            f => f.Contains("and the width is", StringComparison.Ordinal));
    }

    /// <summary>
    /// The trailing comma a break adds. The parser reads it as the author's
    /// request to break, so dropping it changes what a re-format produces. The
    /// tree comparison cannot see it, because the grid drops that flag.
    /// </summary>
    [Fact]
    public void ABrokenCommaListWhoseLastEntryLostItsComma_IsAFault()
    {
        const string kept = "module M\n\nshape S {\n  A: Integer\n}\n\npure F(): S\n{\n"
            + "  return S {\n    A: 1,\n    B: 2,\n  };\n}\n";
        const string dropped = "module M\n\nshape S {\n  A: Integer\n}\n\npure F(): S\n{\n"
            + "  return S {\n    A: 1,\n    B: 2\n  };\n}\n";

        Assert.DoesNotContain(Faults(kept), f => f.Contains("last entry without one", StringComparison.Ordinal));
        Assert.Contains(Faults(dropped), f => f.Contains("last entry without one", StringComparison.Ordinal));
    }

    /// <summary>A block whose entries carry no comma at all is left alone. A
    /// <c>match</c> arm block is one, and a rule that demanded a comma there
    /// would fire on every arm.</summary>
    [Fact]
    public void ABlockWithNoCommaAtAll_IsNotAskedForOne()
    {
        const string arms = "module M\n\npure F(s: Integer): Integer\n{\n  let r = match s {\n"
            + "    > 9 => 1\n    _ => 0\n  };\n  return r;\n}\n";

        Assert.DoesNotContain(Faults(arms), f => f.Contains("last entry without one", StringComparison.Ordinal));
    }

    /// <summary>
    /// The width rule over real sources, re-taken at the default width. The
    /// rule is coarser than the printer's own choices, so these lines are a
    /// measurement and not a defect list. A formatter change that moves them
    /// fails here rather than drifting away from a number in a comment.
    /// </summary>
    [Fact]
    public void TheWidthRule_OverTheFormattersOwnSources_NamesOnlyTheseLines()
    {
        string[] measured =
        [
            "Snapshots/function-kinds/all-kinds.input.trulic: `conjecture \"never inflates\" forall "
                + "(numerator: Decimal, denominator: Decimal) where numerator >= 0.0 && denominator >= 1.0 {` "
                + "is 128 long and the width is 100",
            "Snapshots/function-kinds/all-kinds.input.trulic: `proof \"commutes with its own inverse\" "
                + "fulfills(\"SPEC-RATIO-001\") forall (numerator, denominator) where denominator >= 1.0 {` "
                + "is 127 long and the width is 100",
            "examples/AdvancedPatterns.trulic: `(\"user-1\", moment: \"2026-02-01T10:00:00Z\", causeId: "
                + "\"10000000-0000-0000-0000-000000000001\") == \"user-1\"` is 111 long and the width is 100",
            "examples/PropertyVerification.trulic: `conjecture \"non-negative rate never inflates a "
                + "non-negative amount\" forall (amount, rate) where amount >= 0.0 && rate >= 0.0 && "
                + "rate <= 1.0 {` is 145 long and the width is 100",
        ];

        Assert.Equal(measured.Order(StringComparer.Ordinal), WidthFaults(100));
    }

    /// <summary>
    /// Where the width rule is coarser than the printer, shown rather than
    /// claimed. The rule reads a break opportunity off the text. The printer
    /// declines to use this one at any width, and its narrowest render is the
    /// evidence.
    /// </summary>
    [Fact]
    public void TheWidthRule_NamesALineThePrinterWillNotBreak()
    {
        const string source = "module M\n\npure F(): Integer\n  verify \"v\" {\n"
            + "    (1) is { Total: > 9 && (a || b) && c }\n  }\n{ return 1; }\n";
        const string unbroken = "Total: > 9 && (a || b) && c,";
        var narrow = new FormattingOptions(16, IndentStyle.Spaces2);

        Assert.Contains(
            FormatterLayoutInvariants.Faults(Formatter.FormatOrThrow(source, narrow), narrow),
            fault => fault.Contains(unbroken, StringComparison.Ordinal)
                && fault.Contains("and the width is 16", StringComparison.Ordinal));

        Assert.Contains(
            Formatter.FormatOrThrow(source, narrow with { LineWidth = 1 }).Split('\n'),
            line => string.Equals(line.Trim(), unbroken, StringComparison.Ordinal));
    }

    private static List<string> WidthFaults(int width)
    {
        var options = new FormattingOptions(width, IndentStyle.Spaces4);
        var named = new List<string>();

        foreach (var (name, source) in RealSources())
        {
            var result = Formatter.Format(source, options);
            if (result.Output is null) continue;
            foreach (var fault in FormatterLayoutInvariants.Faults(result.Output, options))
            {
                if (fault.Contains("and the width is", StringComparison.Ordinal))
                    named.Add($"{name}: {fault}");
            }
        }
        return named.Order(StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<(string Name, string Source)> RealSources()
    {
        foreach (var relative in FormatterCorpus.RelativeInputs())
            yield return ("Snapshots/" + relative.Replace('\\', '/'), File.ReadAllText(FormatterCorpus.InputPath(relative)));

        var examples = Path.Combine(GoldenFile.RepoRoot(), "examples");
        foreach (var file in Directory.GetFiles(examples, "*.trulic").OrderBy(f => f, StringComparer.Ordinal))
            yield return ("examples/" + Path.GetFileName(file), File.ReadAllText(file));
    }
}
