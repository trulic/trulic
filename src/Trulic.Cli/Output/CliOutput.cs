using Spectre.Console;

namespace Trulic.Cli.Output;

internal static class CliOutput
{
    private const int RedirectedProfileWidth = 200;

    public static void ConfigureRedirectedWidth(IAnsiConsole console, bool outputRedirected)
    {
        ArgumentNullException.ThrowIfNull(console);
        if (outputRedirected)
            console.Profile.Width = RedirectedProfileWidth;
    }

    public static void WriteUnwrapped(IAnsiConsole console, string line)
    {
        ArgumentNullException.ThrowIfNull(console);
        var writer = console.Profile.Out.Writer;
        writer.WriteLine(line);
        writer.Flush();
    }
}
