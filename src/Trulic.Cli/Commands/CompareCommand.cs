using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Compare;
using Trulic.Cli.ComparePolicy;
using Trulic.Cli.Output;

namespace Trulic.Cli.Commands;

public sealed class CompareCommand : Command<CompareCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<OLD>")]
        [Description("The docs.json of the build that you accepted")]
        public required string Old { get; init; }

        [CommandArgument(1, "<NEW>")]
        [Description("The docs.json of the build to check")]
        public required string New { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (Read(settings.Old) is not { } before || Read(settings.New) is not { } after) return 1;
        var comparison = DocsComparison.Of(before, after);
        ComparisonOutput.Write(AnsiConsole.Console, before, after, comparison);
        return ComparePolicyFunctions.Fails(comparison.Count(ComparisonGroup.Lost), comparison.Count(ComparisonGroup.Unmatched)) ? 1 : 0;
    }

    private static DocsEvidence? Read(string file)
    {
        try
        {
            return DocsEvidence.Read(Path.GetFullPath(file, CommandInput.StartDirectory));
        }
        catch (UnusableDocsException e)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(file)}: {Markup.Escape(e.Message)}");
            return null;
        }
    }
}
