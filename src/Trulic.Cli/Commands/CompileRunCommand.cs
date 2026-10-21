using Spectre.Console;
using Spectre.Console.Cli;

namespace Trulic.Cli.Commands;

/// <summary>
/// Replaced by <see cref="CompileVerifyCommand"/> per ADR-0002 (#264).
/// Kept as a stub so users running the old command get a clear redirect
/// rather than an unknown-command error. Removed alongside the rest of
/// the xUnit-emission cleanup in the same release.
/// </summary>
public sealed class CompileRunCommand : Command<CompileRunCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        AnsiConsole.MarkupLine("[yellow]`compile run` was removed in v0.2 — the unified verification runtime replaces it.[/]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("Run [green]trulic compile verify[/] instead. See ADR-0002 for the rationale.");
        return 2;
    }
}
