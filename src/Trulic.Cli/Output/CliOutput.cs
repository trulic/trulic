using Spectre.Console;

namespace Trulic.Cli.Output;

/// <summary>
/// Keeps CLI output readable when stdout is not a TTY (#325).
/// <para>
/// Spectre.Console keys its ANSI/color capability off the terminal
/// environment (<c>TERM</c>), not off <c>Console.IsOutputRedirected</c>, so a
/// piped or redirected command still emits color escape sequences as noise —
/// and, with no detectable terminal width, collapses tables and help grids to
/// the overflow ellipsis (<c>…</c>). For the redirected case we swap in a
/// plain, wide console; an interactive terminal keeps its colors and real
/// width.
/// </para>
/// </summary>
internal static class CliOutput
{
    // Redirected stdout exposes no terminal width, so Spectre falls back to a
    // zero/narrow profile and crops to an ellipsis. 200 columns comfortably
    // fits diagnostics, summaries, and help without the runaway trailing
    // whitespace a multi-thousand-column profile would pad onto every line.
    private const int RedirectedProfileWidth = 200;

    /// <summary>
    /// Builds a plain console — no ANSI, no color, wide profile — writing to
    /// <paramref name="writer"/>. Markup is still parsed and stripped, so
    /// styled output degrades to plain text rather than leaking tags.
    /// </summary>
    public static IAnsiConsole CreatePlainConsole(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(writer),
        });
        console.Profile.Width = RedirectedProfileWidth;
        return console;
    }

    /// <summary>
    /// Replaces the ambient <see cref="AnsiConsole"/> with a plain, wide
    /// console when stdout is redirected, so piped/CI output is free of color
    /// escape codes and never collapses to an ellipsis. A no-op for an
    /// interactive terminal.
    /// </summary>
    public static void ConfigureForRedirection(bool outputRedirected)
    {
        if (outputRedirected)
            AnsiConsole.Console = CreatePlainConsole(Console.Out);
    }
}
