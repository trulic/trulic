using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Trulic.Cli.Commands;

public sealed class InitCommand : Command<InitCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-n|--name <NAME>")]
        [Description("Module name for the new project")]
        public string Name { get; init; } = "MyDomain";

        [CommandOption("-d|--dir <DIR>")]
        [Description("Target directory (defaults to current directory)")]
        public string Directory { get; init; } = ".";
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var targetDir = Path.GetFullPath(settings.Directory);
        Directory.CreateDirectory(targetDir);

        var domainDir = Path.Combine(targetDir, "domain");
        Directory.CreateDirectory(domainDir);

        var mainFile = Path.Combine(domainDir, $"{settings.Name}.trulic");
        if (File.Exists(mainFile))
        {
            AnsiConsole.MarkupLine($"[yellow]File already exists:[/] {mainFile}");
            return 1;
        }

        File.WriteAllText(mainFile, $$"""
            module {{settings.Name}}

            rationale {
              Define your domain rules here.
            }

            type Name: String
            """);

        // .trulic/ holds workspace-local tool state (proof cache, rename
        // manifest) that should never be committed.
        var gitignorePath = Path.Combine(targetDir, ".gitignore");
        const string trulicIgnoreEntry = ".trulic/";
        if (!File.Exists(gitignorePath))
        {
            File.WriteAllText(gitignorePath, trulicIgnoreEntry + System.Environment.NewLine);
        }
        else if (!File.ReadAllLines(gitignorePath).Any(l => l.Trim() == trulicIgnoreEntry))
        {
            // An existing .gitignore without a trailing newline would otherwise
            // get the entry glued onto its last line, corrupting both.
            var existing = File.ReadAllText(gitignorePath);
            var endsWithNewline = existing.Length == 0 ||
                existing[^1] is '\n' or '\r';
            var separator = endsWithNewline ? "" : System.Environment.NewLine;
            File.AppendAllText(gitignorePath, separator + trulicIgnoreEntry + System.Environment.NewLine);
        }

        AnsiConsole.MarkupLine($"[green]Initialized Trulic project:[/] {settings.Name}");
        AnsiConsole.MarkupLine($"  Created [blue]{Path.GetRelativePath(System.Environment.CurrentDirectory, mainFile)}[/]");
        AnsiConsole.MarkupLine("");
        AnsiConsole.MarkupLine("Next steps:");
        AnsiConsole.MarkupLine($"  trulic compile check --input {Path.GetRelativePath(System.Environment.CurrentDirectory, domainDir)}");
        AnsiConsole.MarkupLine($"  trulic compile run --input {Path.GetRelativePath(System.Environment.CurrentDirectory, domainDir)} --output ./Generated");

        return 0;
    }
}
