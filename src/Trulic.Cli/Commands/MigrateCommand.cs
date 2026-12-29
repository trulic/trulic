using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Migration;
using Trulic.Cli.Output;

namespace Trulic.Cli.Commands;

public sealed class MigrateCommand : Command<MigrateCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--from <VERSION>"), Description("Source release line (0.4)")]
        public string From { get; init; } = "";

        [CommandOption("--to <VERSION>"), Description("Target release line (0.5)")]
        public string To { get; init; } = "";

        [CommandOption("--host <DIRECTORY>"), Description("Include a separate folder of C# callers")]
        public string? Host { get; init; }

        [CommandOption("--apply <TOKEN>"), Description("Apply the safe edits from this preview")]
        public string? Apply { get; init; }
    }

    private static void Write(string line) => CliOutput.WriteUnwrapped(AnsiConsole.Console, line);

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (!CliPolicy.CliPolicyFunctions.SupportsMigration(settings.From, settings.To))
        {
            Write("Unsupported migration. Use --from 0.4 --to 0.5.");
            return 1;
        }
        try
        {
            var plan = MigrationPlan.Read(settings.Host);
            var report = Upgrade04.Scan(plan, cancellationToken);
            var token = plan.Token(report);
            if (settings.Apply is { } confirmation)
            {
                if (confirmation != token || plan.Edits.Count == 0) throw MigrationPlan.Stale();
                cancellationToken.ThrowIfCancellationRequested();
                plan.Apply(settings.Host);
            }

            Write("Trulic 0.4 to 0.5");
            Write("JSON converters for unions with type cases have new names. C# requires explicit conversion into an alias.");
            foreach (var line in report) Write(line);
            if (settings.Apply is not null) Write($"Applied {plan.Edits.Count} safe edit(s).");
            else if (plan.Edits.Count == 0) Write("No safe edits. No files changed.");
            else Write($"No files changed. Repeat this command with --apply {token}");
            Write("Checks not run. Review the questions, update packages and run dotnet build and trulic compile.");
            Write("Compare evidence with trulic compare accepted/docs.json docs/generated/docs.json.");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Write($"Migration stopped. {ex.Message}");
            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return CompileCommand.CancelledExitCode;
        }
    }
}
