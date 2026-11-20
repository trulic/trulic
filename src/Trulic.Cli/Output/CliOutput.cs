using Spectre.Console;

namespace Trulic.Cli.Output;

/// <summary>
/// Keeps CLI output readable when stdout is not a TTY (#325).
/// <para>
/// Spectre.Console (≥ 0.55) already disables color and ANSI escape sequences
/// on its own when stdout is redirected. What it still can't recover is a
/// terminal width: with none detected it falls back to a narrow profile and
/// collapses tables and help grids to the overflow ellipsis (<c>…</c>) — a
/// still-open upstream gap: https://github.com/spectreconsole/spectre.console/issues/1782.
/// So all we do here is pin a wide profile for the redirected case; an
/// interactive terminal keeps its real width.
/// </para>
/// </summary>
internal static class CliOutput
{
    // Redirected stdout exposes no terminal width, so Spectre falls back to a
    // narrow profile and crops to an ellipsis. 200 columns comfortably fits
    // diagnostics, summaries, and help without the runaway trailing whitespace
    // a multi-thousand-column profile would pad onto every line.
    private const int RedirectedProfileWidth = 200;

    /// <summary>
    /// Pins a wide profile width on <paramref name="console"/> when stdout is
    /// redirected, so grids and tables render in full instead of collapsing to
    /// an ellipsis. A no-op for an interactive terminal, which has a real
    /// width.
    /// </summary>
    public static void ConfigureRedirectedWidth(IAnsiConsole console, bool outputRedirected)
    {
        ArgumentNullException.ThrowIfNull(console);
        if (outputRedirected)
            console.Profile.Width = RedirectedProfileWidth;
    }

    /// <summary>
    /// Writes <paramref name="line"/> as one line, past Spectre's wrapping at
    /// the profile width: a reader such as the GitHub Actions runner parses
    /// it by line.
    /// </summary>
    public static void WriteUnwrapped(IAnsiConsole console, string line)
    {
        ArgumentNullException.ThrowIfNull(console);
        var writer = console.Profile.Out.Writer;
        writer.WriteLine(line);
        writer.Flush();
    }
}
