using Spectre.Console;
using Trulic.Cli.Output;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Covers the non-TTY output fallback (#325): the plain, wide console used
/// when stdout is redirected, and that an interactive console is left
/// untouched.
/// </summary>
public sealed class CliOutputTests
{
    [Fact]
    public void CreatePlainConsole_StripsColorAndPinsWideProfile()
    {
        var writer = new StringWriter();

        var console = CliOutput.CreatePlainConsole(writer);

        Assert.Equal(ColorSystem.NoColors, console.Profile.Capabilities.ColorSystem);
        // Wide enough that diagnostics, summaries, and help render in full
        // rather than cropping to an ellipsis.
        Assert.True(console.Profile.Width >= 200);
    }

    [Fact]
    public void CreatePlainConsole_EmitsNoColorEscapesAndConsumesMarkup()
    {
        var writer = new StringWriter();
        var console = CliOutput.CreatePlainConsole(writer);

        console.MarkupLine("[red]boom[/]");

        var output = writer.ToString();
        Assert.Contains("boom", output);
        Assert.DoesNotContain('\u001b', output); // no ANSI escape sequences
        Assert.DoesNotContain("[red]", output);  // markup consumed, not literal
    }

    [Fact]
    public void ConfigureForRedirection_Interactive_LeavesAmbientConsoleUntouched()
    {
        var original = AnsiConsole.Console;
        CliOutput.ConfigureForRedirection(outputRedirected: false);
        Assert.Same(original, AnsiConsole.Console);
    }

    [Fact]
    public void ConfigureForRedirection_Redirected_SwapsInPlainConsole()
    {
        var original = AnsiConsole.Console;
        try
        {
            CliOutput.ConfigureForRedirection(outputRedirected: true);
            Assert.NotSame(original, AnsiConsole.Console);
            Assert.Equal(ColorSystem.NoColors, AnsiConsole.Console.Profile.Capabilities.ColorSystem);
        }
        finally
        {
            AnsiConsole.Console = original;
        }
    }
}
