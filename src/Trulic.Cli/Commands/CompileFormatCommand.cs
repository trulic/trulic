using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;

namespace Trulic.Cli.Commands;

/// <summary>
/// <c>compile format</c> — rewrites <c>.trulic</c> sources into Trulic's
/// canonical format (#217). In-place by default; <c>--check</c> reports
/// divergence without writing; <c>--stdout</c> streams the result. Parse errors
/// bail: the diagnostic is printed and nothing is rewritten.
/// </summary>
public sealed class CompileFormatCommand : Command<CompileFormatCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-i|--input <DIR>")]
        [Description("Directory containing .trulic source files")]
        public required string InputDir { get; init; }

        [CommandOption("--config <PATH>")]
        [Description("Path to trulic.json project config (default: auto-discovered from --input)")]
        public string? ConfigPath { get; init; }

        [CommandOption("--check")]
        [Description("Exit 1 if any file would change; print the list and write nothing")]
        public bool Check { get; init; }

        [CommandOption("--stdout")]
        [Description("Write formatted output to stdout instead of rewriting files")]
        public bool Stdout { get; init; }

        [CommandOption("--allow-empty")]
        [Description("With --check, exit 0 when the input directory holds no .trulic file (without it, an empty tree fails the check)")]
        public bool AllowEmpty { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (settings.Check && settings.Stdout)
        {
            AnsiConsole.MarkupLine("[red]Error:[/] [yellow]--check[/] and [yellow]--stdout[/] are mutually exclusive: one verifies without writing, the other streams formatted output.");
            return 1;
        }

        if (CommandInput.IsInvalid(settings.InputDir, out var badInput))
            return badInput;

        var files = Directory.GetFiles(settings.InputDir, "*.trulic", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        if (files.Length == 0)
        {
            // --check is a gate, so an empty tree refuses there: a green
            // format check over a renamed or emptied directory proves
            // nothing. Rewriting nothing is not a gate result, so the other
            // two modes keep their notice and exit 0.
            if (settings.Check)
            {
                CommandInput.StopsOnNoSources(0, settings.InputDir, settings.AllowEmpty, out var emptyExit);
                return emptyExit;
            }

            // In --stdout mode stdout is the formatted payload and this run
            // exits 0, so the notice must not leak into a consumer's pipe.
            if (settings.Stdout)
                Console.Error.WriteLine("No .trulic files found.");
            else
                AnsiConsole.MarkupLine("[yellow]No .trulic files found.[/]");
            return 0;
        }

        if (settings.Stdout && files.Length > 1)
        {
            // Concatenating multiple files to stdout yields an ambiguous,
            // unparseable stream; --stdout is for piping a single file (LSP).
            AnsiConsole.MarkupLine($"[red]Error:[/] [yellow]--stdout[/] needs a single .trulic file under [yellow]--input[/]; found {files.Length}. Point [yellow]--input[/] at one file's directory, or format in place.");
            return 1;
        }

        var (config, configDiagnostics) = settings.ConfigPath is not null
            ? TrulicProjectConfigLoader.Load(settings.ConfigPath)
            : TrulicProjectConfigLoader.Discover(settings.InputDir);

        // Surface config-load problems rather than silently using fallback
        // defaults — an invalid formatting value would otherwise rewrite files
        // with the wrong line width / indent style without warning. In --stdout
        // mode the formatted source is the stdout payload, so diagnostics go to
        // stderr instead: a consumer piping stdout back into the file must not
        // get `WRN TRULIC4002 …` injected into the source (#481).
        var configError = false;
        foreach (var diag in configDiagnostics)
        {
            var tag = diag.Severity == DiagnosticSeverity.Error ? "ERR" : "WRN";
            if (settings.Stdout)
            {
                Console.Error.WriteLine($"  {tag} {diag.Code}: {diag.Message}");
            }
            else
            {
                var color = diag.Severity == DiagnosticSeverity.Error ? "red" : "yellow";
                AnsiConsole.MarkupLine($"  [{color}]{tag} {diag.Code}[/]: {Markup.Escape(diag.Message)}");
            }
            if (diag.Severity == DiagnosticSeverity.Error)
                configError = true;
        }
        if (configError)
        {
            AnsiConsole.MarkupLine("[red]Error:[/] invalid trulic.json; not formatting.");
            return 1;
        }

        var options = config.Formatting ?? FormattingOptions.Default;

        var changed = 0;
        var rewritten = 0;

        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Relative to the input dir so nested files with the same leaf name
            // (a/M.trulic vs b/M.trulic) stay distinguishable in the output.
            var fileName = Path.GetRelativePath(settings.InputDir, filePath);
            var source = File.ReadAllText(filePath);

            var result = Formatter.Format(source, options);
            if (result.Output is null)
            {
                AnsiConsole.MarkupLine($"  [red]✗[/] {Markup.Escape(fileName)} (cannot format)");
                DiagnosticOutput.WriteParseDiagnostics(result.Diagnostics, source, fileName);
                return 1; // parse errors bail — no partial formatting
            }

            if (settings.Stdout)
            {
                System.Console.Out.Write(result.Output);
                continue;
            }

            if (result.Output == source)
                continue;

            changed++;
            if (settings.Check)
            {
                AnsiConsole.MarkupLine($"  [yellow]would reformat[/] {Markup.Escape(fileName)}");
            }
            else
            {
                File.WriteAllText(filePath, result.Output);
                rewritten++;
                AnsiConsole.MarkupLine($"  [green]formatted[/] {Markup.Escape(fileName)}");
            }
        }

        if (settings.Stdout)
            return 0;

        if (settings.Check)
        {
            if (changed > 0)
            {
                AnsiConsole.MarkupLine($"[red]{changed} file(s) need formatting.[/] Run [yellow]compile format --input {Markup.Escape(settings.InputDir)}[/].");
                return 1;
            }
            AnsiConsole.MarkupLine($"[green]All {files.Length} file(s) are formatted.[/]");
            return 0;
        }

        AnsiConsole.MarkupLine(rewritten == 0
            ? $"[green]All {files.Length} file(s) already formatted.[/]"
            : $"[green]Formatted {rewritten} of {files.Length} file(s).[/]");
        return 0;
    }
}
