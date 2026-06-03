using Spectre.Console.Testing;
using Trulic.Cli.Output;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Covers the non-TTY output fallback (#325): pinning a wide profile width
/// when stdout is redirected so Spectre grids/tables don't collapse to the
/// overflow ellipsis, while leaving an interactive console untouched.
/// </summary>
public sealed class CliOutputTests
{
    [Fact]
    public void ConfigureRedirectedWidth_Redirected_PinsWideProfile()
    {
        var console = new TestConsole();
        console.Profile.Width = 1; // emulate the collapsed redirected profile

        CliOutput.ConfigureRedirectedWidth(console, outputRedirected: true);

        // Wide enough that diagnostics, summaries, and help render in full
        // rather than cropping to an ellipsis.
        Assert.True(console.Profile.Width >= 200);
    }

    [Fact]
    public void ConfigureRedirectedWidth_Interactive_LeavesWidthUntouched()
    {
        var console = new TestConsole();
        console.Profile.Width = 80; // a real terminal width

        CliOutput.ConfigureRedirectedWidth(console, outputRedirected: false);

        Assert.Equal(80, console.Profile.Width);
    }
}
