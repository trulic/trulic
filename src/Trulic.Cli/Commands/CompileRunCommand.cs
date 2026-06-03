using System.ComponentModel;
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
        [CommandOption("-i|--input <DIR>")]
        [Description("Directory containing .trulic source files")]
        public string? InputDir { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        AnsiConsole.MarkupLine("[yellow]`compile run` was removed in v0.2 — the unified verification runtime replaces it.[/]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("Run [green]trulic compile verify[/] instead. See ADR-0002 for the rationale.");
        if (settings.InputDir is not null)
        {
            AnsiConsole.MarkupLine($"  [dim]equivalent:[/] [green]trulic compile verify --input {settings.InputDir}[/]");
        }
        return 2;
    }
}
