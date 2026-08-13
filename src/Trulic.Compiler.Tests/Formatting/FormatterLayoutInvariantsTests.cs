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
        FormatterLayoutInvariants.Faults(Source, rendered, options ?? Options);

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
    [InlineData("module M\n\ntrait A {\nX: Integer\n}\n", "not indented under it")]
    [InlineData("module M\n\ntrait A { X: Integer }\n", "not idempotent")]
    public void ADoctoredRender_NamesTheRuleItBreaks(string rendered, string fault)
    {
        Assert.Contains(Faults(rendered), f => f.Contains(fault, StringComparison.Ordinal));
    }

    /// <summary>
    /// The width rule, measured against the printer's own narrowest render. A
    /// wide render read against a narrow width holds lines the printer would
    /// have broken, and those are the ones the rule names.
    /// </summary>
    [Fact]
    public void ARenderTooWideForTheOptions_NamesTheLinesThatCanBreak()
    {
        const string wide = "module M\n\npure F(): Integer\n  verify \"v\" {\n"
            + "    (1) is { Alpha: 1, Beta: 2, Gamma: 3 }\n  }\n{ return 1; }\n";

        var rendered = Formatter.FormatOrThrow(wide, Options);
        var faults = FormatterLayoutInvariants.Faults(wide, rendered, new FormattingOptions(20, IndentStyle.Spaces2));

        Assert.Contains(faults, f => f.Contains("passes the width of 20 and can break", StringComparison.Ordinal));
    }

    /// <summary>
    /// The other half of the width rule: a line the printer cannot break is
    /// allowed past the width. Without this the rule would just be "no long
    /// lines", which the formatter cannot promise.
    /// </summary>
    [Fact]
    public void ALineThePrinterCannotBreak_IsAllowedPastTheWidth()
    {
        const string unbreakable = "module M\n\ntrait Aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa {\n  X: Integer\n}\n";

        var rendered = Formatter.FormatOrThrow(unbreakable, Options);
        var faults = FormatterLayoutInvariants.Faults(
            unbreakable, rendered, new FormattingOptions(20, IndentStyle.Spaces2));

        Assert.DoesNotContain(faults, f => f.Contains("passes the width", StringComparison.Ordinal));
    }
}
