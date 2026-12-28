using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Docs;
using Trulic.Cli.Output;

namespace Trulic.Cli.Commands;

public sealed class GuideCommand : Command<GuideCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[TOPIC]")]
        [Description("The topic, for example traps. Without a topic, the command lists them")]
        public string? Topic { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var text = settings.Topic is { } topic ? LanguageGuide.Topic(topic) : LanguageGuide.Overview;
        if (text is not null)
        {
            CliOutput.WriteUnwrapped(AnsiConsole.Console, text);
            return 0;
        }

        AnsiConsole.MarkupLine($"[red]Error:[/] The guide has no topic '{Markup.Escape(settings.Topic!)}'. Its topics are:");
        CliOutput.WriteUnwrapped(AnsiConsole.Console, string.Join('\n', LanguageGuide.TopicList));
        return 1;
    }
}
