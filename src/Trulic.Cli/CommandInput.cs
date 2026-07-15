using Spectre.Console;

namespace Trulic.Cli;

/// <summary>
/// Shared front-door validation for the <c>--input</c> directory every compile
/// subcommand takes. Spectre instantiates settings by reflection, which does
/// not enforce the C# <c>required</c> modifier, so an omitted <c>--input</c>
/// arrives as an empty/null value rather than a parse error (#481). Centralizing
/// the check keeps the "option is required" and "directory not found" messages
/// identical across commands and guarantees both paths exit non-zero.
/// </summary>
internal static class CommandInput
{
    /// <summary>
    /// Validates <paramref name="inputDir"/>. When it is missing (omitted
    /// <c>--input</c>) or names a directory that does not exist, writes the
    /// matching error, sets <paramref name="exitCode"/> to 1, and returns
    /// <see langword="true"/> so the caller can bail. Otherwise returns
    /// <see langword="false"/>.
    /// </summary>
    public static bool IsInvalid(string? inputDir, out int exitCode)
    {
        if (string.IsNullOrWhiteSpace(inputDir))
        {
            AnsiConsole.MarkupLine("[red]Error:[/] the [yellow]--input[/] option is required.");
            exitCode = 1;
            return true;
        }

        if (!Directory.Exists(inputDir))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Input directory not found: [yellow]{Markup.Escape(inputDir)}[/]");
            exitCode = 1;
            return true;
        }

        exitCode = 0;
        return false;
    }
}
