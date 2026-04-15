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
            AnsiConsole.MarkupLine($"[red]Error:[/] Input directory not found: [yellow]{Markup.Escape(settings.InputDir)}[/]");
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
            AnsiConsole.MarkupLine($"[red]Error:[/] Unknown --format '{Markup.Escape(settings.Format)}'. Expected one of: json, markdown, all.");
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

            var fileName = Path.GetFileName(filePath);

            if (module is not null)
            {
                parsedModules.Add(module);
                if (settings.Verbose)
                    // File names may contain '[' / ']', which Spectre would
                    // treat as markup. Always escape before interpolating.
                    AnsiConsole.MarkupLine($"  [green]\u2713[/] {Markup.Escape(fileName)}");
            }
            else
            {
                hasErrors = true;
                AnsiConsole.MarkupLine($"  [red]\u2717[/] {Markup.Escape(fileName)}");
                foreach (var diag in diagnostics)
                    RenderDiagnostic(diag, fileName);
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

        // Track every file we write this run. At the end, we compare this
        // against the manifest from the previous run so we can delete files
        // that were emitted before but are no longer produced (e.g. a module
        // was renamed or deleted). Crucially, we only delete files recorded
        // in a prior manifest — files the user places in the output directory
        // (README.md, notes, etc.) are never tracked and therefore never
        // deleted. Paths are stored absolute and compared ordinally.
        var writtenPaths = new HashSet<string>(StringComparer.Ordinal);
        var manifestPath = Path.Combine(settings.OutputDir, ".trulic-docs-manifest");
        var previousManifest = ReadManifest(manifestPath, settings.OutputDir);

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
            writtenPaths.Add(Path.GetFullPath(jsonPath));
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
                writtenPaths.Add(Path.GetFullPath(mdPath));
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
                    writtenPaths.Add(Path.GetFullPath(path));
                    artifactCount++;
                }

                foreach (var entity in module.Declarations.OfType<EntityDecl>())
                {
                    if (entity.Transitions is null) continue;
                    var mermaid = MermaidEmitter.Emit(entity, fallbackUnion);
                    if (string.IsNullOrWhiteSpace(mermaid)) continue;
                    var path = Path.Combine(settings.OutputDir, $"{module.Name}.{entity.Name}.mmd");
                    File.WriteAllText(path, mermaid);
                    writtenPaths.Add(Path.GetFullPath(path));
                    artifactCount++;
                }
            }
        }

        // Phase 6 — Stale output cleanup (manifest-based, loss-safe).
        // Only files recorded in the previous run's manifest are eligible for
        // deletion. Any file the user places in the output directory that was
        // never emitted by this command stays untouched — even `.md` files
        // like a hand-authored README.md.
        var staleCount = CleanupStaleFiles(settings.OutputDir, previousManifest, writtenPaths, settings.Verbose);

        // Always refresh the manifest, even if nothing was stale, so a future
        // run can diff against an accurate baseline. Paths are stored relative
        // to the output directory so the manifest can be committed alongside
        // `docs/generated/` without leaking absolute checkout paths.
        WriteManifest(manifestPath, settings.OutputDir, writtenPaths);

        sw.Stop();

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Metric");
        table.AddColumn(new TableColumn("Value").RightAligned());
        table.AddRow("Source files", $"{files.Length}");
        table.AddRow("Modules parsed", $"{parsedModules.Count}");
        table.AddRow("Artifacts written", $"{artifactCount}");
        table.AddRow("Stale files removed", $"{staleCount}");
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

        // File names and diagnostic messages can legally contain characters
        // that Spectre.Console treats as markup (`[`, `]`). Escape both before
        // interpolating into the MarkupLine template.
        var location = fileName is not null
            ? $"{Markup.Escape(fileName)}({diag.Location.Line},{diag.Location.Column})"
            : $"({diag.Location.Line},{diag.Location.Column})";

        AnsiConsole.MarkupLine($"  [{color}]{prefix} {diag.Code}[/] {location}: {Markup.Escape(diag.Message)}");
    }

    /// <summary>
    /// Reads the manifest from a previous run and returns the recorded
    /// file paths resolved relative to <paramref name="outputDir"/>. Returns
    /// an empty set if the manifest doesn't exist or can't be read — treat
    /// those cases as "no prior state, nothing to clean up". Paths in the
    /// manifest file are stored relative to the output directory so the
    /// manifest can be committed alongside <c>docs/generated/</c> without
    /// leaking absolute checkout paths.
    /// </summary>
    internal static HashSet<string> ReadManifest(string manifestPath, string outputDir)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (!File.Exists(manifestPath))
            return result;
        try
        {
            foreach (var line in File.ReadAllLines(manifestPath))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;
                var resolved = Path.IsPathRooted(trimmed)
                    ? trimmed
                    : Path.Combine(outputDir, trimmed);
                result.Add(Path.GetFullPath(resolved));
            }
        }
        catch (IOException)
        {
            // Corrupt / unreadable manifest — silently fall back to no prior
            // state. Worst case is a stale file remains until the next run.
        }
        return result;
    }

    /// <summary>
    /// Writes the current run's written-paths set to disk so the next run
    /// knows what to diff against. Paths are stored relative to
    /// <paramref name="outputDir"/> and sorted ordinally for stable output.
    /// </summary>
    internal static void WriteManifest(string manifestPath, string outputDir, IEnumerable<string> writtenPaths)
    {
        var baseDir = Path.GetFullPath(outputDir);
        var sorted = writtenPaths
            .Select(p => ToRelative(baseDir, Path.GetFullPath(p)))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        File.WriteAllLines(manifestPath, sorted);
    }

    /// <summary>
    /// Returns <paramref name="fullPath"/> rewritten relative to
    /// <paramref name="baseDir"/>, always using forward slashes so the
    /// resulting manifest lines are identical on Windows and Unix.
    /// </summary>
    private static string ToRelative(string baseDir, string fullPath)
    {
        var relative = Path.GetRelativePath(baseDir, fullPath);
        return relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>
    /// Deletes every path that appeared in the previous manifest but was not
    /// written during the current run. Returns the number of files deleted.
    /// Exposed as <c>internal</c> so tests can exercise the cleanup logic
    /// without constructing a full <see cref="CommandContext"/>.
    /// </summary>
    internal static int CleanupStaleFiles(
        string outputDir,
        HashSet<string> previousManifest,
        HashSet<string> currentWrittenPaths,
        bool verbose)
    {
        _ = outputDir; // Reserved for future sandbox checks ensuring stale paths live under the output dir.
        var staleCount = 0;
        foreach (var path in previousManifest)
        {
            if (currentWrittenPaths.Contains(path)) continue;
            if (!File.Exists(path)) continue;
            try
            {
                File.Delete(path);
                staleCount++;
                if (verbose)
                    AnsiConsole.MarkupLine($"  [yellow]removed stale[/] {Markup.Escape(Path.GetFileName(path))}");
            }
            catch (IOException ex)
            {
                AnsiConsole.MarkupLine($"  [red]could not delete stale[/] {Markup.Escape(Path.GetFileName(path))}: {Markup.Escape(ex.Message)}");
            }
        }
        return staleCount;
    }
}
