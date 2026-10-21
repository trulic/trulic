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
        [CommandOption("--check")]
        [Description("Exit 1 if any file would change; print the list and write nothing")]
        public bool Check { get; init; }

        [CommandOption("--stdout")]
        [Description("Write formatted output to stdout instead of rewriting files")]
        public bool Stdout { get; init; }

        [CommandOption("--allow-empty")]
        [Description("With --check, exit 0 when the system holds no .trulic file (without it, an empty system fails the check)")]
        public bool AllowEmpty { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (settings.Check && settings.Stdout)
        {
            AnsiConsole.MarkupLine("[red]Error:[/] [yellow]--check[/] and [yellow]--stdout[/] are mutually exclusive: one verifies without writing, the other streams formatted output.");
            return 1;
        }

        // In --stdout mode stdout is the formatted payload, so every other
        // line goes to stderr: a consumer piping stdout back into the file
        // must not get `WRN TRULIC4002 …` injected into the source (#481).
        void Notice(string markup)
        {
            if (settings.Stdout) Console.Error.WriteLine(Markup.Remove(markup));
            else AnsiConsole.MarkupLine(markup);
        }

        if (CommandInput.FindSystem(out var noRoot, Notice) is not { } system)
            return noRoot;

        // Surface config-load problems rather than silently using fallback
        // defaults — an invalid formatting value would otherwise rewrite files
        // with the wrong line width / indent style without warning.
        foreach (var diag in system.Diagnostics)
        {
            var tag = diag.Severity == DiagnosticSeverity.Error ? "ERR" : "WRN";
            var color = diag.Severity == DiagnosticSeverity.Error ? "red" : "yellow";
            Notice($"  [{color}]{tag} {diag.Code}[/]: {Markup.Escape(diag.Message)}");
        }
        if (system.HasErrors)
        {
            Notice("[red]Error:[/] invalid trulic.json; not formatting.");
            return 1;
        }

        var config = system.Config;
        var files = system.Sources;
        if (files.Count == 0)
        {
            // --check is a gate, so an empty system refuses there: a green
            // format check over an emptied or wrongly excluded tree proves
            // nothing. Rewriting nothing is not a gate result, so the other
            // two modes keep their notice and exit 0.
            if (settings.Check)
            {
                CommandInput.StopsOnNoSources(0, system.Directory, settings.AllowEmpty, out var emptyExit);
                return emptyExit;
            }

            Notice("[yellow]No .trulic files found.[/]");
            return 0;
        }

        if (settings.Stdout && files.Count > 1)
        {
            // Concatenating multiple files to stdout yields an ambiguous,
            // unparseable stream; --stdout is for piping a single file (LSP).
            Notice($"[red]Error:[/] [yellow]--stdout[/] needs a system with a single .trulic file; found {files.Count}. Format in place instead.");
            return 1;
        }

        var options = config.Formatting ?? FormattingOptions.Default;

        var changed = 0;
        var rewritten = 0;

        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Relative to the root so nested files with the same leaf name
            // (a/M.trulic vs b/M.trulic) stay distinguishable in the output.
            var fileName = Path.GetRelativePath(system.Directory, filePath);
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
                AnsiConsole.MarkupLine($"[red]{changed} file(s) need formatting.[/] Run [yellow]compile format[/].");
                return 1;
            }
            AnsiConsole.MarkupLine($"[green]All {files.Count} file(s) are formatted.[/]");
            return 0;
        }

        AnsiConsole.MarkupLine(rewritten == 0
            ? $"[green]All {files.Count} file(s) already formatted.[/]"
            : $"[green]Formatted {rewritten} of {files.Count} file(s).[/]");
        return 0;
    }
}
