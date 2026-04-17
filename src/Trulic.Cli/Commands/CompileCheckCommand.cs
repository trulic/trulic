using System.ComponentModel;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Cli.Commands;

public sealed class CompileCheckCommand : Command<CompileCheckCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-i|--input <DIR>")]
        [Description("Directory containing .trulic source files")]
        public required string InputDir { get; init; }

        [CommandOption("--config <PATH>")]
        [Description("Path to trulic.json project config (default: auto-discovered from --input)")]
        public string? ConfigPath { get; init; }

        [CommandOption("-v|--verbose")]
        [Description("Show detailed output including parsed module info")]
        public bool Verbose { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (!Directory.Exists(settings.InputDir))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Input directory not found: [yellow]{settings.InputDir}[/]");
            return 1;
        }

        var files = Directory.GetFiles(settings.InputDir, "*.trulic", SearchOption.AllDirectories);
        if (files.Length == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No .trulic files found.[/]");
            return 0;
        }

        // Load config
        var (config, configDiagnostics) = settings.ConfigPath is not null
            ? TrulicProjectConfigLoader.Load(settings.ConfigPath)
            : TrulicProjectConfigLoader.Discover(settings.InputDir);

        foreach (var diag in configDiagnostics)
            RenderDiagnostic(diag);

        var sw = Stopwatch.StartNew();
        var parsedModules = new List<ModuleDecl>();
        var errorCount = 0;
        var warningCount = 0;

        // Parse
        foreach (var filePath in files)
        {
            var fileName = Path.GetFileName(filePath);
            var source = File.ReadAllText(filePath);
            var (module, diagnostics) = TrulicParser.TryParse(source);

            if (module is not null)
            {
                parsedModules.Add(module);
                if (settings.Verbose)
                {
                    var declCount = module.Declarations.Count;
                    AnsiConsole.MarkupLine($"  [green]\u2713[/] {fileName} ({declCount} declarations)");
                }
            }
            else
            {
                errorCount++;
                AnsiConsole.MarkupLine($"  [red]\u2717[/] {fileName}");
                foreach (var diag in diagnostics)
                    AnsiConsole.MarkupLine($"    [red]ERR {diag.Code}[/] ({diag.Location.Line},{diag.Location.Column}): {Markup.Escape(diag.Message)}");
            }
        }

        if (errorCount > 0)
        {
            AnsiConsole.MarkupLine($"[red]{errorCount} file(s) failed to parse.[/]");
            return 1;
        }

        // Analyze
        var result = SemanticAnalyzer.Analyze(parsedModules);
        var effectiveDiagnostics = TrulicProjectConfigLoader.ApplyOverrides(result.Diagnostics, config);

        foreach (var diag in effectiveDiagnostics)
        {
            var (color, prefix) = diag.Severity switch
            {
                DiagnosticSeverity.Error => ("red", "ERR"),
                DiagnosticSeverity.Warning => ("yellow", "WRN"),
                _ => ("blue", "INF")
            };

            AnsiConsole.MarkupLine($"  [{color}]{prefix} {diag.Code}[/] ({diag.Location.Line},{diag.Location.Column}): {Markup.Escape(diag.Message)}");

            if (diag.Severity == DiagnosticSeverity.Error) errorCount++;
            if (diag.Severity == DiagnosticSeverity.Warning) warningCount++;
        }

        sw.Stop();

        if (errorCount > 0)
        {
            AnsiConsole.MarkupLine($"[red]Check failed:[/] {errorCount} error(s), {warningCount} warning(s) in {sw.ElapsedMilliseconds}ms.");
            return 1;
        }

        AnsiConsole.MarkupLine($"[green]Check passed:[/] {files.Length} file(s), {warningCount} warning(s) in {sw.ElapsedMilliseconds}ms.");
        return 0;
    }

    private static void RenderDiagnostic(Diagnostic diag, string? fileName = null)
    {
        var (color, prefix) = diag.Severity switch
        {
            DiagnosticSeverity.Error => ("red", "ERR"),
            DiagnosticSeverity.Warning => ("yellow", "WRN"),
            _ => ("blue", "INF")
        };

        var location = fileName is not null
            ? $"{fileName}({diag.Location.Line},{diag.Location.Column})"
            : $"({diag.Location.Line},{diag.Location.Column})";

        AnsiConsole.MarkupLine($"  [{color}]{prefix} {diag.Code}[/] {location}: {Markup.Escape(diag.Message)}");
    }
}
