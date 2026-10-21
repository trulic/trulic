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
using Trulic.Verification;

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
        [Description("Directory for generated documentation artifacts. The directory is owned by the tool: each run overwrites the files it generates there, README.md included, and deletes the ones a previous run generated and this one no longer does")]
        public string OutputDir { get; init; } = "./docs-out";

        [CommandOption("-f|--format <FORMAT>")]
        [Description("Output format(s): json, markdown, or all (default: all)")]
        public string Format { get; init; } = "all";

        [CommandOption("--include-mermaid")]
        [Description("Also emit standalone .mmd state diagrams alongside the primary format(s)")]
        public bool IncludeMermaid { get; init; }

        [CommandOption("--config <PATH>")]
        [Description("Path to trulic.json project config (default: auto-discovered from --input)")]
        public string? ConfigPath { get; init; }

        [CommandOption("--deterministic")]
        [Description("Emit reproducible output: omit `generatedAt` from docs.json so regeneration produces identical bytes")]
        public bool Deterministic { get; init; }

        [CommandOption("--no-verification-status")]
        [Description("Skip verification when generating docs. By default `compile docs` runs verification and annotates each verify row and forall claim with its outcome (verified/proven/sampled/failed/refused/unverified) so docs never present a refused or unverified claim as established behavior; pass this to generate AST-only docs without running verification")]
        public bool NoVerificationStatus { get; init; }

        [CommandOption("-v|--verbose")]
        [Description("Show detailed output")]
        public bool Verbose { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (CommandInput.IsInvalid(settings.InputDir, out var badInput))
            return badInput;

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

        // Load config
        var (config, configDiagnostics) = settings.ConfigPath is not null
            ? TrulicProjectConfigLoader.Load(settings.ConfigPath)
            : TrulicProjectConfigLoader.Discover(settings.InputDir);

        // Config error-diagnostics gate the exit code (#479): a malformed
        // trulic.json means overrides/namespace_prefix never applied, so docs
        // would be generated under the wrong settings. Fail rather than exit 0.
        var configHasError = false;
        foreach (var diag in configDiagnostics)
        {
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null);
            if (diag.Severity == DiagnosticSeverity.Error)
                configHasError = true;
        }
        if (configHasError)
        {
            AnsiConsole.MarkupLine("[red]Error:[/] invalid trulic.json; aborting docs.");
            return 1;
        }

        var sw = Stopwatch.StartNew();
        var parsedModules = new List<ModuleDecl>();
        // Map each module to its file so semantic diagnostics render with the
        // owning file rather than a bare (line,col) that is ambiguous across a
        // multi-file project (diagnostic locations carry no file identity).
        var moduleFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var relativeNames = new List<string>();
        var absolutePaths = new List<string>();
        var hasErrors = false;

        var configFilePath = settings.ConfigPath ?? TrulicProjectConfigLoader.FindConfigFile(settings.InputDir);
        var configDirectory = configFilePath is not null ? Path.GetDirectoryName(configFilePath) : null;

        // Phase 1 — Parse
        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = File.ReadAllText(filePath);
            var (module, diagnostics) = TrulicParser.TryParse(source);

            // Relative to the input dir so same-leaf-name files in different
            // subdirectories stay distinguishable in diagnostics (#481).
            var fileName = Path.GetRelativePath(settings.InputDir, filePath);

            if (module is not null)
            {
                parsedModules.Add(module);
                relativeNames.Add(fileName);
                absolutePaths.Add(Path.GetFullPath(filePath));
                if (settings.Verbose)
                    // File names may contain '[' / ']', which Spectre would
                    // treat as markup. Always escape before interpolating.
                    AnsiConsole.MarkupLine($"  [green]\u2713[/] {Markup.Escape(fileName)}");
            }
            else
            {
                hasErrors = true;
                AnsiConsole.MarkupLine($"  [red]\u2717[/] {Markup.Escape(fileName)}");
                DiagnosticOutput.WriteParseDiagnostics(diagnostics, source, fileName);
            }
        }

        if (hasErrors)
        {
            AnsiConsole.MarkupLine("[red]Documentation aborted due to parse errors.[/]");
            return 1;
        }

        // Phase 2 — Analyze (whole-project, so cross-module references resolve).
        // Docs are emitted from the resolved identities (folder mode rewrites
        // names, ADR-0014), so consume result.Modules downstream.
        var result = SemanticAnalyzer.Analyze(parsedModules, config, absolutePaths, configDirectory);
        parsedModules = result.Modules.ToList();
        for (var i = 0; i < parsedModules.Count && i < relativeNames.Count; i++)
            moduleFiles[parsedModules[i].Name] = relativeNames[i];
        var effectiveDiagnostics = TrulicProjectConfigLoader.ApplyOverrides(result.ModuleDiagnostics, config);
        foreach (var moduleDiag in effectiveDiagnostics)
        {
            var diag = moduleDiag.Diagnostic;
            var fileName = moduleDiag.ModuleName is not null
                && moduleFiles.TryGetValue(moduleDiag.ModuleName, out var f) ? f : null;
            DiagnosticOutput.WriteDiagnosticLine(diag, fileName);
            if (diag.Severity == DiagnosticSeverity.Error)
                hasErrors = true;
        }

        if (hasErrors)
        {
            AnsiConsole.MarkupLine("[red]Documentation aborted due to semantic errors.[/]");
            return 1;
        }

        Directory.CreateDirectory(settings.OutputDir);

        // Run verification and thread each claim's outcome into the emitters by
        // default (#407): a refused proof — warning-level, exit 0 — would
        // otherwise render identically to a verified one, contradicting "Refuse
        // Rather Than Pretend". `--no-verification-status` opts out to AST-only
        // docs (no Z3, no annotation), leaving verificationStatus null.
        IReadOnlyDictionary<string, string>? verificationStatus = null;
        // The same rows folded one altitude up — module name to worst badge —
        // for the index page's Status column (#787). Null under
        // --no-verification-status, which DocumentationMarkdownEmitter.EmitIndex
        // renders as no column at all.
        IReadOnlyDictionary<string, string?>? moduleStatus = null;
        if (!settings.NoVerificationStatus)
        {
            var run = VerifyRunner.Run(
                settings.InputDir,
                cacheRoot: config?.Verify?.CollectProofEvidence == true ? settings.InputDir : null,
                config: config,
                cancellationToken: cancellationToken);
            verificationStatus = DocClaimStatusMap.Build(parsedModules, run.Results);
            moduleStatus = DocClaimStatusMap.BuildModuleRollup(parsedModules, run.Results);
        }

        // Track every file we write this run. At the end, we compare this
        // against the manifest from the previous run so we can delete files
        // that were emitted before but are no longer produced (e.g. a module
        // was renamed or deleted). Crucially, we only delete files recorded
        // in a prior manifest — a file this run did not generate and no prior
        // manifest records is never tracked and therefore never deleted.
        // Paths are stored absolute and compared via the
        // platform-aware comparer exposed by DocumentationManifest so matches
        // between this run's writtenPaths and the previous manifest work
        // reliably on Windows / macOS (case-insensitive) and Linux
        // (case-sensitive).
        var writtenPaths = new HashSet<string>(DocumentationManifest.PathComparer);
        var manifestPath = Path.Combine(settings.OutputDir, DocumentationManifest.FileName);
        var previousManifest = DocumentationManifest.Read(manifestPath, settings.OutputDir);

        // Phase 3 — JSON (single file containing all modules; matches DocumentationJsonEmitter contract)
        var artifactCount = 0;
        if (emitJson)
        {
            var json = DocumentationJsonEmitter.Emit(
                parsedModules,
                result,
                omitTimestamp: settings.Deterministic,
                config: config,
                verificationStatus: verificationStatus);
            var jsonPath = Path.Combine(settings.OutputDir, "docs.json");
            File.WriteAllText(jsonPath, json);
            writtenPaths.Add(Path.GetFullPath(jsonPath));
            artifactCount++;
        }

        // Phase 4 — Markdown (one file per module, plus top-level
        // REQUIREMENTS.md and GOVERNANCE.md when the corresponding
        // derived views have at least one entry, then README.md indexing
        // whatever this run wrote)
        if (emitMarkdown)
        {
            // One taint analysis over the whole set so cross-module extern
            // reach resolves for every module's `reachesExtern` rendering (#280).
            var externTaint = ExternTaintAnalyzer.Analyze(parsedModules);
            foreach (var module in parsedModules)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var md = DocumentationMarkdownEmitter.Emit(module, config, externTaint, out var mdDiagnostics, verificationStatus, parsedModules);
                foreach (var diag in mdDiagnostics)
                    DiagnosticOutput.WriteDiagnosticLine(diag, moduleFiles.GetValueOrDefault(module.Name));
                var mdPath = Path.Combine(settings.OutputDir, module.Name + ".md");
                File.WriteAllText(mdPath, md);
                writtenPaths.Add(Path.GetFullPath(mdPath));
                artifactCount++;
            }

            var requirements = DocumentationMarkdownEmitter.EmitRequirements(parsedModules, config);
            if (requirements is not null)
            {
                var reqPath = Path.Combine(settings.OutputDir, "REQUIREMENTS.md");
                File.WriteAllText(reqPath, requirements);
                writtenPaths.Add(Path.GetFullPath(reqPath));
                artifactCount++;
            }

            var governance = DocumentationMarkdownEmitter.EmitTagGovernance(parsedModules);
            if (governance is not null)
            {
                var govPath = Path.Combine(settings.OutputDir, "GOVERNANCE.md");
                File.WriteAllText(govPath, governance);
                writtenPaths.Add(Path.GetFullPath(govPath));
                artifactCount++;
            }

            // Written last so it can link exactly the derived views this run
            // produced. README.md rather than index.md because a directory
            // view renders the former and ignores the latter, and an entry
            // point nothing renders is no entry point (#787). An existing
            // README.md here is overwritten, like every other file the tool
            // generates in its own output directory.
            var index = DocumentationMarkdownEmitter.EmitIndex(
                parsedModules,
                hasRequirements: requirements is not null,
                hasGovernance: governance is not null,
                moduleStatus: moduleStatus,
                config: config);
            var indexPath = Path.Combine(settings.OutputDir, "README.md");
            File.WriteAllText(indexPath, index);
            writtenPaths.Add(Path.GetFullPath(indexPath));
            artifactCount++;
        }

        // Phase 5 — Mermaid state diagrams (optional)
        if (settings.IncludeMermaid)
        {
            foreach (var module in parsedModules)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var unions = module.Declarations.OfType<UnionDecl>().ToList();

                foreach (var shape in module.Declarations.OfType<ShapeDecl>())
                {
                    if (shape.Transitions is null) continue;
                    var statusUnion = MermaidEmitter.ResolveStatusUnion(shape.Transitions, shape.Fields, unions);
                    var mermaid = MermaidEmitter.Emit(shape, statusUnion);
                    foreach (var diag in mermaid.Diagnostics)
                        DiagnosticOutput.WriteDiagnosticLine(diag, moduleFiles.GetValueOrDefault(module.Name));
                    if (string.IsNullOrWhiteSpace(mermaid.Diagram)) continue;
                    var path = Path.Combine(settings.OutputDir, $"{module.Name}.{shape.Name}.mmd");
                    File.WriteAllText(path, mermaid.Diagram);
                    writtenPaths.Add(Path.GetFullPath(path));
                    artifactCount++;
                }

                foreach (var entity in module.Declarations.OfType<EntityDecl>())
                {
                    if (entity.Transitions is null) continue;
                    var statusUnion = MermaidEmitter.ResolveStatusUnion(entity.Transitions, entity.Fields, unions);
                    var mermaid = MermaidEmitter.Emit(entity, statusUnion);
                    foreach (var diag in mermaid.Diagnostics)
                        DiagnosticOutput.WriteDiagnosticLine(diag, moduleFiles.GetValueOrDefault(module.Name));
                    if (string.IsNullOrWhiteSpace(mermaid.Diagram)) continue;
                    var path = Path.Combine(settings.OutputDir, $"{module.Name}.{entity.Name}.mmd");
                    File.WriteAllText(path, mermaid.Diagram);
                    writtenPaths.Add(Path.GetFullPath(path));
                    artifactCount++;
                }
            }
        }

        // Phase 6 — Stale output cleanup (manifest-based, loss-safe).
        // Delegated to DocumentationManifest (in Trulic.Compiler) so the
        // logic has no Spectre.Console dependency and stays unit-testable
        // without pulling the CLI into the coverage surface.
        var cleanup = DocumentationManifest.CleanupStale(previousManifest, writtenPaths);
        foreach (var deleted in cleanup.DeletedPaths)
        {
            if (settings.Verbose)
                AnsiConsole.MarkupLine($"  [yellow]removed stale[/] {Markup.Escape(Path.GetFileName(deleted))}");
        }
        foreach (var (path, error) in cleanup.Errors)
        {
            AnsiConsole.MarkupLine($"  [red]could not delete stale[/] {Markup.Escape(Path.GetFileName(path))}: {Markup.Escape(error)}");
        }
        var staleCount = cleanup.DeletedPaths.Count;

        // Always refresh the manifest, even if nothing was stale, so a future
        // run can diff against an accurate baseline.
        DocumentationManifest.Write(manifestPath, settings.OutputDir, writtenPaths);

        sw.Stop();

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Metric");
        table.AddColumn(new TableColumn("Value").RightAligned());
        table.AddRow("Source files", $"{files.Length}");
        table.AddRow("Modules parsed", $"{parsedModules.Count}");
        table.AddRow("Artifacts written", $"{artifactCount}");
        table.AddRow("Stale files removed", $"{staleCount}");
        table.AddRow("Output directory", Markup.Escape(settings.OutputDir));
        table.AddRow("Time", $"{sw.ElapsedMilliseconds}ms");

        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine("[green]Documentation complete.[/]");
        return 0;
    }

}
