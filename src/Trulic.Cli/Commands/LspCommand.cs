using Spectre.Console;
using Spectre.Console.Cli;

namespace Trulic.Cli.Commands;

public sealed class LspCommand : Command
{
    public override int Execute(CommandContext context)
    {
        AnsiConsole.MarkupLine("[yellow]Language server is not yet implemented.[/]");
        AnsiConsole.MarkupLine("This command is reserved for a future LSP implementation.");
        AnsiConsole.MarkupLine("Track progress at: [blue]https://github.com/trulic/trulic[/]");
        return 1;
    }
}
