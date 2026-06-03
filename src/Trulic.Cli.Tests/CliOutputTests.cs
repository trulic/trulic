using Spectre.Console;
using Spectre.Console.Testing;
using Trulic.Cli.Output;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Covers the non-TTY output fallback (#325): the plain-mode decision table,
/// the ambient-console reconfiguration, and the plain vs. rich summary
/// rendering.
/// </summary>
public sealed class CliOutputTests
{
    // --- IsPlain decision table -------------------------------------------

    [Theory]
    // plainFlag, redirected, NO_COLOR  =>  expected
    [InlineData(false, false, null, false)] // interactive TTY, color allowed
    [InlineData(false, false, "", true)]    // empty NO_COLOR still counts as set (no-color.org)
    [InlineData(true, false, null, true)]   // explicit --plain
    [InlineData(false, true, null, true)]   // stdout redirected / piped
    [InlineData(false, false, "1", true)]   // NO_COLOR set
    [InlineData(true, true, "1", true)]     // all signals on
    public void IsPlain_MapsEverySignalCombination(
        bool plainFlag, bool redirected, string? noColor, bool expected)
    {
        Assert.Equal(expected, CliOutput.IsPlain(plainFlag, redirected, noColor));
    }

    [Fact]
    public void IsPlain_FlagOverload_HonorsExplicitFlag()
    {
        // The flag short-circuits regardless of environment, so this is
        // deterministic even though redirection/NO_COLOR are ambient.
        Assert.True(CliOutput.IsPlain(plainFlag: true));
    }

    // --- Configure ---------------------------------------------------------

    [Fact]
    public void Configure_PlainMode_UsesNoColorWideProfile()
    {
        var original = AnsiConsole.Console;
        try
        {
            CliOutput.Configure(plain: true);
            var profile = AnsiConsole.Console.Profile;
            Assert.Equal(ColorSystem.NoColors, profile.Capabilities.ColorSystem);
            // Wide profile so grids (help text, parse errors) never collapse
            // to an ellipsis.
            Assert.True(profile.Width >= 200);
        }
        finally
        {
            AnsiConsole.Console = original;
        }
    }

    [Fact]
    public void Configure_PlainMode_EmitsNoColorOrMarkupEscapes()
    {
        // Behavioral guarantee that backs the capability assertion above: a
        // colored markup line written through the reconfigured ambient console
        // comes out as plain text — no ANSI escape sequences, markup tags
        // consumed rather than printed literally.
        var originalConsole = AnsiConsole.Console;
        var originalOut = Console.Out;
        var buffer = new StringWriter();
        try
        {
            // Configure captures Console.Out at creation, so redirect first.
            Console.SetOut(buffer);
            CliOutput.Configure(plain: true);
            AnsiConsole.MarkupLine("[red]boom[/]");
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
            Console.SetOut(originalOut);
        }

        var output = buffer.ToString();
        Assert.Contains("boom", output);
        Assert.DoesNotContain('\u001b', output); // no ANSI escape sequences
        Assert.DoesNotContain("[red]", output);  // markup consumed, not literal
    }

    [Fact]
    public void Configure_RichMode_LeavesAmbientConsoleUntouched()
    {
        var original = AnsiConsole.Console;
        CliOutput.Configure(plain: false);
        Assert.Same(original, AnsiConsole.Console);
    }

    // --- WriteSummary: plain ----------------------------------------------

    [Fact]
    public void WriteSummary_Plain_RendersBorderlessKeyValueLines()
    {
        var console = new TestConsole();
        var rows = new List<CliOutput.SummaryRow>
        {
            new("Verified", "3", "green"),
            new("Failed", "1", "red"),
            new("Total", "4"),
            new("Time", "12ms"),
        };

        CliOutput.WriteSummary(console, plain: true, "State", "Count", rows);

        var lines = console.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r'))
            .ToList();

        // Exact line-for-line mapping — one row in, one "Label: Value" out.
        Assert.Equal(
            new[] { "Verified: 3", "Failed: 1", "Total: 4", "Time: 12ms" },
            lines);

        // No table chrome and no leaked color markup.
        Assert.DoesNotContain('│', console.Output);
        Assert.DoesNotContain('┌', console.Output);
        Assert.DoesNotContain("State", console.Output); // column header is table-only
        Assert.DoesNotContain("[green]", console.Output);
    }

    [Fact]
    public void WriteSummary_Plain_WritesValuesContainingMarkupBracketsVerbatim()
    {
        var console = new TestConsole();
        var rows = new List<CliOutput.SummaryRow>
        {
            new("Output directory", "./out[1]"),
        };

        CliOutput.WriteSummary(console, plain: true, "Metric", "Value", rows);

        Assert.Contains("Output directory: ./out[1]", console.Output);
    }

    // --- WriteSummary: rich ------------------------------------------------

    [Fact]
    public void WriteSummary_Rich_RendersTableWithHeadersAndEveryRow()
    {
        var console = new TestConsole();
        var rows = new List<CliOutput.SummaryRow>
        {
            new("Verified", "3", "green"),
            new("Failed", "1", "red"),
            new("Total", "4"),
        };

        CliOutput.WriteSummary(console, plain: false, "State", "Count", rows);

        var output = console.Output;
        // Column headers appear only in the rich table form.
        Assert.Contains("State", output);
        Assert.Contains("Count", output);
        // Every label and value is present.
        Assert.Contains("Verified", output);
        Assert.Contains("Failed", output);
        Assert.Contains("Total", output);
        Assert.Contains("3", output);
        Assert.Contains("1", output);
        Assert.Contains("4", output);
    }
}
