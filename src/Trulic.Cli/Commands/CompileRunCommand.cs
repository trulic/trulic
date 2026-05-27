using System.ComponentModel;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

namespace Trulic.Cli.Commands;

public sealed class CompileRunCommand : Command<CompileRunCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-i|--input <DIR>")]
        [Description("Directory containing .trulic source files")]
        public required string InputDir { get; init; }

        [CommandOption("-o|--output <DIR>")]
        [Description("Directory for generated C# source files")]
        public string OutputDir { get; init; } = "./Generated";

        [CommandOption("-t|--tests <DIR>")]
        [Description("Directory for generated xUnit test files")]
        public string? TestsDir { get; init; }

        [CommandOption("--config <PATH>")]
        [Description("Path to trulic.json project config (default: auto-discovered from --input)")]
        public string? ConfigPath { get; init; }

        [CommandOption("--no-emit")]
        [Description("Run analysis but skip code generation")]
        public bool NoEmit { get; init; }

        [CommandOption("-v|--verbose")]
        [Description("Show detailed output")]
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
        var hasErrors = false;

        // Phase 1: Parse
        AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .Start($"Parsing {files.Length} file(s)...", ctx =>
            {
                foreach (var filePath in files)
                {
                    var fileName = Path.GetFileName(filePath);
                    ctx.Status($"Parsing [blue]{fileName}[/]...");

                    var source = File.ReadAllText(filePath);
                    var (module, diagnostics) = TrulicParser.TryParse(source);

                    if (module is not null)
                    {
                        parsedModules.Add(module);
                        if (settings.Verbose)
                            AnsiConsole.MarkupLine($"  [green]\u2713[/] {fileName}");
                    }
                    else
                    {
                        hasErrors = true;
                        AnsiConsole.MarkupLine($"  [red]\u2717[/] {fileName}");
                        foreach (var diag in diagnostics)
                            RenderDiagnostic(diag, fileName);
                    }
                }
            });

        if (hasErrors)
        {
            AnsiConsole.MarkupLine("[red]Compilation aborted due to parse errors.[/]");
            return 1;
        }

        // Phase 2: Analyze
        AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .Start("Analyzing...", _ =>
            {
                var result = SemanticAnalyzer.Analyze(parsedModules);
                var effectiveDiagnostics = TrulicProjectConfigLoader.ApplyOverrides(result.Diagnostics, config);

                foreach (var diag in effectiveDiagnostics)
                {
                    RenderDiagnostic(diag);
                    if (diag.Severity == DiagnosticSeverity.Error)
                        hasErrors = true;
                }
            });

        if (hasErrors)
        {
            AnsiConsole.MarkupLine("[red]Compilation aborted due to semantic errors.[/]");
            return 1;
        }

        if (settings.NoEmit)
        {
            sw.Stop();
            AnsiConsole.MarkupLine($"[green]Analysis passed[/] in {sw.ElapsedMilliseconds}ms.");
            return 0;
        }

        // Phase 3: Emit
        var codeCount = 0;
        var testCount = 0;

        Directory.CreateDirectory(settings.OutputDir);

        // Precompute the module lookup and event-union name set once so the
        // per-module Emit calls don't rebuild them (avoids O(N²) cost over
        // the full module set).
        var moduleLookup = CSharpEmitter.BuildModuleLookup(parsedModules);
        var eventUnionNames = CSharpEmitter.BuildEventUnionNames(parsedModules);
        foreach (var module in parsedModules)
        {
            foreach (var (hintName, sourceText) in CSharpEmitter.Emit(module, parsedModules, moduleLookup, eventUnionNames))
            {
                var path = Path.Combine(settings.OutputDir, hintName);
                File.WriteAllText(path, sourceText);
                codeCount++;
            }
        }

        // Phase 4: Emit tests
        var testsDir = settings.TestsDir ?? Path.Combine(settings.OutputDir, "Tests");
        Directory.CreateDirectory(testsDir);

        foreach (var module in parsedModules)
        {
            foreach (var (hintName, sourceText) in XUnitTestEmitter.Emit(module, parsedModules))
            {
                var path = Path.Combine(testsDir, hintName);
                File.WriteAllText(path, sourceText);
                testCount++;
            }
        }

        sw.Stop();

        // Summary
        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Metric");
        table.AddColumn(new TableColumn("Value").RightAligned());
        table.AddRow("Source files", $"{files.Length}");
        table.AddRow("Modules parsed", $"{parsedModules.Count}");
        table.AddRow("C# files emitted", $"{codeCount}");
        table.AddRow("Test files emitted", $"{testCount}");
        table.AddRow("Time", $"{sw.ElapsedMilliseconds}ms");

        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine("[green]Compilation complete.[/]");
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
