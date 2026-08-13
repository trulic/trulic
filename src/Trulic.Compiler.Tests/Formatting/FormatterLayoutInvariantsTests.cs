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
    /// The indent rule is an EQUALITY, not a bound. A stable move from one
    /// indent unit to two keeps every line deeper than its opener, keeps every
    /// indent a whole number of units, and keeps the format idempotent. Only
    /// the equality sees it.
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
    /// past the width; a line with no break in it is not. An earlier revision
    /// read the second half off the printer's own narrowest render, which takes
    /// both sides of the comparison from the subject.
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
}
