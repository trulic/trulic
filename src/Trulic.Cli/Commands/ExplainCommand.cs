using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Output;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;

namespace Trulic.Cli.Commands;

public sealed class ExplainCommand : Command<ExplainCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<CODE>")]
        [Description("The diagnostic code, for example TRULIC3020")]
        public required string Code { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var code = settings.Code.ToUpperInvariant();
        if (DiagnosticExplanations.TextOf(code) is { } text)
        {
            CliOutput.WriteUnwrapped(AnsiConsole.Console, text.TrimEnd());
            return 0;
        }

        if (DiagnosticExplanations.NameOf(code) is not { } name)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(settings.Code)} is not a diagnostic code of Trulic {TrulicVersion.Current}.");
            return 1;
        }

        AnsiConsole.MarkupLine($"{code} ({name}) has no explanation yet. The diagnostic message and its help line say what to change.");
        CliOutput.WriteUnwrapped(AnsiConsole.Console, $"All codes: {DiagnosticLinks.For(code)}");
        return 0;
    }
}
