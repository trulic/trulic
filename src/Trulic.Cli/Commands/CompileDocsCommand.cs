using System.ComponentModel;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Cli.Commands;

/// <summary>
/// <c>trulic compile docs</c> — renders living documentation artifacts for every
/// <c>.trulic</c> file under <c>--input</c>. Output format is selected via
/// <c>--format</c> (<c>json</c>, <c>markdown</c>, or <c>all</c>; default
/// <c>all</c>). Mermaid state diagrams are embedded inline in the Markdown
/// output; pass <c>--include-mermaid</c> to additionally emit standalone
/// <c>.mmd</c> files alongside the primary format(s).
/// </summary>
public sealed class CompileDocsCommand : Command<CompileDocsCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-i|--input <DIR>")]
        [Description("Directory containing .trulic source files")]
        public required string InputDir { get; init; }

        [CommandOption("-o|--output <DIR>")]
        [Description("Directory for generated documentation artifacts")]
        public string OutputDir { get; init; } = "./docs-out";

        [CommandOption("-f|--format <FORMAT>")]
        [Description("Output format(s): json, markdown, or all (default: all)")]
        public string Format { get; init; } = "all";

        [CommandOption("--include-mermaid")]
        [Description("Also emit standalone .mmd state diagrams alongside the primary format(s)")]
        public bool IncludeMermaid { get; init; }

        [CommandOption("--deterministic")]
        [Description("Emit reproducible output: omit `generatedAt` from docs.json so regeneration produces identical bytes")]
        public bool Deterministic { get; init; }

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

        // Ordinal sort: filesystem enumeration order is not guaranteed across
        // platforms, which would otherwise produce noisy diffs in committed
        // docs/generated/ output when files are reordered on disk.
        var files = Directory.GetFiles(settings.InputDir, "*.trulic", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        if (files.Length == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No .trulic files found.[/]");
            return 0;
        }

        var emitJson = settings.Format.Equals("json", StringComparison.OrdinalIgnoreCase)
                       || settings.Format.Equals("all", StringComparison.OrdinalIgnoreCase);
        var emitMarkdown = settings.Format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
                           || settings.Format.Equals("all", StringComparison.OrdinalIgnoreCase);

        if (!emitJson && !emitMarkdown)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Unknown --format '{settings.Format}'. Expected one of: json, markdown, all.");
            return 1;
        }

        var sw = Stopwatch.StartNew();
        var parsedModules = new List<ModuleDecl>();
        var hasErrors = false;

        // Phase 1 — Parse
        foreach (var filePath in files)
        {
            var source = File.ReadAllText(filePath);
            var (module, diagnostics) = TrulicParser.TryParse(source);

            if (module is not null)
            {
                parsedModules.Add(module);
                if (settings.Verbose)
                    AnsiConsole.MarkupLine($"  [green]\u2713[/] {Path.GetFileName(filePath)}");
            }
            else
            {
                hasErrors = true;
                AnsiConsole.MarkupLine($"  [red]\u2717[/] {Path.GetFileName(filePath)}");
                foreach (var diag in diagnostics)
                    RenderDiagnostic(diag, Path.GetFileName(filePath));
            }
        }

        if (hasErrors)
        {
            AnsiConsole.MarkupLine("[red]Documentation aborted due to parse errors.[/]");
            return 1;
        }

        // Phase 2 — Analyze (whole-project, so cross-module references resolve)
        var result = SemanticAnalyzer.Analyze(parsedModules);
        foreach (var diag in result.Diagnostics)
        {
            RenderDiagnostic(diag);
            if (diag.Severity == DiagnosticSeverity.Error)
                hasErrors = true;
        }

        if (hasErrors)
        {
            AnsiConsole.MarkupLine("[red]Documentation aborted due to semantic errors.[/]");
            return 1;
        }

        Directory.CreateDirectory(settings.OutputDir);

        // Phase 3 — JSON (single file containing all modules; matches DocumentationJsonEmitter contract)
        var artifactCount = 0;
        if (emitJson)
        {
            var json = DocumentationJsonEmitter.Emit(
                parsedModules,
                result,
                omitTimestamp: settings.Deterministic);
            var jsonPath = Path.Combine(settings.OutputDir, "docs.json");
            File.WriteAllText(jsonPath, json);
            artifactCount++;
        }

        // Phase 4 — Markdown (one file per module)
        if (emitMarkdown)
        {
            foreach (var module in parsedModules)
            {
                var md = DocumentationMarkdownEmitter.Emit(module);
                var mdPath = Path.Combine(settings.OutputDir, module.Name + ".md");
                File.WriteAllText(mdPath, md);
                artifactCount++;
            }
        }

        // Phase 5 — Mermaid state diagrams (optional)
        if (settings.IncludeMermaid)
        {
            foreach (var module in parsedModules)
            {
                var unions = module.Declarations.OfType<UnionDecl>().ToList();
                var fallbackUnion = unions.FirstOrDefault()
                    ?? new UnionDecl("__unknown__", Array.Empty<string>(), Array.Empty<UnionVariant>(), null, module.Location);

                foreach (var shape in module.Declarations.OfType<ShapeDecl>())
                {
                    if (shape.Transitions is null) continue;
                    var mermaid = MermaidEmitter.Emit(shape, fallbackUnion);
                    if (string.IsNullOrWhiteSpace(mermaid)) continue;
                    var path = Path.Combine(settings.OutputDir, $"{module.Name}.{shape.Name}.mmd");
                    File.WriteAllText(path, mermaid);
                    artifactCount++;
                }

                foreach (var entity in module.Declarations.OfType<EntityDecl>())
                {
                    if (entity.Transitions is null) continue;
                    var mermaid = MermaidEmitter.Emit(entity, fallbackUnion);
                    if (string.IsNullOrWhiteSpace(mermaid)) continue;
                    var path = Path.Combine(settings.OutputDir, $"{module.Name}.{entity.Name}.mmd");
                    File.WriteAllText(path, mermaid);
                    artifactCount++;
                }
            }
        }

        sw.Stop();

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Metric");
        table.AddColumn(new TableColumn("Value").RightAligned());
        table.AddRow("Source files", $"{files.Length}");
        table.AddRow("Modules parsed", $"{parsedModules.Count}");
        table.AddRow("Artifacts written", $"{artifactCount}");
        table.AddRow("Output directory", settings.OutputDir);
        table.AddRow("Time", $"{sw.ElapsedMilliseconds}ms");

        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine("[green]Documentation complete.[/]");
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
